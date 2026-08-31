using HarmonyLib;

namespace MoonlightTogether
{
    /// <summary>
    /// Save-safety for visits (PLAN.md decision 6 / Elden Ring Seamless rule): while a borrowed
    /// world is loaded, the game must NEVER save it — not autosave, not quit-save, not the
    /// story-driven force-save. The borrowed copy already lives under a fresh GUID so a bug
    /// here can't touch a real save, but the guard keeps the copy pristine too.
    /// </summary>
    [HarmonyPatch]
    internal static class VisitGuard
    {
        /// <summary>The save-slot GUID of the currently loaded borrowed world (default = none).</summary>
        internal static SerializedGuid VisitGuid;

        internal static bool IsVisiting
            => !VisitGuid.IsEmpty
               && GamePersistence.Instance != null
               && GamePersistence.Instance.Guid == VisitGuid;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(GamePersistence), nameof(GamePersistence.SaveAsync))]
        private static bool BlockSavesWhileVisiting()
        {
            if (!IsVisiting) return true;
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Save suppressed - visiting a borrowed world.");
            return false;
        }
    }
}
