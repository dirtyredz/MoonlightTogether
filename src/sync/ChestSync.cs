using System.Collections.Generic;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Chest-content mirroring by DIFF: while the local player has a chest open, its slots
    /// are aggregated (item+quality → total) twice a second and every change is sent as a
    /// ChestDelta the peer applies to the same-guid chest (chests key their inventory by the
    /// grid-object guid, so a copied world has identical addressable contents). Diffing
    /// catches click-transfers, drags, AND swaps uniformly — the game's drag path fires no
    /// item-level signals, so patching transfer methods would miss it. Sorts net to zero.
    /// After applying a peer delta to a chest WE are watching, the snapshot refreshes so the
    /// change is never echoed back.
    /// </summary>
    internal sealed class ChestSync : MonoBehaviour
    {
        internal static ChestSync Instance;

        private const float PollInterval = 0.5f;

        private Chest watched;
        private SerializedGuid watchedGuid;
        private readonly Dictionary<(SerializedGuid item, byte quality), int> snapshot
            = new Dictionary<(SerializedGuid, byte), int>();
        private readonly Dictionary<(SerializedGuid item, byte quality), int> current
            = new Dictionary<(SerializedGuid, byte), int>();
        private float nextPoll;

        private void Awake() => Instance = this;

        internal void LocalChestOpened(Chest chest)
        {
            if (chest == null || chest.GridObjectPersistence == null || chest.Inventory == null) return;
            watched = chest;
            watchedGuid = chest.GridObjectPersistence.Guid;
            Aggregate(chest, snapshot);
        }

        internal void LocalChestClosed(Chest chest)
        {
            if (watched == chest) PollNow(); // final diff, then stop
            if (watched == chest) { watched = null; watchedGuid = default; }
        }

        private void Update()
        {
            if (watched == null || Time.time < nextPoll) return;
            nextPoll = Time.time + PollInterval;
            PollNow();
        }

        private void PollNow()
        {
            if (watched == null || watched.Inventory == null) { watched = null; return; }
            if (!WorldActionSync.MirroringActive(out GhostSession peer)) return;

            Aggregate(watched, current);
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            SerializedGuid roomGuid = room != null ? room.SerializedGuid : default;

            foreach (var kv in current)
            {
                snapshot.TryGetValue(kv.Key, out int before);
                if (kv.Value != before) SendDelta(peer, roomGuid, kv.Key.item, kv.Value - before, kv.Key.quality);
            }
            foreach (var kv in snapshot)
            {
                if (!current.ContainsKey(kv.Key)) SendDelta(peer, roomGuid, kv.Key.item, -kv.Value, kv.Key.quality);
            }

            snapshot.Clear();
            foreach (var kv in current) snapshot[kv.Key] = kv.Value;
        }

        private void SendDelta(GhostSession peer, SerializedGuid roomGuid, SerializedGuid item, int delta, byte quality)
        {
            peer.SendWorldAction(Protocol.WorldVerb.ChestDelta, roomGuid,
                GamePersistence.Instance.CurrentRoomInstanceGuid, watchedGuid, item, delta, quality);
            MoonlightTogetherPlugin.Log.LogInfo($"[ChestSync] Sent chest delta {delta:+#;-#} of {item} (chest {watchedGuid}).");
        }

        private static void Aggregate(Chest chest, Dictionary<(SerializedGuid, byte), int> into)
        {
            into.Clear();
            foreach (InventorySlotPersistence slot in chest.Inventory.Slots)
            {
                if (slot == null || slot.ItemAsset == null || slot.Amount <= 0) continue;
                var key = (slot.ItemAsset.SerializedGuid, (byte)slot.ItemEntry.ItemQualityLevel);
                into.TryGetValue(key, out int n);
                into[key] = n + slot.Amount;
            }
        }

        /// <summary>Apply a peer's chest change to our same-guid chest (called under the
        /// WorldActionSync.Applying guard).</summary>
        internal static void Apply(SerializedGuid chestGuid, SerializedGuid itemGuid, int delta, int quality, bool sameRoom)
        {
            if (delta == 0) return;
            if (!sameRoom)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[ChestSync] Peer changed chest {chestGuid} in an unloaded room - not applied (v1).");
                return;
            }
            if (!ViewsCollection.GridObjectViews.TryGet(chestGuid, out IGridObjectView view) || view == null
                || !view.TryGetGridComponent(out Chest chest) || chest == null || chest.Inventory == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[ChestSync] Chest {chestGuid} not found here - skipped.");
                return;
            }
            ItemAsset item = Asset.Load<ItemAsset>(itemGuid);
            if (item == null) return;

            var entry = new ItemEntry(item, Mathf.Abs(delta), (ItemQualityLevel)quality);
            if (delta > 0) chest.Inventory.AddItem(entry);
            else chest.Inventory.RemoveItem(entry, ItemEntryCompareMask.QualitySame_Metadata_CustomName);
            MoonlightTogetherPlugin.Log.LogInfo($"[ChestSync] Applied chest delta {delta:+#;-#} of {item.name} to {chestGuid}.");

            // If we're watching this chest too, absorb the change so it isn't echoed back.
            RefreshIfWatching(chest);
        }

        /// <summary>Absorb an external mutation of a watched chest into the snapshot (peer
        /// deltas, satchel mirror writes) so it is never echoed back over the wire.</summary>
        internal static void RefreshIfWatching(Chest chest)
        {
            if (Instance != null && Instance.watched == chest) Aggregate(chest, Instance.snapshot);
        }
    }
}
