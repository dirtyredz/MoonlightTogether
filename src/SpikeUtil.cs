using Chicken.Utilities;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Shared spike helpers. Lesson from the first test round: sideways same-height offsets put
    /// puppets inside walls/terrain and read as "the key did nothing" — every spawn now goes in
    /// front of the player, ground-snapped, with positions logged.
    /// </summary>
    internal static class SpikeUtil
    {
        /// <summary>
        /// The transform that actually moves. The PlayerView ROOT stays at the scene origin
        /// forever — the body is the Mover's transform (see docs/GOTCHAS.md; DeadReckoning's
        /// SkullGuide.PlayerPos does the same).
        /// </summary>
        internal static Transform PlayerBody => MonoBehaviourSingleton<PlayerView>.Instance.Mover.transform;

        /// <summary>A ground-snapped point in front of the player.</summary>
        internal static Vector3 SpawnPointInFront(float distance)
        {
            Transform player = PlayerBody;
            return GroundSnap(player.position + player.forward * distance);
        }

        /// <summary>Snap a position to the ground via the game's own ground mask; falls back to the input Y.</summary>
        internal static Vector3 GroundSnap(Vector3 pos)
        {
            LayerMask mask = AddressableLibrary<AssetLibrary>.Instance.GroundLayerMask;
            if (Physics.Raycast(pos + Vector3.up * 2.5f, Vector3.down, out RaycastHit hit, 8f, mask))
            {
                pos.y = hit.point.y;
            }
            return pos;
        }

        /// <summary>
        /// Full nested state path, e.g. "PlayerInteractionStateMachine/PlayerFishingStateMachine/
        /// FishingCastState". Activities live in NESTED machines — the top-level CurrentState only
        /// names the outer machine, so descend to the leaf. Read live each frame, never exit
        /// events (docs/GOTCHAS.md).
        /// </summary>
        internal static string StatePath(StateMachine machine)
        {
            var path = new System.Text.StringBuilder();
            State current = machine.CurrentState;
            int depth = 0;
            while (current != null && depth++ < 8)
            {
                if (path.Length > 0) path.Append('/');
                path.Append(current.GetType().Name);
                current = (current as StateMachine)?.CurrentState;
            }
            return path.ToString();
        }

        internal static void LogSpawn(string tag, Vector3 puppetPos)
        {
            Vector3 playerPos = PlayerBody.position;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"{tag} Spawned at {puppetPos} (you are at {playerPos}, distance {Vector3.Distance(puppetPos, playerPos):F1}m) - it should be right in front of you.");
        }
    }
}
