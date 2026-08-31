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
