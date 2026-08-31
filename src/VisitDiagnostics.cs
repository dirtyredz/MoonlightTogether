using HarmonyLib;

namespace MoonlightTogether
{
    /// <summary>
    /// Traces the quit-to-menu chain (click → unload state → exit) so a visitor stuck in a
    /// borrowed world shows exactly which link never fired. The game's pause quit dispatches
    /// the same OnExitGameRequest the mod's go-home uses, so one diagnosis covers both.
    /// </summary>
    [HarmonyPatch]
    internal static class VisitDiagnostics
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PauseMenuState), "HandleQuitMenuClicked")]
        private static void TraceQuitClicked()
            => MoonlightTogetherPlugin.Log.LogInfo("[Visit] Pause-menu quit-to-menu clicked (OnExitGameRequest dispatched).");

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameUnloadState), "OnActivate")]
        private static void TraceUnloadStarted()
            => MoonlightTogetherPlugin.Log.LogInfo("[Visit] GameUnloadState activated - unload underway.");
    }
}
