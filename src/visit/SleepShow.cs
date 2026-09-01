using Chicken.UI;
using Entity.Behaviours;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// What the GUEST experiences when the host sleeps — split out of WorldHeartbeat (which
    /// keeps the wire-level clock sync) because screen-driving and protocol change for
    /// unrelated reasons. Two presentations, best first:
    ///
    /// 1. Day-change screens: cut straight to the game's calendar/income/unlock tour (no
    ///    coffin acting), entered via the forged-node trick below.
    /// 2. Fade cover: TransitionScreen black + loading widget, held through the world swap
    ///    (re-asserted — the menu and load pipeline clear the overlay on their own schedule).
    ///
    /// While either is up, HoldingResync tells WorldHeartbeat to delay the world re-fetch;
    /// when the show ends, a quick black dip covers the swap and we fade back in standing in
    /// the host's new day. Timeouts and visit-death release everything — no stuck black.
    /// </summary>
    internal sealed class SleepShow : MonoBehaviour
    {
        internal static SleepShow Instance;

        private enum ShowState { None, WaitingForScreens, ScreensRunning }

        private ShowState state;
        private float stateTimeoutAt;
        private bool covering;
        private float coverAssertAt;
        private float coverTimeoutAt;
        private int expectedHostDay = int.MinValue;

        private void Awake() => Instance = this;

        /// <summary>True while the show is playing — the resync waits for the wake-up cue.</summary>
        internal bool HoldingResync => state != ShowState.None;

        /// <summary>The host day the pending resync is fetching (arrival check).</summary>
        internal void ExpectHostDay(int day) => expectedHostDay = day;

        /// <summary>The host's end-of-day sequence just started.</summary>
        internal void BeginHostSleep()
        {
            if (!VisitGuard.IsVisiting || covering || state != ShowState.None) return;

            if (TryStartDayChangeScreens())
            {
                MoonlightTogetherPlugin.Log.LogInfo("[SleepShow] Host is going to sleep - showing the day-change screens.");
                state = ShowState.WaitingForScreens;
                stateTimeoutAt = Time.time + 10f;
                return;
            }
            StartCover(1.2f); // mid-cutscene or entry failed: plain fade cover
            MoonlightTogetherPlugin.Log.LogInfo("[SleepShow] Host is going to sleep - fading out with them.");
        }

        private void Update()
        {
            DriveScreens();
            DriveCover();
        }

        /// <summary>
        /// Cut straight to the game's day-change screens (calendar / income / unlocks), no
        /// coffin needed: build a real DailyUpdateNode, plant it in a DirectorNodeRef's node
        /// cache (the resolver returns the cached instance as long as SOME graph asset is
        /// referenced), and enter the game's own director state with that context. The engine
        /// then runs its authentic path — director state activates fully (input works) and
        /// tours the reward screens computed from this copy of the host's world. We never
        /// need to exit cleanly: when the screens close, the world swap replaces everything.
        /// Fragile by nature (private-field reflection into the director core) — see
        /// docs/GOTCHAS.md; any failure falls back to the fade cover.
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
                MoonlightTogetherPlugin.Log.LogWarning($"[SleepShow] Day-change screens entry failed ({e.Message}) - using the fade cover.");
                return false;
            }
        }

        private void DriveScreens()
        {
            if (state == ShowState.None) return;

            var menu = UIScreen<DailyUpdateMenuScreen>.Instance;
            bool showing = menu != null && menu.IsShowing;
            if (state == ShowState.WaitingForScreens)
            {
                if (showing)
                {
                    state = ShowState.ScreensRunning;
                    stateTimeoutAt = Time.time + 300f; // the guest tours at their own pace
                }
                else if (Time.time >= stateTimeoutAt)
                {
                    MoonlightTogetherPlugin.Log.LogWarning("[SleepShow] Day-change screens never appeared - falling back to the fade cover.");
                    state = ShowState.None;
                    StartCover(0.6f);
                }
                return;
            }

            // ScreensRunning: the screens closing is the cue — quick black dip; releasing
            // HoldingResync lets WorldHeartbeat fire the held world re-fetch under it.
            if (!showing || Time.time >= stateTimeoutAt)
            {
                state = ShowState.None;
                MoonlightTogetherPlugin.Log.LogInfo("[SleepShow] Day-change screens done - swapping in the host's new day.");
                StartCover(0.5f);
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

        /// <summary>Hold the screen black through exit → menu → load, then fade back in once
        /// we're standing in the host's NEW day.</summary>
        private void DriveCover()
        {
            if (!covering) return;
            var screen = UIScreen<TransitionScreen>.Instance;
            if (screen == null) { covering = false; return; }

            bool arrived = VisitGuard.IsVisiting
                           && GamePersistence.Instance != null
                           && ReferenceEquals(GamePersistence.Instance, BorrowedWorldLoader.Loaded)
                           && WorldVisit.Instance != null && !WorldVisit.Instance.Busy
                           && expectedHostDay != int.MinValue
                           && GamePersistence.Instance.Time.TotalDay >= expectedHostDay;
            bool visitDied = GamePersistence.Instance != null && !VisitGuard.IsVisiting; // kicked/left
            if (arrived || visitDied || Time.time >= coverTimeoutAt)
            {
                covering = false;
                MoonlightTogetherPlugin.Log.LogInfo("[SleepShow] Waking up in the host's new day.");
                screen.FadeOutOverlay(1.2f);
                return;
            }

            if (Time.time >= coverAssertAt)
            {
                coverAssertAt = Time.time + 0.5f;
                if (!screen.IsOverlayFadedIn) screen.SetOverlayActive(true, showLoadingWidget: true);
            }
        }
    }
}
