using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Save-safety for visits (PLAN.md decision 6 / Elden Ring Seamless rule): while a borrowed
    /// world is loaded, the game must NEVER save it — not autosave, not quit-save, not the
    /// story-driven force-save. The borrowed copy lives only in RAM under a fresh GUID so a bug
    /// here can't touch a real save, but the guard keeps the copy pristine too. This file also
    /// owns the rest of the save-safety housekeeping around visits: the Continue-pointer repair
    /// and the legacy on-disk slot sweep (WorldVisit drives WHEN, this owns WHAT).
    /// </summary>
    [HarmonyPatch]
    internal static class VisitGuard
    {
        /// <summary>The sentinel GUID of the loaded (or, pre-load, staged) borrowed world.
        /// DERIVED from the RAM copies — the guard and the loader can never disagree about
        /// whether a visit exists; dropping the copies clears this too.</summary>
        internal static SerializedGuid VisitGuid
            => BorrowedWorldLoader.Loaded?.Guid ?? BorrowedWorldLoader.Pending?.Guid ?? default;

        /// <summary>True while the live Instance IS a borrowed graph — by reference, so it
        /// stays true through a mid-visit resync (old copy still loaded, new copy pending)
        /// and save-suppression can never lapse during the swap.</summary>
        internal static bool IsVisiting
            => GamePersistence.Instance != null
               && (ReferenceEquals(GamePersistence.Instance, BorrowedWorldLoader.Loaded)
                   || ReferenceEquals(GamePersistence.Instance, BorrowedWorldLoader.Pending));

        [HarmonyPrefix]
        [HarmonyPatch(typeof(GamePersistence), nameof(GamePersistence.SaveAsync))]
        private static bool BlockSavesWhileVisiting(ref UniTask<bool> __result)
        {
            if (!IsVisiting) return true;
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Save suppressed - visiting a borrowed world.");
            __result = UniTask.FromResult(false);
            return false;
        }

        /// <summary>
        /// The game stamps "last played save" into its global file when the borrowed world
        /// loads. Left alone, the menu's Continue button would later chase a save that only
        /// ever existed in memory (worst case starting a brand-new game under that guid).
        /// While visiting, point it back at the player's own save.
        /// </summary>
        internal static void RepairLastPlayedPointer(SerializedGuid homeGuid)
        {
            if (!IsVisiting || homeGuid.IsEmpty) return;
            var global = GlobalPersistence.Instance;
            if (global == null || global.LastPlayedGameSave != VisitGuid) return;
            global.LastPlayedGameSave = homeGuid;
            PersistenceService.Instance?.SaveGlobalPersistenceAsync(global).GetAwaiter().GetResult();
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Continue-button pointer repaired to your own save.");
        }

        private static float nextCleanupSweep;

        /// <summary>
        /// LEGACY sweep: builds before 0.1.14 wrote borrowed worlds to real save slots and
        /// queued them in the VisitCleanupList config entry for deletion; some may still linger
        /// on disk (one did). Borrowed worlds are RAM-only now, so nothing new ever enters the
        /// list — this just drains what old builds left behind. Never sweeps mid-flow
        /// (visitFlowIdle guard) out of caution.
        /// </summary>
        internal static void RunLegacyCleanupSweep(bool visitFlowIdle)
        {
            if (Time.time < nextCleanupSweep) return;
            nextCleanupSweep = Time.time + 5f;

            if (!visitFlowIdle) return;
            string list = MoonlightTogetherPlugin.VisitCleanupList.Value;
            if (string.IsNullOrEmpty(list)) return;
            if (PersistenceService.Instance == null) return; // services not up yet

            var keep = new List<string>();
            foreach (string s in list.Split(';'))
            {
                SerializedGuid guid = SerializedGuid.FromString(s);
                if (guid.IsEmpty) continue;
                if (GamePersistence.Instance != null && GamePersistence.Instance.Guid == guid)
                {
                    keep.Add(s); // currently loaded (session restored mid-visit?) - try next launch
                    continue;
                }
                try
                {
                    PersistenceService.Instance.DeleteGamePersistenceAsync(guid).GetAwaiter().GetResult();
                    MoonlightTogetherPlugin.Log.LogInfo($"[Visit] Cleaned up borrowed slot {guid}.");
                }
                catch (Exception e)
                {
                    MoonlightTogetherPlugin.Log.LogWarning($"[Visit] Could not clean borrowed slot {guid}: {e.Message}");
                    keep.Add(s);
                }
            }
            MoonlightTogetherPlugin.VisitCleanupList.Value = string.Join(";", keep);
        }
    }
}
