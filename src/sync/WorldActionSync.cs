using System.Collections.Generic;
using Chicken.Utilities;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 4 slice 2 — interaction sync. Symmetric action mirroring: each side plays its
    /// own copy normally, broadcasts its world-changing actions, and applies the peer's, so
    /// guest actions land in the HOST's real world (and the guest's copy tracks the host's
    /// play). Mirroring only runs when a visit ties the two worlds together: this side is
    /// visiting, or this side served its world to the peer.
    ///
    /// Verbs: Harvest (crop signal + forage/tree-shake patches), Water (threshold-edge
    /// patch), Destroy (the game's own grid-object-destroyed event — chop, shovel, clears).
    /// Applying sets a guard so an applied action is never re-captured (echo loop), and the
    /// produce-suppressor patch keeps replayed harvests from spraying items at the wrong
    /// player. A short recently-sent window keeps a harvest's own destroy from double-sending.
    /// </summary>
    internal sealed class WorldActionSync : MonoBehaviour
    {
        /// <summary>True while replaying a peer action — capture hooks must stay silent.</summary>
        internal static bool Applying;

        internal static WorldActionSync Instance;

        private const float DedupWindow = 2f;

        private readonly ObserverCollection observers = new ObserverCollection();
        private readonly Dictionary<SerializedGuid, float> recentlySent = new Dictionary<SerializedGuid, float>();
        private SessionSubscription session;

        private void Awake()
        {
            Instance = this;
            session = new SessionSubscription(s => s.OnWorldAction += Apply, s => s.OnWorldAction -= Apply);
        }

        private void OnDestroy() => observers.UnobserveAndClear();

        // EventBus signals are [StaticReload]: the game's StaticReloader WIPES their listener
        // lists at engine boot (SubsystemRegistration) — which runs AFTER plugin Awake, so a
        // listener registered there dies moments later (this is why harvest/destroy capture
        // shipped dead twice while the Harmony-based water capture worked). Subscribe from
        // the first Update instead — long after the wipe.
        private bool signalsHooked;

        private void Update()
        {
            if (!signalsHooked)
            {
                signalsHooked = true;
                observers.Listen(EventBus.OnPlantHarvest, HandleLocalCropHarvest);
                // OnGridObjectDestroyING, not Destroyed: instanced grid objects (bushes,
                // vegetation) never dispatch Destroyed — Destroying fires on BOTH paths, with
                // the persistence still intact.
                observers.Listen(EventBus.OnGridObjectDestroying, HandleLocalDestroying);
                observers.Listen(EventBus.OnTreeShook, HandleLocalTreeShake);
                observers.Listen(EventBus.OnGridObjectAddedToGrid, HandleLocalPlaced);
                MoonlightTogetherPlugin.Log.LogInfo("[ActionSync] Capture signals hooked (post-StaticReload).");
            }

            // Room builds fire AddedToGrid for EVERY object — hold placement capture through
            // the switch state plus a settle grace, so loads never spray Place messages.
            if (AppGameStateMachine.Instance != null && AppGameStateMachine.Instance.CurrentState is GameSwitchRoomState)
            {
                placeCaptureBlockedUntil = Time.time + 2f;
            }
            session.Update();
        }

        /// <summary>Mirroring applies only while a visit ties the two worlds together.</summary>
        internal static bool MirroringActive(out GhostSession active)
        {
            active = GhostSession.Active;
            return active != null && active.HandshakeOk
                   && (VisitGuard.IsVisiting || active.ServedWorld)
                   && GamePersistence.Instance != null;
        }

        // ---- capture (local player did something) ----

        private void HandleLocalCropHarvest(PlantHarvestableView view)
            => ReportHarvest(view != null ? view.GridObjectPersistence : null, "crop");

        internal void ReportHarvest(GridObjectPersistence obj, string source)
        {
            if (Applying || obj == null) return;
            if (!MirroringActive(out GhostSession peer)) return;
            MarkSent(obj.Guid);
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendWorldAction(Protocol.WorldVerb.Harvest,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                obj.Guid, default);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Sent {source} harvest of {obj.Guid}.");
        }

        internal static void ReportWatered(WaterableView view, WaterTypeAsset waterType)
        {
            if (Applying || view == null || view.GridObjectPersistence == null) return;
            if (!MirroringActive(out GhostSession peer)) return;
            Instance?.MarkSent(view.GridObjectPersistence.Guid);
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendWorldAction(Protocol.WorldVerb.Water,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                view.GridObjectPersistence.Guid,
                waterType != null ? waterType.SerializedGuid : default);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Sent watering of {view.GridObjectPersistence.Guid}.");
        }

        private void HandleLocalDestroying(IGridObjectView view) => HandleLocalDestroy(view?.GridObjectPersistence);

        private float placeCaptureBlockedUntil;

        private void HandleLocalTreeShake(TreeShakeInteractable shake)
            => SendVisual(Protocol.WorldVerb.TreeShake,
                shake != null ? shake.GetComponentInParent<GrowableView>()?.GridObjectPersistence : null, 1);

        private void HandleLocalPlaced(IGridObjectView view)
        {
            GridObjectPersistence obj = view?.GridObjectPersistence;
            if (Applying || obj == null || obj.ItemAsset == null) return;
            if (Time.time < placeCaptureBlockedUntil) return; // room build, not a player action
            if (WorldVisit.Instance != null && WorldVisit.Instance.Busy) return;
            if (!MirroringActive(out GhostSession peer)) return;
            MarkSent(obj.Guid);
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendWorldAction(Protocol.WorldVerb.Place,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                obj.Guid, obj.ItemAsset.SerializedGuid,
                obj.Position.x, obj.Position.y, obj.Rotation);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Sent placement of {obj.ItemAsset.name} at {obj.Position}.");
        }

        /// <summary>Visual/hit mirroring: peers should SEE work happening (tree wobble, bush
        /// damage stages, cut poofs), not just objects blinking out of existence.</summary>
        internal void SendVisual(Protocol.WorldVerb verb, GridObjectPersistence obj, int amount)
        {
            if (Applying || obj == null) return;
            if (!MirroringActive(out GhostSession peer)) return;
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendWorldAction(verb, room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid, obj.Guid, default, amount);
        }

        private void HandleLocalDestroy(GridObjectPersistence obj)
        {
            if (Applying || obj == null) return;
            bool mirroring = MirroringActive(out GhostSession peer);
            if (WorldVisit.Instance != null && WorldVisit.Instance.Busy) return; // world transitions
            if (WasJustSent(obj.Guid)) return; // a harvest's own destroy — the peer's replay destroys theirs
            if (!mirroring) return;
            MarkSent(obj.Guid);
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            peer.SendWorldAction(Protocol.WorldVerb.Destroy,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid,
                obj.Guid, default);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Sent destroy of {obj.Guid}.");
        }

        private void MarkSent(SerializedGuid guid) => recentlySent[guid] = Time.time;

        private bool WasJustSent(SerializedGuid guid)
            => recentlySent.TryGetValue(guid, out float at) && Time.time - at < DedupWindow;

        // ---- apply (peer did something; replay it here) ----

        private void Apply(Protocol.WorldVerb verb, SerializedGuid room, SerializedGuid roomInstance,
                           SerializedGuid obj, SerializedGuid extra, int amount, int aux, int aux2)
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
                    case Protocol.WorldVerb.Destroy: ApplyDestroy(obj, sameRoom); break;
                    case Protocol.WorldVerb.TreeShake: ApplyTreeShake(obj, sameRoom, amount); break;
                    case Protocol.WorldVerb.ScytheHit: ApplyScytheHit(obj, sameRoom, amount); break;
                    case Protocol.WorldVerb.Place: ApplyPlace(obj, extra, sameRoom, amount, aux, aux2); break;
                    case Protocol.WorldVerb.ChestState: ApplyChestState(obj, sameRoom, amount); break;
                    case Protocol.WorldVerb.ChopDamage: ApplyChopDamage(obj, sameRoom, amount); break;
                    case Protocol.WorldVerb.PickupTaken: PickupSync.ApplyTaken(obj, sameRoom); break;
                    case Protocol.WorldVerb.ChestDelta: ChestSync.Apply(obj, extra, amount, aux, sameRoom); break;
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
            if (!gridView.TryGetGridComponent(out IHarvestable harvestable) || harvestable == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[ActionSync] Harvest target {obj} has no harvestable component - skipped.");
                return;
            }
            if (!harvestable.IsHarvestable)
            {
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Harvest of {obj}: already harvested here - nothing to do.");
                return;
            }
            harvestable.HarvestAndDestroyIfNeeded(); // produce stays put: PickupSuppressorPatch (Applying)
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied peer harvest of {obj}.");
        }

        private static void ApplyDestroy(SerializedGuid obj, bool sameRoom)
        {
            if (!sameRoom)
            {
                MoonlightTogetherPlugin.Log.LogWarning(
                    $"[ActionSync] Peer destroyed {obj} in a room we don't have loaded - not applied (v1).");
                return;
            }
            if (ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView gridView) && gridView != null)
            {
                gridView.DestroyAsGridObject(0f, updateNavigationGraph: true);
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied peer destroy of {obj}.");
            }
            else
            {
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Destroy of {obj}: already gone here - nothing to do.");
            }
        }

        private static void ApplyTreeShake(SerializedGuid obj, bool sameRoom, int amount)
        {
            // Pure presentation (wobble + leaf particles + winter snow) — no loot, no state.
            if (!sameRoom) return;
            if (ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView view) && view != null
                && view.TryGetGridComponent(out ITreeGridComponent tree) && tree != null)
            {
                tree.Shake();
                // amount 1 = a real shake: the ghost also plays the grab-and-shake animation
                // (per-tree ShakeAsset trigger). Chop feedback (0) keeps the tool swing only.
                if (amount == 1 && view is GridObjectView mono)
                {
                    var trigger = mono.GetComponentInChildren<TreeShakeInteractable>()?.ShakeAsset?.ShakeAnimationTrigger;
                    if (trigger != null) GhostSession.Active?.FireGhostTrigger(trigger);
                }
            }
        }

        private static void ApplyPlace(SerializedGuid obj, SerializedGuid itemGuid, bool sameRoom, int x, int y, int rotation)
        {
            if (!sameRoom)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[ActionSync] Peer placed {obj} in a room we don't have loaded - not applied (v1).");
                return;
            }
            if (ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView existing) && existing != null)
            {
                // Same guid already present = the peer MOVED it (remove + re-add fires the
                // placement event with the existing identity). Replay as a move.
                var newPos = new Vector2Int(x, y);
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] {obj} already exists - applying as a move to {newPos}.");
                existing.RemoveFromGrid();
                existing.SetPosition(newPos);
                if (existing.GridObjectPersistence != null) existing.GridObjectPersistence.Rotation = rotation;
                existing.AddToGrid();
                return;
            }
            ItemAsset item = Asset.Load<ItemAsset>(itemGuid);
            if (item == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[ActionSync] Placement of unknown item {itemGuid} - skipped.");
                return;
            }
            var position = new Vector2Int(x, y);
            IGridObjectView.InstantiateNew(obj, new ItemEntry(item), position, rotation);
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied peer placement of {item.name} at {position}.");
        }

        /// <summary>
        /// Mirror axe damage exactly, and let the peer's tree kill ITSELF: partial damage is
        /// written directly (plus a wobble); on the killing hit we rewind to one-hit-from-death
        /// and call the component's own Chop(), so the full authored death path — fall
        /// animation, stump growstage transition, young-tree poof — runs locally. Loot and
        /// produce are suppressed while applying (the actor already got theirs). The standing
        /// tree uses a strict &gt; death check while stump/fallen use &gt;=, hence the
        /// type-aware thresholds.
        /// </summary>
        private static void ApplyChopDamage(SerializedGuid obj, bool sameRoom, int delta)
        {
            if (!sameRoom || delta <= 0) return;
            if (!ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView view) || view == null) return;
            if (!view.TryGetGridComponent(out ITreeGridComponent tree) || tree == null) return;

            var traverse = Traverse.Create(tree);
            DamagePersistence dp = traverse.Property("DamagePersistence").GetValue<DamagePersistence>();
            if (dp == null) return;

            bool strictDeath = tree is ChopTreeGridComponent; // standing tree: Damage > health
            string healthField = tree is ChopStumpGridComponent ? "healthStump" : "healthTree";
            var healthRef = traverse.Field(healthField).GetValue<ItemParameterRef<int>>();
            if (healthRef == null) return;
            int health = healthRef.GetValue(tree as UnityEngine.Object, throwError: false);

            bool alreadyDead = strictDeath ? dp.Damage > health : dp.IsDead(health);
            if (alreadyDead) return;

            int target = dp.Damage + delta;
            bool kills = strictDeath ? target > health : target >= health;
            if (!kills)
            {
                dp.Damage = target;
                tree.Shake(); // hit feedback
                MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied chop damage {delta} to {obj} ({dp.Damage}/{health}).");
                return;
            }

            dp.Damage = strictDeath ? health : health - 1;
            tree.Chop(); // the killing blow, through the component's own death path
            MoonlightTogetherPlugin.Log.LogInfo($"[ActionSync] Applied fatal chop to {obj} - its own fell/destroy path ran.");
        }

        private static void ApplyChestState(SerializedGuid obj, bool sameRoom, int amount)
        {
            // Lid visual + sound only — the peer's inventory screen stays their own business.
            if (!sameRoom) return;
            if (ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView view) && view != null
                && view.TryGetGridComponent(out Chest chest) && chest != null)
            {
                if (amount == 1) chest.Open();
                else chest.Close();
            }
        }

        private static void ApplyScytheHit(SerializedGuid obj, bool sameRoom, int damage)
        {
            // Replay the HIT itself — damage stages, cut VFX, and (on the killing hit) the
            // death poof all run this side's own code. Senders only emit this for
            // vegetation/grass, never for harvestable plants (those mirror as Harvest).
            if (!sameRoom || damage <= 0) return;
            if (ViewsCollection.GridObjectViews.TryGet(obj, out IGridObjectView view) && view != null
                && view.TryGetGridComponent(out IScytheInteractable scythe) && scythe != null)
            {
                scythe.HandleScytheHit(null, damage);
            }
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
}
