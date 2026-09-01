using Director.Nodes;
using HarmonyLib;

namespace MoonlightTogether
{
    /// <summary>
    /// While visiting a borrowed world the local day must NEVER advance — day rollover runs
    /// lazy per-room crop simulation that would fork the copy from the host's truth (see
    /// docs/PHASE4-INTERACTION-SYNC.md). StartNewDayNode.ProgressDays is the single choke
    /// point above every in-game day advance (sleep, cutscene skips, debug), so one blocked
    /// method freezes the calendar; the end-of-day faint is separately suppressed by
    /// WorldHeartbeat via the game's IsPassOutPrevented variable.
    /// </summary>
    [HarmonyPatch]
    internal static class DayRolloverGuard
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(StartNewDayNode), nameof(StartNewDayNode.ProgressDays))]
        private static bool BlockWhileVisiting()
        {
            if (!VisitGuard.IsVisiting) return true;
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Day advance suppressed - the host's world owns the calendar.");
            return false;
        }

        /// <summary>Stop the guest at the coffin lid: without this they get the whole sleep
        /// cutscene and only the final day-advance is swallowed above — confusing. Blocking
        /// the interaction itself replaces the cutscene with a clear notice.</summary>
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PlayerCoffin), nameof(PlayerCoffin.ResolveInteraction))]
        private static bool BlockCoffinWhileVisiting()
        {
            if (!VisitGuard.IsVisiting) return true;
            SessionHud.ShowNotice("You're a guest here.\nOnly your host can end the day.");
            return false;
        }
    }
}
