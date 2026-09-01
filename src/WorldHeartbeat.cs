using Chicken.UI;
using Chicken.Utilities;
using Entity.Behaviours;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 4 slice 1 — the world heartbeat. Whoever is playing their OWN world broadcasts
    /// its clock/day/weather every 2s; a peer applies it only while VISITING (walking a copy
    /// of that world), so the borrowed copy stops drifting from the live one. Symmetric by
    /// rule, directional by role: ghosts-in-own-worlds ignore each other's heartbeats.
    ///
    /// While visiting, the guest's own day is frozen: the game's IsPassOutPrevented variable
    /// suppresses the end-of-day faint (restored on exit), and DayRolloverGuard blocks every
    /// remaining local day-advance path. Day changes on the HOST are logged only — slice 3
    /// answers them with a fresh world transfer.
    /// </summary>
    internal sealed class WorldHeartbeat : MonoBehaviour
    {
        private const float SendInterval = 2f;
        private const float SnapThreshold = 0.0005f;

        /// <summary>Grace before the resync request, so the host's wake-up sequence (daily
        /// update screens, room load) settles before we serialize their world.</summary>
        private const float ResyncDelay = 5f;
        private const float ResyncRetryInterval = 90f;

        private GhostSession subscribed;
        private float nextSend;
        private int resyncRequestedForDay = int.MinValue;
        private float resyncDueAt;
        private float resyncRetryAt;
        private bool passOutGuardArmed;
        private bool passOutPreviousValue;

        // Sleep cover: the guest's screen goes black WITH the host's sleep fade and stays
        // black through the resync + menu hop, so the swap looks like sleeping, not loading.
        private bool covering;
        private float coverAssertAt;
        private float coverTimeoutAt;

        // Sleep cinematic: when the host sleeps and a coffin is at hand, the guest's game
        // plays the REAL sleep cutscene on the old copy (day-advance stays blocked; the guest
        // saw exactly this run safely in testing) — the resync is held until the wake-up,
        // then a quick black dip swaps in the new world.
        private enum SleepShow { None, WaitingForCutscene, CutsceneRunning }
        private SleepShow sleepShow;
        private float sleepShowTimeoutAt;

        private void Update()
        {
            HookDayEndWhenReady();
            ResubscribeIfSessionChanged();
            SendIfDue();
            DrivePassOutGuard();
            DriveSleepCinematic();
            DriveSleepCover();

            if (resyncDueAt > 0f && Time.time >= resyncDueAt && sleepShow == SleepShow.None)
            {
                resyncDueAt = 0f;
                WorldVisit.Instance?.RequestResync();
            }
        }

        private void ResubscribeIfSessionChanged()
        {
            if (GhostSession.Active == subscribed) return;
            if (subscribed != null)
            {
                subscribed.OnHeartbeat -= Apply;
                subscribed.OnHostSleep -= HandleHostSleep;
            }
            subscribed = GhostSession.Active;
            if (subscribed != null)
            {
                subscribed.OnHeartbeat += Apply;
                subscribed.OnHostSleep += HandleHostSleep;
            }
        }

        // Host: announce the end-of-day sequence the moment it starts, so a visiting guest
        // fades out in step with our own sleep fade. Registered LAZILY — the event library
        // is an addressable that does not exist yet at plugin startup (a Start()-time
        // registration silently hooked nothing and the whole sleep-show stayed inert).
        private bool dayEndHooked;

        private void HookDayEndWhenReady()
        {
            if (dayEndHooked) return;
            var dayEnd = AddressableLibrary<EventLibrary>.Instance?.OnDayEnd;
            if (dayEnd == null) return;
            dayEnd.AddListener(HandleLocalDayEnd);
            dayEndHooked = true;
        }

        private void OnDestroy()
            => AddressableLibrary<EventLibrary>.Instance?.OnDayEnd?.RemoveListener(HandleLocalDayEnd);

        private void HandleLocalDayEnd()
        {
            GhostSession session = GhostSession.Active;
            if (session != null && session.HandshakeOk && session.ServedWorld && !VisitGuard.IsVisiting)
            {
                session.SendHostSleep();
            }
        }

        private void HandleHostSleep()
        {
            if (!VisitGuard.IsVisiting || covering || sleepShow != SleepShow.None) return;

            if (TryStartDayChangeScreens())
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Host is going to sleep - showing the day-change screens.");
                sleepShow = SleepShow.WaitingForCutscene;
                sleepShowTimeoutAt = Time.time + 10f;
                return;
            }
            StartCover(1.2f); // mid-cutscene or entry failed: plain fade cover
            MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Host is going to sleep - fading out with them.");
        }

        /// <summary>
        /// Cut straight to the game's day-change screens (calendar / income / unlocks), no
        /// coffin needed: build a real DailyUpdateNode, plant it in a DirectorNodeRef's node
        /// cache (the resolver returns the cached instance as long as SOME graph asset is
        /// referenced), and enter the game's own director state with that context. The engine
        /// then runs its authentic path — director state activates fully (input works) and
        /// tours the reward screens computed from this copy of the host's world. We never
        /// need to exit cleanly: when the screens close, the world swap replaces everything.
        /// </summary>
        private static bool TryStartDayChangeScreens()
        {
            try
            {
                if (EntityPlayerConfiner.IsPlayerConfined.Value) return false; // already in a cutscene/dialog
                if (AppGameStateMachine.Instance == null) return false;

                Director.Core.DirectorAsset anyGraph = null;
                foreach (var asset in Asset.GetAll<Director.Core.DirectorAsset>()) { anyGraph = asset; break; }
                if (anyGraph == null) return false;

                var nodeRef = new Director.Core.DirectorNodeRef();
                nodeRef.DirectorAssetRef.Asset = anyGraph; // only role: pass the resolver's null-gate
                object cache = AccessTools.Field(typeof(Director.Core.DirectorNodeRef), "node").GetValue(nodeRef);
                AccessTools.Property(cache.GetType(), "Value").SetValue(cache, new Director.Nodes.DailyUpdateNode());

                var context = new Director.Core.ExecutionContext();
                AccessTools.Field(typeof(Director.Core.ExecutionContext), "nodeRef").SetValue(context, nodeRef);

                AppGameStateMachine.Instance.GotoState<GameDirectorStateMachine>(new object[] { context });
                return true;
            }
            catch (System.Exception e)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[Heartbeat] Day-change screens entry failed ({e.Message}) - using the fade cover.");
                return false;
            }
        }

        private void DriveSleepCinematic()
        {
            if (sleepShow == SleepShow.None) return;

            var menu = UIScreen<DailyUpdateMenuScreen>.Instance;
            bool showing = menu != null && menu.IsShowing;
            if (sleepShow == SleepShow.WaitingForCutscene)
            {
                if (showing)
                {
                    sleepShow = SleepShow.CutsceneRunning;
                    sleepShowTimeoutAt = Time.time + 300f; // the guest tours at their own pace
                }
                else if (Time.time >= sleepShowTimeoutAt)
                {
                    MoonlightTogetherPlugin.Log.LogWarning("[Heartbeat] Day-change screens never appeared - falling back to the fade cover.");
                    sleepShow = SleepShow.None;
                    StartCover(0.6f);
                }
                return;
            }

            // CutsceneRunning: the screens closing is the cue — quick black dip, and the held
            // resync fires underneath it.
            if (!showing || Time.time >= sleepShowTimeoutAt)
            {
                sleepShow = SleepShow.None;
                MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Day-change screens done - swapping in the host's new day.");
                StartCover(0.5f);
                if (resyncDueAt > 0f) resyncDueAt = Time.time + 0.6f; // fire just after the dip starts
            }
        }

        private void StartCover(float fadeSeconds)
        {
            var screen = UIScreen<TransitionScreen>.Instance;
            if (screen == null) return;
            covering = true;
            coverAssertAt = Time.time + fadeSeconds + 0.4f; // let the initial fade play before hard-asserting
            coverTimeoutAt = Time.time + 90f;
            screen.FadeInOverlay(fadeSeconds, null, null, showLoadingWidget: true);
        }

        /// <summary>Hold the screen black through exit → menu → load (re-asserting, since the
        /// menu and load pipeline clear the overlay on their own schedule), then fade back in
        /// once we're standing in the host's NEW day.</summary>
        private void DriveSleepCover()
        {
            if (!covering) return;
            var screen = UIScreen<TransitionScreen>.Instance;
            if (screen == null) { covering = false; return; }

            bool arrived = VisitGuard.IsVisiting
                           && GamePersistence.Instance != null
                           && ReferenceEquals(GamePersistence.Instance, BorrowedWorldLoader.Loaded)
                           && WorldVisit.Instance != null && !WorldVisit.Instance.Busy
                           && GamePersistence.Instance.Time.TotalDay >= resyncRequestedForDay
                           && resyncRequestedForDay != int.MinValue;
            bool visitDied = GamePersistence.Instance != null && !VisitGuard.IsVisiting; // kicked/left
            if (arrived || visitDied || Time.time >= coverTimeoutAt)
            {
                covering = false;
                MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Waking up in the host's new day.");
                screen.FadeOutOverlay(1.2f);
                return;
            }

            if (Time.time >= coverAssertAt)
            {
                coverAssertAt = Time.time + 0.5f;
                if (!screen.IsOverlayFadedIn) screen.SetOverlayActive(true, showLoadingWidget: true);
            }
        }

        private void SendIfDue()
        {
            if (Time.time < nextSend) return;
            nextSend = Time.time + SendInterval;

            GhostSession session = GhostSession.Active;
            if (session == null || !session.HandshakeOk) return;
            if (GamePersistence.Instance == null || VisitGuard.IsVisiting) return; // only OWN worlds broadcast

            WeatherAsset weather = MonoBehaviourSingleton<WeatherController>.Exists
                ? MonoBehaviourSingleton<WeatherController>.Instance.CurrentWeather
                : null;
            session.SendHeartbeat(
                GamePersistence.Instance.Time.DayProgression,
                GamePersistence.Instance.Time.TotalDay,
                weather != null ? weather.SerializedGuid : default);
        }

        private void Apply(float dayProgression, int totalDay, SerializedGuid weatherGuid)
        {
            if (!VisitGuard.IsVisiting || GamePersistence.Instance == null) return;

            TimePersistence time = GamePersistence.Instance.Time;
            float diff = dayProgression - time.DayProgression;
            if (diff > SnapThreshold && MonoBehaviourSingleton<DayProgresser>.Exists)
            {
                // EVERY forward correction goes through the game's fast-forward so any minute
                // events crossed still dispatch (NPC schedule triggers). Matters whenever the
                // guest's LOCAL ticking is paused — menus, or Coffin Break idling — leaving
                // these corrections as the clock's only driver.
                MonoBehaviourSingleton<DayProgresser>.Instance.FastForwardTo(dayProgression);
            }
            else if (diff < -SnapThreshold)
            {
                // Backward nudge (guest ran ahead): snap the float. Lighting/HUD read it live.
                time.DayProgression = dayProgression;
            }

            // Host's day rolled: this copy must never trail the live world — schedule a fresh
            // world transfer (with a retry window in case the first request times out).
            if (totalDay != time.TotalDay
                && (totalDay != resyncRequestedForDay || Time.time >= resyncRetryAt))
            {
                resyncRequestedForDay = totalDay;
                resyncRetryAt = Time.time + ResyncRetryInterval;
                resyncDueAt = Time.time + ResyncDelay;
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"[Heartbeat] Host is on day {totalDay}, this copy is on day {time.TotalDay} (they slept) - fetching a fresh copy of their world in {ResyncDelay:0}s.");
            }

            if (!weatherGuid.IsEmpty && MonoBehaviourSingleton<WeatherController>.Exists)
            {
                WeatherController controller = MonoBehaviourSingleton<WeatherController>.Instance;
                if (controller.CurrentWeather == null || controller.CurrentWeather.SerializedGuid != weatherGuid)
                {
                    var weather = Asset.Load<WeatherAsset>(weatherGuid);
                    if (weather != null)
                    {
                        MoonlightTogetherPlugin.Log.LogInfo($"[Heartbeat] Matching the host's weather ({weather.name}).");
                        controller.SetWeather(weather);
                    }
                }
            }
        }

        /// <summary>The game's own kill-switch for the end-of-day faint: hold it true while
        /// visiting (the host owns the calendar), restore the save's value on exit.</summary>
        private void DrivePassOutGuard()
        {
            bool visiting = VisitGuard.IsVisiting;
            if (visiting == passOutGuardArmed) return;
            var variable = AddressableLibrary<VariableLibrary>.Instance?.IsPassOutPrevented;
            if (variable == null) return;

            if (visiting)
            {
                passOutPreviousValue = variable.GetBoolValue();
                variable.SetValue(true);
            }
            else
            {
                variable.SetValue(passOutPreviousValue);
            }
            passOutGuardArmed = visiting;
        }
    }
}
