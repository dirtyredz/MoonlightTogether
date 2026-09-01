using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Glues a ghost's held-item visual to its hand every frame — the same math
    /// `ItemView.ProcessPosition` uses for the local player (grab-locator vs HoldPivot delta),
    /// which is inert on ghosts because it's hardwired to the PlayerView singleton and the
    /// local grabbed item. Never call `ItemView.TriggerEquip` for ghosts (docs/GOTCHAS.md) —
    /// it mutates the LOCAL player's animator.
    /// </summary>
    internal sealed class GhostHeldItem : MonoBehaviour
    {
        private ItemView view;
        private Transform grabLocator;

        internal static void Attach(ItemView itemView, Transform locator)
        {
            var follower = itemView.gameObject.AddComponent<GhostHeldItem>();
            follower.view = itemView;
            follower.grabLocator = locator;
            follower.Snap();
        }

        /// <summary>
        /// Where a ghost holds things. The minigame puppet rig ships with its
        /// BodyViewAsset.Locators UNWIRED (puppets never hold items in the minigames), so
        /// cascade: any wired locator component → a transform named like the grab locator →
        /// the right-hand bone (the skeleton is shared with the player rig, so the named node
        /// usually exists even where the wiring doesn't).
        /// </summary>
        internal static Transform FindGrabLocator(Minigames.Core.MinigameCharacterView ghost, string tag)
        {
            foreach (BodyViewAsset rig in ghost.GetComponentsInChildren<BodyViewAsset>(true))
            {
                if (rig.Locators != null && rig.Locators.ItemGrabLocator != null
                    && rig.Locators.ItemGrabLocator.IsChildOf(ghost.transform))
                {
                    return rig.Locators.ItemGrabLocator;
                }
            }

            Transform[] all = ghost.GetComponentsInChildren<Transform>(true);
            foreach (Transform t in all)
            {
                string n = t.name.ToLowerInvariant();
                if (n.Contains("itemgrab") || n.Contains("grablocator") || n.Contains("item_grab"))
                {
                    return t;
                }
            }
            foreach (Transform t in all)
            {
                string n = t.name.ToLowerInvariant();
                if (n.Contains("hand") && (n.Contains("_r") || n.Contains("right") || n.EndsWith(".r")))
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Grab locator fallback: right-hand bone '{t.name}'.");
                    return t;
                }
            }
            MoonlightTogetherPlugin.Log.LogWarning($"{tag} No grab locator anywhere on the ghost rig.");
            return null;
        }

        private void LateUpdate() => Snap();

        private void Snap()
        {
            if (view == null || view.HoldPivot == null || grabLocator == null) return;
            Transform t = view.transform;
            Transform pivot = view.HoldPivot;
            t.localScale = new Vector3(1f / pivot.localScale.x, 1f / pivot.localScale.y, 1f / pivot.localScale.z);
            t.position += grabLocator.position - pivot.position;
            t.rotation = grabLocator.rotation * Quaternion.Inverse(pivot.rotation) * t.rotation;
        }
    }
}
