using Chicken.Utilities;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Mirrors every real tool swing, not just the first: a held button repeats swings inside
    /// ONE interaction state, so the old state-entry capture fired once while the player kept
    /// swinging. Each actual swing fires the held tool's use-trigger through the game's
    /// SetTrigger(AnimatorParameterAsset) extension — this postfix captures exactly those
    /// (local player's animator + the held tool's own trigger) and sends one ToolUse per
    /// swing. GhostPuppet.FiringGhostTrigger guards against echoing the ghost's own replayed
    /// triggers back over the wire.
    /// </summary>
    [HarmonyPatch]
    internal static class ToolSwingCapture
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(AnimationParameterExtensions), nameof(AnimationParameterExtensions.SetTrigger),
            typeof(Animator), typeof(AnimatorParameterAsset), typeof(bool))]
        private static void AfterSetTrigger(Animator animator, AnimatorParameterAsset parameterAsset)
        {
            if (GhostPuppet.FiringGhostTrigger || WorldActionSync.Applying) return;
            GhostSession session = GhostSession.Active;
            if (session == null || !session.HandshakeOk) return;
            if (GamePersistence.Instance == null || !MonoBehaviourSingleton<PlayerView>.Exists) return;
            if (animator != MonoBehaviourSingleton<PlayerView>.Instance.Animator) return;

            ItemAsset held = GamePersistence.Instance.Player.GrabbedItemEntry.ItemAsset;
            if (held == null || held.ToolAddon == null || held.ToolAddon.AnimatorTriggerUse != parameterAsset) return;

            session.SendToolUse();
        }
    }
}
