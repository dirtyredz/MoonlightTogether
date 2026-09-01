using Chicken.Utilities;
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
    /// remaining local day-advance path. A HOST day change schedules a fresh world transfer
    /// (the resync); what the guest SEES during it lives in SleepShow (src/visit/).
    /// </summary>
    internal sealed class WorldHeartbeat : MonoBehaviour
    {
        private const float SendInterval = 2f;
        private const float SnapThreshold = 0.0005f;

        /// <summary>Grace before the resync request, so the host's wake-up sequence (daily
        /// update screens, room load) settles before we serialize their world.</summary>
        private const float ResyncDelay = 5f;
        private const float ResyncRetryInterval = 90f;

        private SessionSubscription session;
        private float nextSend;
        private int resyncRequestedForDay = int.MinValue;
        private float resyncDueAt;
        private float resyncRetryAt;
        private bool passOutGuardArmed;
        private bool passOutPreviousValue;

        private void Awake()
        {
            session = new SessionSubscription(
                s => { s.OnHeartbeat += Apply; s.OnHostSleep += HandleHostSleep; },
                s => { s.OnHeartbeat -= Apply; s.OnHostSleep -= HandleHostSleep; });
        }

        private void Update()
        {
            HookDayEndWhenReady();
            session.Update();
            SendIfDue();
            DrivePassOutGuard();

            bool showHolding = SleepShow.Instance != null && SleepShow.Instance.HoldingResync;
            if (resyncDueAt > 0f && Time.time >= resyncDueAt && !showHolding)
            {
                resyncDueAt = 0f;
                WorldVisit.Instance?.RequestResync();
            }
        }

        // Host: announce the end-of-day sequence the moment it starts, so a visiting guest's
        // SleepShow starts in step with our own sleep fade. Registered LAZILY — the event
        // library is an addressable that does not exist yet at plugin startup (a Start()-time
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
            GhostSession active = GhostSession.Active;
            if (active != null && active.HandshakeOk && active.ServedWorld && !VisitGuard.IsVisiting)
            {
                active.SendHostSleep();
            }
        }

        private void HandleHostSleep() => SleepShow.Instance?.BeginHostSleep();

        private void SendIfDue()
        {
            if (Time.time < nextSend) return;
            nextSend = Time.time + SendInterval;

            GhostSession active = GhostSession.Active;
            if (active == null || !active.HandshakeOk) return;
            if (GamePersistence.Instance == null || VisitGuard.IsVisiting) return; // only OWN worlds broadcast

            WeatherAsset weather = MonoBehaviourSingleton<WeatherController>.Exists
                ? MonoBehaviourSingleton<WeatherController>.Instance.CurrentWeather
                : null;
            active.SendHeartbeat(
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
                SleepShow.Instance?.ExpectHostDay(totalDay);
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
