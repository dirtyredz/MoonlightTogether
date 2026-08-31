using Chicken.Utilities;
using Minigames.Core;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Spike 0e (PLAN.md) — the first real networked ghost. Run TWO game instances on this PC
    /// (see TESTING.md for the second-instance launch trick), press the key in both, and each
    /// shows the other player as a live ghost over loopback UDP: position, facing, gait, state
    /// flags, and one-shot actions, through the same ITransport seam the Steam transport will
    /// implement. Spike limitation: the ghost wears the LOCAL save's look (appearance blob
    /// sync is proven separately in 0c and wired up in Phase 1), and there is no room gating.
    /// </summary>
    internal sealed class LanGhostSpike : MonoBehaviour
    {
        private const float SendInterval = 0.05f; // 20Hz
        private const float PeerTimeout = 3f;

        private ITransport transport;
        private MinigameCharacterView ghost;
        private bool ghostReady;

        private float nextSend;
        private string lastSentState = "";

        private Protocol.Presence target;
        private bool hasTarget;
        private float lastPacketAt;
        private float nextStatusLog;

        private void Update()
        {
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.LanGhostKey.Value))
            {
                if (transport == null) StartSession();
                else StopSession();
            }
            if (transport == null) return;

            transport.Poll();
            SendPresence();
            DriveGhost();
        }

        private void StartSession()
        {
            transport = new LanTransport();
            transport.OnMessage += HandleMessage;
            lastPacketAt = -999f;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[LanGhost] Session started ({transport.Describe()}). Start the other instance and press the key there too.");
        }

        private void StopSession()
        {
            transport.Dispose();
            transport = null;
            DespawnGhost();
            MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Session stopped.");
        }

        private void SendPresence()
        {
            if (!WorldReady() || Time.time < nextSend) return;
            nextSend = Time.time + SendInterval;

            PlayerView player = MonoBehaviourSingleton<PlayerView>.Instance;
            Transform body = player.Mover.transform;
            string statePath = SpikeUtil.StatePath(player.StateMachine);

            var flags = Protocol.StateFlags.None;
            if (statePath.Contains("Sit")) flags |= Protocol.StateFlags.Sitting;
            if (statePath.Contains("Fishing")) flags |= Protocol.StateFlags.Fishing;
            if (statePath.Contains("Broom")) flags |= Protocol.StateFlags.BroomRiding;
            if (statePath.Contains("Consume") || statePath.Contains("Eat")) flags |= Protocol.StateFlags.Eating;

            transport.Send(Protocol.EncodePresence(new Protocol.Presence(
                body.position, body.eulerAngles.y, player.Mover.DesiredSmoothVelocity.magnitude, flags)));

            if (statePath != lastSentState)
            {
                if (statePath.Contains("Harvest") && !lastSentState.Contains("Harvest"))
                {
                    transport.Send(Protocol.EncodeAction(Protocol.ActionId.Harvest));
                }
                lastSentState = statePath;
            }
        }

        private void HandleMessage(byte[] data)
        {
            if (Protocol.TryDecodePresence(data, out Protocol.Presence p))
            {
                target = p;
                hasTarget = true;
                lastPacketAt = Time.time;
            }
            else if (Protocol.TryDecodeAction(data, out Protocol.ActionId action)
                     && ghostReady && action == Protocol.ActionId.Harvest)
            {
                ghost.Animator.SetTrigger(AddressableLibrary<AnimatorParameterLibrary>.Instance.Harvest);
            }
        }

        private void DriveGhost()
        {
            if (ghost == null && ghostReady) ghostReady = false; // room switch destroyed it

            bool peerAlive = hasTarget && Time.time - lastPacketAt < PeerTimeout;
            if (!peerAlive)
            {
                if (ghost != null)
                {
                    MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Peer timed out - ghost despawned.");
                    DespawnGhost();
                }
                return;
            }

            if (ghost == null)
            {
                if (!WorldReady()) return;
                ghost = Object.Instantiate(
                    AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                    MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
                ghost.transform.position = target.Pos;
                ghost.Character.transform.position = target.Pos;
                ghost.Setup(null, () => { if (ghost != null) ghostReady = true; }, setupEntityComponents: false);
                MoonlightTogetherPlugin.Log.LogInfo($"[LanGhost] Peer detected - ghost spawned at {target.Pos}.");
                return;
            }
            if (!ghostReady) return;

            // Smooth toward the 20Hz target; snap if the peer teleported (room change, warp).
            Vector3 current = ghost.Character.transform.position;
            ghost.Character.transform.position = Vector3.Distance(current, target.Pos) > 8f
                ? target.Pos
                : Vector3.Lerp(current, target.Pos, 12f * Time.deltaTime);
            ghost.Character.LookAtDirection(Quaternion.Euler(0f, target.Yaw, 0f) * Vector3.forward, LookAtType.Full);

            var lib = AddressableLibrary<AnimatorParameterLibrary>.Instance;
            ghost.Animator.SetFloat(lib.Speed, target.Speed);
            ghost.Animator.SetBool(lib.IsSitting, (target.Flags & Protocol.StateFlags.Sitting) != 0);
            ghost.Animator.SetBool(lib.IsFishing, (target.Flags & Protocol.StateFlags.Fishing) != 0);
            ghost.Animator.SetBool(lib.IsBroomRiding, (target.Flags & Protocol.StateFlags.BroomRiding) != 0);
            ghost.Animator.SetBool(lib.IsEating, (target.Flags & Protocol.StateFlags.Eating) != 0);

            if (Time.time >= nextStatusLog)
            {
                nextStatusLog = Time.time + 5f;
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"[LanGhost] Ghost at {target.Pos}, speed {target.Speed:F1}, flags {target.Flags}.");
            }
        }

        private void DespawnGhost()
        {
            if (ghost != null) Object.Destroy(ghost.gameObject);
            ghost = null;
            ghostReady = false;
            hasTarget = false;
        }

        private static bool WorldReady()
            => AssetLibrary.Exists
               && MonoBehaviourSingleton<PlayerView>.Exists
               && MonoBehaviourSingleton<RoomContainers>.Exists;

        private void OnDestroy() => transport?.Dispose();
    }
}
