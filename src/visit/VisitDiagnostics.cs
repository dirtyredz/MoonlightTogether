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

        // The quit buttons work via a CONFIRM POPUP: click -> ShowPopup -> GenericPopupScreen
        // -> user confirms -> quit signal. "Quit does nothing" + screens-list showing
        // GenericPopupScreen = the popup opens invisibly. Trace both links.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PauseScreen), "ShowPopup")]
        private static void TracePopupRequested(string title)
            => MoonlightTogetherPlugin.Log.LogInfo($"[Visit] Quit confirm popup requested ('{title}').");

        [HarmonyPostfix]
        [HarmonyPatch(typeof(BaseGenericPopupScreen<GenericPopupScreen>), "OnShow")]
        private static void TracePopupShown()
            => MoonlightTogetherPlugin.Log.LogInfo("[Visit] GenericPopupScreen shown.");
    }
}
