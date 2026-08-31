using Chicken.Utilities;
using Minigames.Core;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Spike 0b (PLAN.md) — the kill-criteria spike. Spawns the game's own player-look puppet
    /// (<c>MinigameCharacterView</c>, the Red Light Green Light rig) wearing the local player's
    /// current outfit, and walks it in a circle with a live gait. Proves the entire Phase-1
    /// visual with zero networking.
    ///
    /// Save-safety is by construction: <c>setupEntityComponents:false</c> skips all GUID
    /// registration (registering under PlayerEntity would DESTROY parts of the real player —
    /// see docs/GOTCHAS.md), and nothing here writes persistence. The customization count is
    /// logged before/after as a tripwire.
    /// </summary>
    internal sealed class GhostSpike : MonoBehaviour
    {
        private const float CircleRadius = 1.5f;
        private const float WalkSpeed = 1.2f; // m/s; RLGL contestants walk at ~1

        private MinigameCharacterView puppet;
        private bool lookReady;
        private Vector3 circleCenter;
        private float circleAngle;
        private int customizationCountAtSpawn = -1;

        private void Update()
        {
            // UnityEngine.Input fully qualified: the game ships its own global `Input` class.
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.GhostKey.Value))
            {
                if (puppet == null) Spawn();
                else Despawn();
            }

            if (puppet == null)
            {
                // Room switches destroy everything in RoomContainers, our puppet included.
                if (lookReady)
                {
                    MoonlightTogetherPlugin.Log.LogInfo("[GhostSpike] Puppet was destroyed externally (room switch?). State reset.");
                    lookReady = false;
                }
                return;
            }

            if (lookReady) DriveCircle();
        }

        private void Spawn()
        {
            if (!AssetLibrary.Exists
                || !MonoBehaviourSingleton<PlayerView>.Exists
                || !MonoBehaviourSingleton<RoomContainers>.Exists)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[GhostSpike] Not in a loaded world yet - load a save first.");
                return;
            }

            customizationCountAtSpawn = GamePersistence.Instance.EntityCustomizations.Count;

            Transform player = MonoBehaviourSingleton<PlayerView>.Instance.transform;
            circleCenter = player.position + player.right * 2.5f;
            circleAngle = 0f;

            puppet = Object.Instantiate(
                AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
            puppet.transform.position = circleCenter + new Vector3(CircleRadius, 0f, 0f);
            puppet.Character.transform.position = puppet.transform.position;

            MoonlightTogetherPlugin.Log.LogInfo("[GhostSpike] Puppet spawned, applying player customizations...");
            puppet.Setup(null, HandleLookApplied, setupEntityComponents: false);
        }

        private void HandleLookApplied()
        {
            // Setup can complete after a despawn or room switch already destroyed the puppet.
            if (puppet == null) return;
            lookReady = true;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[GhostSpike] Customizations applied - puppet should look like you. " +
                $"EntityCustomizations count {customizationCountAtSpawn} -> {GamePersistence.Instance.EntityCustomizations.Count} (must be unchanged).");
        }

        private void DriveCircle()
        {
            // Exactly the game's own puppet drive loop (RedLightGreenLightContestant.Update):
            // move the character transform, face the walk direction, feed the Speed float.
            circleAngle += WalkSpeed / CircleRadius * Time.deltaTime;
            Vector3 offset = new Vector3(Mathf.Cos(circleAngle), 0f, Mathf.Sin(circleAngle)) * CircleRadius;
            Vector3 tangent = new Vector3(-Mathf.Sin(circleAngle), 0f, Mathf.Cos(circleAngle));

            puppet.Character.transform.position = circleCenter + offset;
            puppet.Character.LookAtDirection(tangent, LookAtType.Full);
            puppet.Animator.SetFloat(AddressableLibrary<AnimatorParameterLibrary>.Instance.Speed, WalkSpeed);
        }

        private void Despawn()
        {
            lookReady = false;
            Object.Destroy(puppet.gameObject);
            puppet = null;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[GhostSpike] Puppet despawned. EntityCustomizations count now " +
                $"{GamePersistence.Instance.EntityCustomizations.Count} (was {customizationCountAtSpawn} at spawn).");
        }
    }
}
