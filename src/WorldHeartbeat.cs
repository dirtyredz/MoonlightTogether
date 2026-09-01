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

        /// <summary>Host: announce the end-of-day sequence the moment it starts, so a visiting
        /// guest fades out in step with our own sleep fade.</summary>
        private void Start()
        {
            var dayEnd = AddressableLibrary<EventLibrary>.Instance?.OnDayEnd;
            if (dayEnd != null)
            {
                dayEnd.AddListener(HandleLocalDayEnd);
            }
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

            if (TryStartSleepCinematic())
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Host is going to sleep - climbing into a coffin with them.");
                sleepShow = SleepShow.WaitingForCutscene;
                sleepShowTimeoutAt = Time.time + 15f;
                return;
            }
            StartCover(1.2f); // no coffin at hand (or mid-cutscene): plain fade cover
            MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Host is going to sleep - fading out with them.");
        }

        /// <summary>Play the game's own coffin-sleep cutscene on the borrowed copy: grab a
        /// coffin in the current room, mirror what its interaction does (last-slept guid +
        /// cutscene event). The day-advance inside stays blocked by DayRolloverGuard —
        /// verified safe by an actual guest sleep in testing.</summary>
        private static bool TryStartSleepCinematic()
        {
            if (EntityPlayerConfiner.IsPlayerConfined.Value) return false; // already in a cutscene/dialog
            var coffin = FindObjectOfType<PlayerCoffin>();
            if (coffin == null || coffin.GridObjectPersistence == null) return false;
            var evt = AccessTools.Field(typeof(PlayerCoffin), "eventAsset")?.GetValue(coffin) as EventAsset;
            if (evt == null) return false;
            GamePersistence.Instance.Player.LastSleptCoffinGuid = coffin.GridObjectPersistence.Guid;
            evt.Dispatch();
            return true;
        }

        private void DriveSleepCinematic()
        {
            if (sleepShow == SleepShow.None) return;

            bool confined = EntityPlayerConfiner.IsPlayerConfined.Value;
            if (sleepShow == SleepShow.WaitingForCutscene)
            {
                if (confined)
                {
                    sleepShow = SleepShow.CutsceneRunning;
                    sleepShowTimeoutAt = Time.time + 180f;
                }
                else if (Time.time >= sleepShowTimeoutAt)
                {
                    MoonlightTogetherPlugin.Log.LogWarning("[Heartbeat] Sleep cutscene never started - falling back to the fade cover.");
                    sleepShow = SleepShow.None;
                    StartCover(0.6f);
                }
                return;
            }

            // CutsceneRunning: the wake-up (confinement released) is the cue — quick black
            // dip, and the held resync fires underneath it.
            if (!confined || Time.time >= sleepShowTimeoutAt)
            {
                sleepShow = SleepShow.None;
                MoonlightTogetherPlugin.Log.LogInfo("[Heartbeat] Sleep cutscene finished - swapping in the host's new day.");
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
