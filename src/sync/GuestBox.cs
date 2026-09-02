using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// The guest's satchel: a REAL chest in the HOST's world (so it saves) that mirrors the
    /// visiting guest's inventory live. When the guest logs off, the chest simply stays —
    /// the host can open it like any chest and has the guest's items at any time. The chest's
    /// guid is DERIVED from the guest's name, so it is identical on every machine and travels
    /// into the world copy (the guest sees their own satchel while visiting).
    ///
    /// Truth rule: while the guest is CONNECTED the box is a one-way mirror of their live
    /// inventory, and interacting with it is blocked on both sides (looting a mirror would
    /// dupe on the next sync). Offline, it is an ordinary chest.
    /// </summary>
    internal sealed class GuestBox : MonoBehaviour
    {
        private const float SendInterval = 2f;

        internal static GuestBox Instance;

        private SessionSubscription session;

        // Guest side.
        private float nextSend;
        private string lastSentHash;

        // Host side.
        private SerializedGuid activeBoxGuid; // the connected guest's satchel — locked while set
        private float lastFeedAt;
        private ItemAsset chestItem;

        private void Awake()
        {
            Instance = this;
            session = new SessionSubscription(s => s.OnGuestInventory += HostApply, s => s.OnGuestInventory -= HostApply);
        }

        private bool wasSettled;

        private void Update()
        {
            session.Update();
            DriveArrivalTakeover();
            GuestSendIfDue();
            if (!activeBoxGuid.IsEmpty && (GhostSession.Active == null || Time.time - lastFeedAt > 15f))
            {
                activeBoxGuid = default; // guest gone — the satchel unlocks and just persists
            }
        }

        /// <summary>
        /// The satchel is the CANONICAL guest inventory. Every arrival in a borrowed world
        /// (fresh join AND mid-visit resync) wipes the backpack — which otherwise starts as a
        /// COPY OF THE HOST'S inventory, the root of the "guest came back with the items the
        /// host had removed" dupe — and refills it from the satchel carried inside the copy.
        /// Whatever the host took out while the guest was away is genuinely gone.
        /// </summary>
        private void DriveArrivalTakeover()
        {
            bool settled = VisitGuard.IsVisiting
                && WorldVisit.Instance != null && WorldVisit.Instance.SettledInBorrowedWorld;
            if (settled && !wasSettled) ApplyArrivalInventory();
            wasSettled = settled;
        }

        private void ApplyArrivalInventory()
        {
            Inventory inventory = Chicken.Utilities.MonoBehaviourSingleton<GameInventory>.Exists
                ? Chicken.Utilities.MonoBehaviourSingleton<GameInventory>.Instance.Inventory
                : null;
            if (inventory == null || GamePersistence.Instance == null) return;

            foreach (InventorySlotPersistence slot in inventory.Slots)
            {
                if (slot != null && slot.ItemAsset != null && slot.Amount > 0)
                {
                    inventory.RemoveItemFromSlot(slot, slot.Amount);
                }
            }

            int restored = 0;
            InventoryPersistence satchel = FindSatchelInCopy(BoxGuidFor(MyName()));
            if (satchel != null)
            {
                foreach (InventorySlotPersistence slot in satchel.Slots)
                {
                    if (slot == null || slot.ItemAsset == null || slot.Amount <= 0) continue;
                    inventory.AddItem(new ItemEntry(slot.ItemAsset, slot.Amount, slot.ItemQualityLevel));
                    restored++;
                }
            }
            lastSentHash = null; // force the next mirror feed
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[GuestBox] Arrival: backpack reset ({(restored > 0 ? restored + " stacks restored from your satchel" : "satchel empty or absent")}).");
        }

        private static InventoryPersistence FindSatchelInCopy(SerializedGuid boxGuid)
        {
            foreach (RoomPersistence room in GamePersistence.Instance.Rooms)
            {
                InventoryPersistence found = room.Inventories.Find(boxGuid);
                if (found != null) return found;
            }
            return null;
        }

        internal static SerializedGuid BoxGuidFor(string guestName)
            => SerializedGuid.FromGuid(DeterministicGuid.FromString("MoonlightTogether.GuestBox." + (guestName ?? "Guest")));

        /// <summary>True while this chest is a live mirror (its guest is connected).</summary>
        internal bool IsLockedBox(SerializedGuid chestGuid)
        {
            if (!activeBoxGuid.IsEmpty && chestGuid == activeBoxGuid) return true;
            // Guest side: our own satchel (in the borrowed copy) is locked while we visit.
            return VisitGuard.IsVisiting && chestGuid == BoxGuidFor(MyName());
        }

        private static string MyName()
        {
            string name = MoonlightTogetherPlugin.DisplayName.Value;
            return string.IsNullOrEmpty(name) ? "Guest" : name;
        }

        // ---- guest side: stream the inventory ----

        private void GuestSendIfDue()
        {
            if (Time.time < nextSend) return;
            nextSend = Time.time + SendInterval;

            if (!VisitGuard.IsVisiting || GamePersistence.Instance == null) { lastSentHash = null; return; }
            GhostSession active = GhostSession.Active;
            if (active == null || !active.HandshakeOk) return;
            Inventory inventory = Chicken.Utilities.MonoBehaviourSingleton<GameInventory>.Exists
                ? Chicken.Utilities.MonoBehaviourSingleton<GameInventory>.Instance.Inventory
                : null;
            if (inventory == null) return;

            var entries = new List<Protocol.InvEntry>();
            var hash = new StringBuilder();
            foreach (InventorySlotPersistence slot in inventory.Slots)
            {
                if (slot == null || slot.ItemAsset == null || slot.Amount <= 0) continue;
                var entry = new Protocol.InvEntry(slot.ItemAsset.SerializedGuid,
                    (byte)slot.ItemQualityLevel, slot.Amount);
                entries.Add(entry);
                hash.Append(entry.Item).Append(':').Append(entry.Quality).Append(':').Append(entry.Amount).Append('|');
                if (entries.Count >= 255) break;
            }
            string h = hash.ToString();
            if (h == lastSentHash) return;
            lastSentHash = h;
            active.SendGuestInventory(MyName(), entries);
        }

        // ---- host side: keep the satchel mirrored ----

        private void HostApply(string guestName, Protocol.InvEntry[] entries)
        {
            if (VisitGuard.IsVisiting || GamePersistence.Instance == null || entries == null) return;
            GhostSession active = GhostSession.Active;
            if (active == null || !active.ServedWorld) return; // only the world owner keeps a satchel

            SerializedGuid guid = BoxGuidFor(guestName);
            activeBoxGuid = guid;
            lastFeedAt = Time.time;

            Chest chest = FindLiveChest(guid);
            if (chest == null)
            {
                if (!ExistsAnywhere(guid))
                {
                    chest = SpawnBox(guid, guestName);
                }
                if (chest == null) return; // exists in an unloaded room — mirrored on next feed there
            }
            WriteContents(chest, entries);
        }

        private static Chest FindLiveChest(SerializedGuid guid)
        {
            if (ViewsCollection.GridObjectViews.TryGet(guid, out IGridObjectView view) && view != null
                && view.TryGetGridComponent(out Chest chest))
            {
                return chest;
            }
            return null;
        }

        private static bool ExistsAnywhere(SerializedGuid guid)
        {
            foreach (RoomPersistence room in GamePersistence.Instance.Rooms)
            {
                foreach (GridObjectPersistence obj in room.GridObjects)
                {
                    if (obj != null && obj.Guid == guid) return true;
                }
            }
            return false;
        }

        private Chest SpawnBox(SerializedGuid guid, string guestName)
        {
            ItemAsset item = ResolveChestItem();
            if (item == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[GuestBox] No chest item asset found - satchel not created.");
                return null;
            }
            Vector2Int cell = GridSurface.TransformWorldToCell2D(SpikeUtil.SpawnPointInFront(1.5f));
            WorldActionSync.Applying = true; // never mirrored as a Place — the guid is shared by construction
            try
            {
                IGridObjectView view = IGridObjectView.InstantiateNew(guid,
                    new ItemEntry(item, 1, ItemQualityLevel.Regular, null, guestName + "'s Satchel"), cell, 0);
                MoonlightTogetherPlugin.Log.LogInfo($"[GuestBox] Created {guestName}'s satchel at {cell} ({guid}).");
                return view != null && view.TryGetGridComponent(out Chest chest) ? chest : null;
            }
            finally
            {
                WorldActionSync.Applying = false;
            }
        }

        private static readonly string[] ChestNameBlocklist =
            { "Treasure", "Card", "Shipping", "Chester", "Mimic", "Reward", "Gift" };

        private ItemAsset ResolveChestItem()
        {
            if (chestItem != null) return chestItem;

            string overrideName = MoonlightTogetherPlugin.GuestBoxItem.Value?.Trim();
            ItemAsset best = null;
            var candidates = new List<string>();
            foreach (ItemAsset item in Asset.GetAll<ItemAsset>())
            {
                if (item == null || item.GridObjectAddon == null || !item.name.Contains("Chest")) continue;
                candidates.Add(item.name);
                if (!string.IsNullOrEmpty(overrideName) && item.name == overrideName) { chestItem = item; break; }
                bool blocked = false;
                foreach (string bad in ChestNameBlocklist)
                {
                    if (item.name.Contains(bad)) { blocked = true; break; }
                }
                // Shortest unblocked name = the base variant ("Chest" beats "Chest_Fancy_Gold").
                if (!blocked && (best == null || item.name.Length < best.name.Length)) best = item;
            }
            chestItem ??= best;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[GuestBox] Satchel chest asset: {(chestItem != null ? chestItem.name : "NONE")} " +
                $"(candidates: {string.Join(", ", candidates)}; override cfg GuestBoxItem: '{overrideName}').");
            return chestItem;
        }

        private static void WriteContents(Chest chest, Protocol.InvEntry[] entries)
        {
            if (chest.Inventory == null) return;
            WorldActionSync.Applying = true; // ChestSync must not echo the mirror write
            try
            {
                foreach (InventorySlotPersistence slot in chest.Inventory.Slots)
                {
                    if (slot != null && slot.ItemAsset != null && slot.Amount > 0)
                    {
                        chest.Inventory.RemoveItemFromSlot(slot, slot.Amount);
                    }
                }
                foreach (Protocol.InvEntry entry in entries)
                {
                    ItemAsset item = Asset.Load<ItemAsset>(entry.Item);
                    if (item == null) continue;
                    chest.Inventory.AddItem(new ItemEntry(item, entry.Amount, (ItemQualityLevel)entry.Quality));
                }
            }
            finally
            {
                WorldActionSync.Applying = false;
            }
            ChestSync.RefreshIfWatching(chest);
        }
    }

    /// <summary>A live satchel is a mirror — block interaction while its guest is connected.</summary>
    [HarmonyPatch]
    internal static class GuestBoxLockPatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(typeof(Chest), nameof(Chest.ResolveInteraction))]
        private static bool BlockLiveSatchel(Chest __instance)
        {
            if (GuestBox.Instance == null || __instance.GridObjectPersistence == null) return true;
            if (!GuestBox.Instance.IsLockedBox(__instance.GridObjectPersistence.Guid)) return true;
            SessionHud.ShowNotice("This satchel is linked to its owner right now.\nIt unlocks when they leave.");
            return false;
        }
    }
}
