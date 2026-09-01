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

        private void Update()
        {
            ResubscribeIfSessionChanged();
            SendIfDue();
            DrivePassOutGuard();

            if (resyncDueAt > 0f && Time.time >= resyncDueAt)
            {
                resyncDueAt = 0f;
                WorldVisit.Instance?.RequestResync();
            }
        }

        private void ResubscribeIfSessionChanged()
        {
            if (GhostSession.Active == subscribed) return;
            if (subscribed != null) subscribed.OnHeartbeat -= Apply;
            subscribed = GhostSession.Active;
            if (subscribed != null) subscribed.OnHeartbeat += Apply;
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
