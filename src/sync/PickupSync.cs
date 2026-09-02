using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Ground-item mirroring. Pickups are PERSISTED with guids (RoomPersistence.Pickups), so
    /// a byte-copied world starts with identical items — which is how two players could both
    /// collect the same egg. Two legs close the dupe:
    ///
    /// COLLECTION: collecting a pickup sends its guid; the peer despawns its twin quietly
    /// (persistence removed + view destroyed, granting nothing) — the game's own
    /// DestroyPickupsNode recipe.
    ///
    /// SPAWNS: items that appear AFTER the copy (produce rolls, loot, scattered harvest
    /// overflow) are host-random with fresh guids, so the actor's spawns are replicated to
    /// the peer with the SAME guid (spawn via the game's own path, then stamp the guid), and
    /// the visitor's own produce roll is suppressed — the world owner is the only roller.
    /// </summary>
    internal sealed class PickupSync : MonoBehaviour
    {
        /// <summary>Spawned pickups TWEEN to their landing spot (a drop tosses forward from
        /// the player's feet) — replicate after the toss settles, with the LIVE position.
        /// Bonus: pickups collected within the window (harvest produce flying straight to the
        /// actor) never replicate at all.</summary>
        private const float SettleDelay = 1.25f;

        internal static PickupSync Instance;

        private SessionSubscription session;
        private readonly List<(SerializedGuid guid, float sendAt)> pending = new List<(SerializedGuid, float)>();

        private void Awake()
        {
            Instance = this;
            session = new SessionSubscription(s => s.OnPickupSpawn += ApplySpawn, s => s.OnPickupSpawn -= ApplySpawn);
        }

        private void Update()
        {
            session.Update();
            DrainPending();
        }

        private void DrainPending()
        {
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                if (Time.time < pending[i].sendAt) continue;
                SerializedGuid guid = pending[i].guid;
                pending.RemoveAt(i);

                foreach (PickupView view in PickupView.All)
                {
                    if (view == null || view.PickupPersistence == null || view.PickupPersistence.Guid != guid) continue;
                    if (view.PickupPersistence.IsBeingPickedUp) break; // being collected — never rested
                    SendSpawn(view);
                    break;
                }
                // Not found = collected/destroyed during the settle window — nothing to mirror.
            }
        }

        private void SendSpawn(PickupView view)
        {
            if (!WorldActionSync.MirroringActive(out GhostSession peer)) return;
            PickupPersistence p = view.PickupPersistence;
            if (p.ItemEntry.ItemAsset == null) return;
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendPickupSpawn(room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                p.Guid, p.ItemEntry.ItemAsset.SerializedGuid,
                p.ItemEntry.Amount, (byte)p.ItemEntry.ItemQualityLevel,
                view.transform.position); // LIVE, post-toss position — not the spawn point
        }

        // ---- capture ----

        internal static void ReportTaken(PickupPersistence persistence)
        {
            if (WorldActionSync.Applying || persistence == null) return;
            if (!WorldActionSync.MirroringActive(out GhostSession peer)) return;
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendWorldAction(Protocol.WorldVerb.PickupTaken,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                persistence.Guid, default);
            MoonlightTogetherPlugin.Log.LogInfo($"[PickupSync] Sent pickup collection of {persistence.Guid}.");
        }

        internal static void ReportSpawn(PickupView view)
        {
            if (WorldActionSync.Applying || view == null || view.PickupPersistence == null) return;
            if (!WorldActionSync.MirroringActive(out _)) return;
            Instance?.pending.Add((view.PickupPersistence.Guid, Time.time + SettleDelay));
        }

        // ---- apply ----

        internal static void ApplyTaken(SerializedGuid guid, bool sameRoom)
        {
            if (!sameRoom) return;
            foreach (PickupView view in PickupView.All)
            {
                if (view == null || view.PickupPersistence == null || view.PickupPersistence.Guid != guid) continue;
                GamePersistence.Instance.CurrentRoom.Pickups.Remove(view.PickupPersistence);
                EventBus.OnPickupViewAddedOrRemoved.Dispatch();
                ObjectHelper.DestroySafe(view.gameObject);
                MoonlightTogetherPlugin.Log.LogInfo($"[PickupSync] Peer collected {guid} - despawned here.");
                return;
            }
            // View may be trimmed/absent while the persistence lingers — remove the data too.
            foreach (PickupPersistence p in GamePersistence.Instance.CurrentRoom.Pickups)
            {
                if (p.Guid != guid) continue;
                GamePersistence.Instance.CurrentRoom.Pickups.Remove(p);
                EventBus.OnPickupViewAddedOrRemoved.Dispatch();
                return;
            }
        }

        private void ApplySpawn(SerializedGuid room, SerializedGuid roomInstance, SerializedGuid pickupGuid,
                                SerializedGuid itemGuid, int amount, byte quality, Vector3 pos)
        {
            if (!WorldActionSync.MirroringActive(out _)) return;
            RoomAsset myRoom = GamePersistence.CurrentRoomAsset;
            if (myRoom == null || myRoom.SerializedGuid != room
                || GamePersistence.Instance.CurrentRoomInstanceGuid != roomInstance) return;

            foreach (PickupView existing in PickupView.All)
            {
                if (existing != null && existing.PickupPersistence != null
                    && existing.PickupPersistence.Guid == pickupGuid) return; // duplicate delivery
            }
            ItemAsset item = Asset.Load<ItemAsset>(itemGuid);
            if (item == null) return;

            WorldActionSync.Applying = true; // our own capture must not echo this spawn back
            try
            {
                PickupView view = PickupView.InstantiateNew(
                    new ItemEntry(item, amount, (ItemQualityLevel)quality), pos);
                if (view != null && view.PickupPersistence != null)
                {
                    view.PickupPersistence.Guid = pickupGuid; // shared identity for later collection sync
                }
            }
            finally
            {
                WorldActionSync.Applying = false;
            }
        }
    }

    /// <summary>Pickup capture patches + the visitor-side produce-roll suppressor.</summary>
    [HarmonyPatch]
    internal static class PickupCapturePatch
    {
        // Collection: by the end of Interact the pickup is committed (persistence pulled from
        // the room list, IsBeingPickedUp latched) or it wasn't collected at all.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PickupView), nameof(PickupView.Interact))]
        private static void AfterInteract(PickupView __instance)
        {
            PickupPersistence p = __instance.PickupPersistence;
            if (p != null && p.IsBeingPickedUp) PickupSync.ReportTaken(p);
        }

        // Spawns: the ItemEntry overload is the single funnel every spawn path runs through.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(PickupView), nameof(PickupView.InstantiateNew),
            typeof(ItemEntry), typeof(Vector3), typeof(ItemEntryType), typeof(bool))]
        private static void AfterInstantiateNew(PickupView __result) => PickupSync.ReportSpawn(__result);

        // The visitor's copy must not roll its own produce (host-random eggs would diverge) —
        // the world owner's rolls arrive as PickupSpawn messages instead.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(HousedCreatureSpawner), "TrySpawningProduce")]
        private static bool SkipProduceWhileVisiting() => !VisitGuard.IsVisiting;
    }
}
