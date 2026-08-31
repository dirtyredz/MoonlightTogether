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

            // Ground-truth capture: what is actually on screen, already layer-resolved.
            List<ItemAsset> look = liveBody.GetComponentsInChildren<CustomizationTarget>(true)
                .SelectMany(t => t.AppliedCustomizations)
                .Where(i => i != null)
                .Distinct()
                .ToList();

            var persisted = GamePersistence.Instance.EntityCustomizations
                .FindOrCreate(AddressableLibrary<AssetLibrary>.Instance.PlayerEntity);
            log.LogInfo($"[AppearanceSpike] Live BodyView guid={liveBody.SerializedGuid} " +
                        $"persisted BodyView guid={persisted.BodyView.SerializedGuid} (differ while in a form).");

            // The would-be wire blob: pure GUIDs, nothing else crosses the wire.
            var blob = new StringBuilder("{\"items\":[");
            blob.Append(string.Join(",", look.Select(i => $"\"{i.SerializedGuid}\"")));
            blob.Append($"],\"bodyView\":\"{liveBody.SerializedGuid}\"}}");
            log.LogInfo($"[AppearanceSpike] Wire blob ({blob.Length} bytes, {look.Count} items): {blob}");

            MutateOneItem(look);

            // Round-trip: forget the objects, keep only guids, re-resolve like a receiving peer.
            List<ItemAsset> resolved = look
                .Select(i => Asset.Load<ItemAsset>(i.SerializedGuid, showError: true))
                .Where(i => i != null)
                .ToList();
            log.LogInfo($"[AppearanceSpike] Re-resolved {resolved.Count}/{look.Count} items via Asset.Load.");

            Transform playerT = player.transform;
            puppet = Object.Instantiate(
                AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
            puppet.transform.position = playerT.position - playerT.right * 2.5f;
            puppet.Character.transform.position = puppet.transform.position;
            puppet.SetupWithCustomizations(null, resolved, () =>
            {
                if (puppet == null) return;
                puppet.Character.LookAtPosition(playerT.position, LookAtType.Full, instant: true);
                log.LogInfo("[AppearanceSpike] Mutated-look puppet ready - it should differ from you by exactly one item.");
            }, setupEntityComponents: false);
        }

        /// <summary>Swap one customization for another item with the same slot; drop it if no swap exists.</summary>
        private static void MutateOneItem(List<ItemAsset> look)
        {
            var log = MoonlightTogetherPlugin.Log;
            for (int i = 0; i < look.Count; i++)
            {
                CustomizationItemAddon addon = look[i].CustomizationAddon;
                if (addon == null || addon.TargetIdentifierAsset == null) continue;

                ItemAsset replacement = Asset.GetAll<ItemAsset>().FirstOrDefault(candidate =>
                    candidate != look[i]
                    && candidate.CustomizationAddon != null
                    && candidate.CustomizationAddon.TargetIdentifierAsset == addon.TargetIdentifierAsset);
                if (replacement != null)
                {
                    log.LogInfo($"[AppearanceSpike] Mutation: '{look[i].name}' -> '{replacement.name}' (same slot '{addon.TargetIdentifierAsset.name}').");
                    look[i] = replacement;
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
