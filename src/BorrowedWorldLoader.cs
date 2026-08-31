using Cysharp.Threading.Tasks;
using HarmonyLib;

namespace MoonlightTogether
{
    /// <summary>
    /// Serves the borrowed world from MEMORY: when the game's load pipeline asks the
    /// persistence service for our sentinel guid, it gets the received graph instead of a disk
    /// read. No file is ever written, so a visit can never appear in the save list, never
    /// needs cleanup, and can never leak a slot — the whole staged-save mechanism this
    /// replaces produced phantom save entries.
    /// </summary>
    [HarmonyPatch]
    internal static class BorrowedWorldLoader
    {
        /// <summary>The received world, held in RAM while a visit is starting/active.</summary>
        internal static GamePersistence BorrowedWorld;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(FileSystemPersistenceService), nameof(FileSystemPersistenceService.LoadGamePersistenceAsync))]
        private static bool ServeFromMemory(SerializedGuid guid, ref UniTask<GamePersistence> __result)
        {
            if (BorrowedWorld != null && BorrowedWorld.Guid == guid)
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] Serving the borrowed world from memory (no save file involved).");
                __result = UniTask.FromResult(BorrowedWorld);
                return false;
            }
            return true;
        }
    }
}
