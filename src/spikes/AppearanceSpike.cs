using System.Collections.Generic;
using System.Linq;
using System.Text;
using Chicken.Utilities;
using Minigames.Core;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Spike 0c (PLAN.md) — proves the network appearance payload round-trips. Captures the
    /// ground-truth resolved look off the live body (every <c>CustomizationTarget.AppliedCustomizations</c>),
    /// serializes it to GUIDs (logged as the would-be wire blob), deliberately mutates one item,
    /// re-resolves the GUIDs through <c>Asset.Load</c>, and spawns a puppet from the result.
    /// A visibly different outfit on the puppet = the blob survives a guid round-trip.
    ///
    /// Also observational for forms: pressing the key while in bat/cat form logs the live
    /// BodyView guid vs the persistence one, and shows what the fixed-rig puppet renders —
    /// answering PLAN.md's open form-mirroring question empirically.
    /// </summary>
    internal sealed class AppearanceSpike : MonoBehaviour
    {
        private MinigameCharacterView puppet;

        private void Update()
        {
            if (!UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.AppearanceKey.Value)) return;
            if (puppet == null) Spawn();
            else Despawn();
        }

        private void Spawn()
        {
            var log = MoonlightTogetherPlugin.Log;
            if (!AssetLibrary.Exists
                || !MonoBehaviourSingleton<PlayerView>.Exists
                || !MonoBehaviourSingleton<RoomContainers>.Exists)
            {
                log.LogWarning("[AppearanceSpike] Not in a loaded world yet - load a save first.");
                return;
            }

            PlayerView player = MonoBehaviourSingleton<PlayerView>.Instance;
            BodyViewAsset liveBody = player.Customization.BodyView;
            if (liveBody == null)
            {
                log.LogWarning("[AppearanceSpike] Player has no BodyView yet.");
                return;
            }

            var persisted = GamePersistence.Instance.EntityCustomizations
                .FindOrCreate(AddressableLibrary<AssetLibrary>.Instance.PlayerEntity);
            bool inForm = liveBody.SerializedGuid != persisted.BodyView.SerializedGuid
                          || liveBody.GetComponentsInChildren<CustomizationTarget>(true)
                                 .SelectMany(t => t.AppliedCustomizations).Count(i => i != null) < 5;
            log.LogInfo($"[AppearanceSpike] Live BodyView guid={liveBody.SerializedGuid} " +
                        $"persisted BodyView guid={persisted.BodyView.SerializedGuid} inForm={inForm}.");

            Transform playerT = SpikeUtil.PlayerBody;
            Vector3 spawnPos = SpikeUtil.GroundSnap(playerT.position + playerT.forward * 2.2f - playerT.right * 1.2f);
            puppet = Object.Instantiate(
                AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
            puppet.transform.position = spawnPos;
            puppet.Character.transform.position = spawnPos;
            SpikeUtil.LogSpawn("[AppearanceSpike]", spawnPos);

            if (inForm)
            {
                // Round-1 finding: the live rig only wears form-layer items while in bat/cat form
                // (2 VFX items -> blank mannequin). Persistence keeps the full human wardrobe, and
                // Setup(null,...) runs the layer solver over it — so a ghost of a formed friend
                // renders as their human self, the intended Phase-1 behavior. True bat/cat ghost
                // bodies need a BodyView swap (backlogged).
                log.LogInfo("[AppearanceSpike] You are in a form - rendering your HUMAN look from persistence (solver path, no mutation).");
                puppet.Setup(null, () =>
                {
                    if (puppet == null) return;
                    puppet.Character.LookAtPosition(playerT.position, LookAtType.Full, instant: true);
                    log.LogInfo("[AppearanceSpike] Form-mode puppet ready - it should be your fully-dressed human self.");
                }, setupEntityComponents: false);
                return;
            }

            // Human form: ground-truth capture off the live rig, already layer-resolved.
            List<ItemAsset> look = liveBody.GetComponentsInChildren<CustomizationTarget>(true)
                .SelectMany(t => t.AppliedCustomizations)
                .Where(i => i != null)
                .Distinct()
                .ToList();

            // The would-be wire blob: pure GUIDs, nothing else crosses the wire.
            var blob = new StringBuilder("{\"items\":[");
            blob.Append(string.Join(",", look.Select(i => $"\"{i.SerializedGuid}\"")));
            blob.Append($"],\"bodyView\":\"{persisted.BodyView.SerializedGuid}\"}}");
            log.LogInfo($"[AppearanceSpike] Wire blob ({blob.Length} bytes, {look.Count} items): {blob}");

            MutateOneItem(look);

            // Round-trip: forget the objects, keep only guids, re-resolve like a receiving peer.
            List<ItemAsset> resolved = look
                .Select(i => Asset.Load<ItemAsset>(i.SerializedGuid, showError: true))
                .Where(i => i != null)
                .ToList();
            log.LogInfo($"[AppearanceSpike] Re-resolved {resolved.Count}/{look.Count} items via Asset.Load.");

            puppet.SetupWithCustomizations(null, resolved, () =>
            {
                if (puppet == null) return;
                puppet.Character.LookAtPosition(playerT.position, LookAtType.Full, instant: true);
                log.LogInfo("[AppearanceSpike] Mutated-look puppet ready - it should differ from you by exactly one item.");
            }, setupEntityComponents: false);
        }

        /// <summary>
        /// Swap one customization for another item in the same slot, preferring slots you can
        /// actually see across the room (round-1 picked makeup — invisible at 2m).
        /// </summary>
        private static void MutateOneItem(List<ItemAsset> look)
        {
            var log = MoonlightTogetherPlugin.Log;
            string[] preferredSlots = { "Hair", "Top", "Bottom", "Outfit", "Shirt", "Dress", "Shoe" };

            int Rank(ItemAsset item)
            {
                string slot = item.CustomizationAddon?.TargetIdentifierAsset?.name ?? "";
                for (int p = 0; p < preferredSlots.Length; p++)
                {
                    if (slot.Contains(preferredSlots[p])) return p;
                }
                return preferredSlots.Length;
            }

            foreach (ItemAsset original in look.Where(i => i.CustomizationAddon?.TargetIdentifierAsset != null).OrderBy(Rank))
            {
                CustomizationItemAddon addon = original.CustomizationAddon;
                ItemAsset replacement = Asset.GetAll<ItemAsset>().FirstOrDefault(candidate =>
                    candidate != original
                    && candidate.CustomizationAddon != null
                    && candidate.CustomizationAddon.TargetIdentifierAsset == addon.TargetIdentifierAsset);
                if (replacement != null)
                {
                    log.LogInfo($"[AppearanceSpike] Mutation: '{original.name}' -> '{replacement.name}' (slot '{addon.TargetIdentifierAsset.name}').");
                    look[look.IndexOf(original)] = replacement;
                    return;
                }
            }
            if (look.Count > 0)
            {
                log.LogInfo($"[AppearanceSpike] Mutation: no same-slot alternative found; dropping '{look[^1].name}' instead.");
                look.RemoveAt(look.Count - 1);
            }
        }

        private void Despawn()
        {
            Object.Destroy(puppet.gameObject);
            puppet = null;
            MoonlightTogetherPlugin.Log.LogInfo("[AppearanceSpike] Puppet despawned.");
        }
    }
}
