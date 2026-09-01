using System.Reflection;
using Chicken.Utilities;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 4 slice 2 — interaction sync, first verbs (harvest + water). Symmetric action
    /// mirroring: each side plays its own copy normally, broadcasts its world-changing
    /// actions, and applies the peer's, so guest actions land in the HOST's real world (and
    /// the guest's copy tracks the host's play). Mirroring only runs when a visit ties the
    /// two worlds together: this side is visiting, or this side served its world to the peer.
    ///
    /// Capture: the game's own OnPlantHarvest signal (once per completed harvest) and a
    /// ReceiveWater patch reporting the "watered today" threshold edge (WaterCapturePatch).
    /// Apply: the live view's own mutation entry points — HarvestAndDestroyIfNeeded (with
    /// produce suppressed: items must not fly to the wrong player) and the rain-path watering
    /// recipe. Applying sets a guard so an applied action is never re-captured (echo loop).
    /// </summary>
    internal sealed class WorldActionSync : MonoBehaviour
    {
        /// <summary>True while replaying a peer action — capture hooks must stay silent.</summary>
        internal static bool Applying;

        private readonly ObserverCollection observers = new ObserverCollection();
        private GhostSession subscribed;

        private void Awake()
        {
            observers.Listen(EventBus.OnPlantHarvest, HandleLocalHarvest);
        }

        private void OnDestroy() => observers.UnobserveAndClear();

        private void Update()
        {
            if (GhostSession.Active == subscribed) return;
            if (subscribed != null) subscribed.OnWorldAction -= Apply;
            subscribed = GhostSession.Active;
            if (subscribed != null) subscribed.OnWorldAction += Apply;
        }

        /// <summary>Mirroring applies only while a visit ties the two worlds together.</summary>
        private static bool MirroringActive(out GhostSession session)
        {
            session = GhostSession.Active;
            return session != null && session.HandshakeOk
                   && (VisitGuard.IsVisiting || session.ServedWorld)
                   && GamePersistence.Instance != null;
        }

        // ---- capture (local player did something) ----

        private void HandleLocalHarvest(PlantHarvestableView view)
        {
            if (Applying || view == null || view.GridObjectPersistence == null) return;
            if (!MirroringActive(out GhostSession session)) return;
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            session.SendWorldAction(Protocol.WorldVerb.Harvest,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                view.GridObjectPersistence.Guid, default);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Sent harvest of {view.GridObjectPersistence.Guid}.");
        }

        internal static void ReportWatered(WaterableView view, WaterTypeAsset waterType)
        {
            if (Applying || view == null || view.GridObjectPersistence == null) return;
            if (!MirroringActive(out GhostSession session)) return;
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            session.SendWorldAction(Protocol.WorldVerb.Water,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                view.GridObjectPersistence.Guid,
                waterType != null ? waterType.SerializedGuid : default);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Sent watering of {view.GridObjectPersistence.Guid}.");
        }

        // ---- apply (peer did something; replay it here) ----

        private void Apply(Protocol.WorldVerb verb, SerializedGuid room, SerializedGuid roomInstance,
                           SerializedGuid obj, SerializedGuid extra)
        {
            if (!MirroringActive(out _)) return;

            RoomAsset myRoom = GamePersistence.CurrentRoomAsset;
            bool sameRoom = myRoom != null && myRoom.SerializedGuid == room
                            && GamePersistence.Instance.CurrentRoomInstanceGuid == roomInstance;

            Applying = true;
            try
            {
                switch (verb)
                {
                    case Protocol.WorldVerb.Harvest: ApplyHarvest(obj, sameRoom); break;
                    case Protocol.WorldVerb.Water: ApplyWater(obj, extra, sameRoom, room, roomInstance); break;
                }
            }
            catch (System.Exception e)
            {
                MoonlightTogetherPlugin.Log.LogError($"[ActionSync] Applying {verb} on {obj} failed: {e}");
            }
            finally
            {
                Applying = false;
            }
        }

        private static void ApplyHarvest(SerializedGuid obj, bool sameRoom)
        {
            if (!sameRoom)
            {
                // v1 gap: destroy-vs-regrow for an unloaded room needs asset data — log, don't guess.
                MoonlightTogetherPlugin.Log.LogWarning(
                    $"[ActionSync] Peer harvested {obj} in a room we don't have loaded - not applied (v1).");
                return;
            }
            if (!ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView gridView) || gridView == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[ActionSync] Harvest target {obj} not found here - skipped.");
                return;
            }
            PlantHarvestableView plant = gridView.GetGridComponent<PlantHarvestableView>();
            if (plant == null || !plant.IsHarvestable)
            {
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Harvest of {obj}: already harvested here - nothing to do.");
                return;
            }
            plant.HarvestAmount = 0; // produce must not fly to THIS player; the actor already got theirs
            try { plant.HarvestAndDestroyIfNeeded(); }
            finally { plant.HarvestAmount = -1; } // -1 = "no override" (the field's resting value)
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied peer harvest of {obj}.");
        }

        private static void ApplyWater(SerializedGuid obj, SerializedGuid typeGuid, bool sameRoom,
                                       SerializedGuid room, SerializedGuid roomInstance)
        {
            WaterTypeAsset waterType = typeGuid.IsEmpty ? null : Asset.Load<WaterTypeAsset>(typeGuid);
            waterType ??= AddressableLibrary<AssetLibrary>.Instance.NormalWaterTypeAsset;
            int today = GamePersistence.Instance.Time.TotalDay;

            if (sameRoom && ViewsCollection.WaterableViews.TryGet(obj, out WaterableView view) && view != null)
            {
                // The game's own rain recipe: full amount + day log + event. No player context,
                // no water-can drain.
                view.WaterablePersistence.SetWateredAmount(1f, waterType);
                view.WaterablePersistence.GetOrAddWateredLog(waterType).DaysWatered.AddDistinct(today);
                EventBus.OnWaterableWatered.Dispatch(view, 1f);
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied peer watering of {obj}.");
                return;
            }

            // Room not loaded here: write the durable fact straight into that room's data —
            // views recompute watered state from the day log on room load.
            SerializedGuid roomKey = roomInstance.IsEmpty ? room : roomInstance;
            foreach (RoomPersistence rp in GamePersistence.Instance.Rooms)
            {
                if (rp.Guid != roomKey) continue;
                WaterablePersistence wp = rp.Waterables.FindOrCreate(obj);
                wp.SetWateredAmount(1f, waterType);
                wp.GetOrAddWateredLog(waterType).DaysWatered.AddDistinct(today);
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied peer watering of {obj} (room not loaded - data only).");
                return;
            }
            MoonlightTogetherPlugin.Log.LogWarning($"[ActionSync] Watering of {obj}: room {roomKey} not found - skipped.");
        }
    }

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
                WorldActionSync.ReportWatered(__instance, waterTypeAsset);
            }
        }
    }
}
