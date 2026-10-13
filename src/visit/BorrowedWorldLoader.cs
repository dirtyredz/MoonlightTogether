using Cysharp.Threading.Tasks;
using HarmonyLib;

namespace MoonlightTogether
{
    /// <summary>
    /// Serves borrowed worlds from MEMORY: when the game's load pipeline asks the persistence
    /// service for our sentinel guid, it gets the received graph instead of a disk read. No
    /// file is ever written, so a visit can never appear in the save list or leak a slot.
    ///
    /// Two references, so a mid-visit RESYNC (fresh copy of the host's world after their day
    /// rolls) can stage the new graph while the old one is still loaded: Pending is what the
    /// next load will serve; Loaded is what was actually served and is (or just was) the live
    /// GamePersistence.Instance. VisitGuard derives from BOTH, so save-suppression never
    /// lapses during the swap — a quit-save of the old copy mid-transition would otherwise
    /// write a borrowed world to disk.
    /// </summary>
    [HarmonyPatch]
    internal static class BorrowedWorldLoader
    {
        /// <summary>The graph the next load-by-guid will serve (staged copy).</summary>
        internal static GamePersistence Pending;

        /// <summary>The served graph that is (or was, mid-swap) the live Instance.</summary>
        internal static GamePersistence Loaded;

        /// <summary>Drop everything borrowed — the whole cleanup for a visit.</summary>
        internal static void Clear()
        {
            Pending = null;
            Loaded = null;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(FileSystemPersistenceService), nameof(FileSystemPersistenceService.TryLoadGamePersistenceAsync))]
        private static bool ServeFromMemory(SerializedGuid guid, ref UniTask<GamePersistenceLoadResult> __result)
        {
            if (Pending != null && Pending.Guid == guid)
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] Serving the borrowed world from memory (no save file involved).");
                Loaded = Pending;
                __result = UniTask.FromResult(new GamePersistenceLoadResult(Pending, LoadGameResult.None));
                return false;
            }
            return true;
        }
    }
}
