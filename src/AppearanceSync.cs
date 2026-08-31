using System.Collections.Generic;
using System.Linq;
using Chicken.Utilities;

namespace MoonlightTogether
{
    /// <summary>
    /// Captures the local player's look as GUIDs and resolves a peer's GUIDs back to assets.
    /// Capture reads the live rig (ground truth, layer-resolved) — but only outside vampire
    /// forms: in bat/cat form the rig wears just the form VFX items (docs/GOTCHAS.md), so the
    /// last good human capture is cached and sent instead. Ghosts of formed friends therefore
    /// render as their dressed human self (PLAN.md v1 behavior).
    /// </summary>
    internal static class AppearanceSync
    {
        private static SerializedGuid cachedBody;
        private static SerializedGuid[] cachedItems;

        internal static bool TryCaptureLook(out Protocol.Appearance appearance, string displayName)
        {
            appearance = default;
            if (!MonoBehaviourSingleton<PlayerView>.Exists) return false;

            PlayerView player = MonoBehaviourSingleton<PlayerView>.Instance;
            BodyViewAsset liveBody = player.Customization.BodyView;
            // FindOrCreate never creates here: the player's entry provably exists in any
            // loaded save (docs/DECISIONS.md 2026-08-31; count verified stable in testing).
            var persisted = GamePersistence.Instance.EntityCustomizations
                .FindOrCreate(AddressableLibrary<AssetLibrary>.Instance.PlayerEntity);

            if (liveBody != null)
            {
                SerializedGuid[] liveItems = liveBody.GetComponentsInChildren<CustomizationTarget>(true)
                    .SelectMany(t => t.AppliedCustomizations)
                    .Where(i => i != null)
                    .Distinct()
                    .Select(i => i.SerializedGuid)
                    .ToArray();
                bool inForm = liveBody.SerializedGuid != persisted.BodyView.SerializedGuid || liveItems.Length < 5;
                if (!inForm)
                {
                    cachedBody = persisted.BodyView.SerializedGuid;
                    cachedItems = liveItems;
                }
            }

            if (cachedItems == null) return false; // session started while in a form; retry later
            appearance = new Protocol.Appearance(displayName, cachedBody, cachedItems);
            return true;
        }

        internal static List<ItemAsset> Resolve(IEnumerable<SerializedGuid> guids)
            => guids.Select(g => Asset.Load<ItemAsset>(g)) // unknown guids (version drift) load null
                .Where(i => i != null)
                .ToList();
    }
}
