using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Turns the per-frame watering stream into one "this plant is now watered today" edge:
    /// the crossing of the same threshold the game itself uses for the day log.
    /// </summary>
    [HarmonyPatch]
    internal static class WaterCapturePatch
    {
        private static readonly FieldInfo ThresholdField =
            AccessTools.Field(typeof(WaterableView), "autoWaterThreshold");

        [HarmonyPrefix]
        [HarmonyPatch(typeof(WaterableView), nameof(WaterableView.ReceiveWater))]
        private static void Before(WaterableView __instance, out float __state)
            => __state = __instance.WaterablePersistence?.WateredAmount ?? -1f;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(WaterableView), nameof(WaterableView.ReceiveWater))]
        private static void After(WaterableView __instance, WaterTypeAsset waterTypeAsset, float __state)
        {
            if (WorldActionSync.Applying || __state < 0f || __instance.WaterablePersistence == null) return;
            float threshold = (float)ThresholdField.GetValue(__instance);
            if (__state < threshold && __instance.WaterablePersistence.WateredAmount >= threshold)
            {
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Local watering crossed the threshold on {__instance.GridObjectPersistence?.Guid}.");
                WorldActionSync.ReportWatered(__instance, waterTypeAsset);
            }
        }
    }

    /// <summary>
    /// Forage and tree-shake harvests do NOT fire the crop OnPlantHarvest signal — capture
    /// their own HarvestAndDestroyIfNeeded implementations. The prefix records whether the
    /// call will actually harvest (it early-returns when not harvestable), and the postfix
    /// reports only when it did.
    /// </summary>
    [HarmonyPatch]
    internal static class HarvestCapturePatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(SingleHarvestInteractable), nameof(SingleHarvestInteractable.HarvestAndDestroyIfNeeded))]
        private static void ForageBefore(SingleHarvestInteractable __instance, out bool __state)
            => __state = __instance.IsHarvestable;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SingleHarvestInteractable), nameof(SingleHarvestInteractable.HarvestAndDestroyIfNeeded))]
        private static void ForageAfter(SingleHarvestInteractable __instance, bool __state)
        {
            if (__state) WorldActionSync.Instance?.ReportHarvest(__instance.GridObjectView?.GridObjectPersistence, "forage");
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TreeHarvestShakeInteractable), nameof(TreeHarvestShakeInteractable.HarvestAndDestroyIfNeeded))]
        private static void ShakeBefore(TreeHarvestShakeInteractable __instance, out bool __state)
            => __state = __instance.IsHarvestable;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TreeHarvestShakeInteractable), nameof(TreeHarvestShakeInteractable.HarvestAndDestroyIfNeeded))]
        private static void ShakeAfter(TreeHarvestShakeInteractable __instance, bool __state)
        {
            if (__state) WorldActionSync.Instance?.ReportHarvest(__instance.GridObjectPersistence, "tree-shake");
        }
    }

    /// <summary>
    /// While replaying a peer action, produce must not spray at THIS player — the actor
    /// already got theirs on their own machine. One patch covers every harvest type (the
    /// per-type HarvestAmount=0 trick broke forage, whose IsHarvestable derives from it).
    /// </summary>
    [HarmonyPatch]
    internal static class PickupSuppressorPatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(PickupView), nameof(PickupView.InstantiateMultipleTowardsPlayer))]
        private static bool SkipWhileApplying() => !WorldActionSync.Applying;

        // Loot tables too (stump wood, felled-tree drops, vegetation loot) — without these a
        // replayed death spawned duplicate items on the peer's side.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(LootTableAsset), nameof(LootTableAsset.SpawnAll),
            typeof(Vector3), typeof(Vector3?), typeof(float))]
        private static bool SkipLootWhileApplying() => !WorldActionSync.Applying;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(LootTableAsset), nameof(LootTableAsset.SpawnAll),
            typeof(LootTableAsset.GetPositionsDelegate), typeof(float))]
        private static bool SkipLootDelegateWhileApplying() => !WorldActionSync.Applying;
    }

    /// <summary>
    /// Hit/feedback mirroring: scythe hits on vegetation and grass (damage stages + VFX,
    /// mirrored as ScytheHit so the peer replays the hit), and chop hits (mirrored as the
    /// visual TreeShake so the peer sees the tree take the axe). Harvestable plants are
    /// excluded — they mirror as Harvest.
    /// </summary>
    [HarmonyPatch]
    internal static class HitCapturePatch
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(VegetationGridObjectView), nameof(VegetationGridObjectView.HandleScytheHit))]
        private static void VegetationHit(VegetationGridObjectView __instance, int damage)
        {
            if (WorldActionSync.Applying) return;
            WorldActionSync.Instance?.SendVisual(Protocol.WorldVerb.ScytheHit, __instance.GridObjectPersistence, damage);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GrassView), nameof(GrassView.HandleScytheHit))]
        private static void GrassHit(GrassView __instance, int damage)
        {
            if (WorldActionSync.Applying) return;
            WorldActionSync.Instance?.SendVisual(Protocol.WorldVerb.ScytheHit, __instance.GridObjectPersistence, damage);
        }

        // All three tree-component variants chop. The prefix records damage-before; the
        // postfix sends the DELTA as ChopDamage — the peer mirrors the state and runs its own
        // fell on the killing hit (fall animation / stump transition / young-tree poof).
        [HarmonyPrefix]
        [HarmonyPatch(typeof(ChopTreeGridComponent), nameof(ChopTreeGridComponent.Chop))]
        private static void ChopBefore(ChopTreeGridComponent __instance, out int __state)
            => __state = __instance.DamagePersistence?.Damage ?? -1;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(ChopTreeGridComponent), nameof(ChopTreeGridComponent.Chop))]
        private static void ChopHit(ChopTreeGridComponent __instance, int __state)
            => ReportChop(__instance.GridObjectPersistence, __instance.DamagePersistence, __state);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ChopStumpGridComponent), nameof(ChopStumpGridComponent.Chop))]
        private static void StumpChopBefore(ChopStumpGridComponent __instance, out int __state)
            => __state = __instance.DamagePersistence?.Damage ?? -1;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(ChopStumpGridComponent), nameof(ChopStumpGridComponent.Chop))]
        private static void StumpChopHit(ChopStumpGridComponent __instance, int __state)
            => ReportChop(__instance.GridObjectPersistence, __instance.DamagePersistence, __state);

        [HarmonyPrefix]
        [HarmonyPatch(typeof(DestructableTreeGridComponent), nameof(DestructableTreeGridComponent.Chop))]
        private static void DestructableChopBefore(DestructableTreeGridComponent __instance, out int __state)
            => __state = __instance.DamagePersistence?.Damage ?? -1;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(DestructableTreeGridComponent), nameof(DestructableTreeGridComponent.Chop))]
        private static void DestructableChopHit(DestructableTreeGridComponent __instance, int __state)
            => ReportChop(__instance.GridObjectPersistence, __instance.DamagePersistence, __state);

        private static void ReportChop(GridObjectPersistence obj, DamagePersistence dp, int before)
        {
            if (WorldActionSync.Applying || before < 0 || dp == null) return;
            int delta = dp.Damage - before;
            if (delta > 0) WorldActionSync.Instance?.SendVisual(Protocol.WorldVerb.ChopDamage, obj, delta);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Chest), nameof(Chest.Open))]
        private static void ChestOpened(Chest __instance)
        {
            if (WorldActionSync.Applying) return;
            WorldActionSync.Instance?.SendVisual(Protocol.WorldVerb.ChestState, __instance.GridObjectPersistence, 1);
            ChestSync.Instance?.LocalChestOpened(__instance); // start diff-watching its contents
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(Chest), nameof(Chest.Close))]
        private static void ChestClosed(Chest __instance)
        {
            if (WorldActionSync.Applying) return;
            WorldActionSync.Instance?.SendVisual(Protocol.WorldVerb.ChestState, __instance.GridObjectPersistence, 0);
            ChestSync.Instance?.LocalChestClosed(__instance);
        }
    }
}
