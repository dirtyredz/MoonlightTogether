using System.Collections.Generic;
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
        private const float SendInterval = 0.05f;      // presence, 20Hz
        private const float AppearanceInterval = 5f;   // periodic resend covers loss + late join
        private const float PeerTimeout = 3f;

        private ITransport transport;
        private MinigameCharacterView ghost;
        private Animator ghostAnim; // the inner Unity Animator, driven directly (see spawn)
        private int idleStateHash;  // captured at spawn; the deadlock-rescue target
        private float stoppedSince = -1f;
        private bool ghostReady;
        private string appliedLookKey;

        // Snapshot interpolation: render the ghost InterpDelay in the past, gliding between two
        // buffered samples — never chase the newest packet (lerp-chasing a 20Hz staircase makes
        // sawtooth motion; the offline delay-replay twin proved buffered playback is smooth).
        private const float InterpDelay = 0.15f;
        private readonly struct Snap
        {
            public readonly float At;
            public readonly Protocol.Presence P;
            public Snap(float at, Protocol.Presence p) { At = at; P = p; }
        }
        private readonly List<Snap> snaps = new List<Snap>(64);

        private float nextSend;
        private float nextAppearanceSend;
        private string lastSentState = "";

        private Protocol.Presence target;
        private Protocol.Appearance peerLook;
        private bool hasTarget;
        private bool hasPeerLook;
        private float lastPacketAt;
        private float nextStatusLog;
        private int spawnCount;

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

            RoomAsset room = GamePersistence.CurrentRoomAsset;
            transport.Send(Protocol.EncodePresence(new Protocol.Presence(
                body.position, body.eulerAngles.y, player.Mover.DesiredSmoothVelocity.magnitude, flags,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid)));

            if (Time.time >= nextAppearanceSend
                && AppearanceSync.TryCaptureLook(out Protocol.Appearance myLook, MoonlightTogetherPlugin.DisplayName.Value))
            {
                nextAppearanceSend = Time.time + AppearanceInterval;
                transport.Send(Protocol.EncodeAppearance(myLook));
            }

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
                snaps.Add(new Snap(Time.time, p));
                if (snaps.Count > 64) snaps.RemoveAt(0);
            }
            else if (Protocol.TryDecodeAppearance(data, out Protocol.Appearance look))
            {
                bool changed = !hasPeerLook || look.LookKey != peerLook.LookKey;
                peerLook = look;
                hasPeerLook = true;
                if (changed && ghost != null)
                {
                    MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Peer look changed - rebuilding ghost.");
                    DespawnGhost(keepPeer: true); // respawns next frame with the new look
                }
            }
            else if (Protocol.TryDecodeAction(data, out Protocol.ActionId action)
                     && ghostReady && ghostAnim != null && action == Protocol.ActionId.Harvest)
            {
                ghostAnim.SetTrigger(AddressableLibrary<AnimatorParameterLibrary>.Instance.Harvest);
            }
        }

        private Protocol.Presence MyRoomPresence()
        {
            RoomAsset room = GamePersistence.CurrentRoomAsset;
            return new Protocol.Presence(default, 0f, 0f, Protocol.StateFlags.None,
                room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid);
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

            // Room gate: the ghost only exists while both players are in the same room+instance.
            if (WorldReady() && !target.SameRoomAs(MyRoomPresence()))
            {
                if (ghost != null)
                {
                    MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Peer left this room - ghost hidden.");
                    DespawnGhost(keepPeer: true);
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
                // Do NOT use the puppet's look/turn machinery for network ghosts: MinigameCharacter's
                // smoothing desyncs the head and can spin the rig; MinigameCharacterAnimator's own
                // Update/LateUpdate head-look math causes a brief head bob during turns. Disable
                // both, keep the inner Unity Animator, and drive everything directly
                // (docs/GOTCHAS.md). The peer's true turn speed is already in the yaw stream.
                // A/B experiment: wrappers left ENABLED (the known-good offline puppet runs with
                // them); we still write rotation directly and never call LookAtDirection.
                ghost.Character.ClearLookAt();
                var animField = typeof(MinigameCharacterAnimator).GetField("animator",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                ghostAnim = animField?.GetValue(ghost.Animator) as Animator;
                spawnCount++;

                MinigameCharacterView spawned = ghost; // callback guard: ghost may be replaced
                void OnReady()
                {
                    if (ghost != spawned) return;
                    ghostReady = true;
                    // The ghost spawns idle — remember that state as the deadlock-rescue target.
                    if (ghostAnim != null) idleStateHash = ghostAnim.GetCurrentAnimatorStateInfo(0).shortNameHash;
                    GhostNameplate.Attach(ghost.Character.transform,
                        hasPeerLook && !string.IsNullOrEmpty(peerLook.Name) ? peerLook.Name : "Friend");
                }

                if (hasPeerLook && peerLook.Items.Length > 0)
                {
                    appliedLookKey = peerLook.LookKey;
                    ghost.SetupWithCustomizations(null, AppearanceSync.Resolve(peerLook.Items), OnReady,
                        setupEntityComponents: false);
                }
                else
                {
                    appliedLookKey = null; // local-look fallback until an Appearance packet lands
                    ghost.Setup(null, OnReady, setupEntityComponents: false);
                }
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"[LanGhost] Peer detected - ghost spawned at {target.Pos} ({(hasPeerLook ? "peer look" : "local-look fallback")}).");
                return;
            }
            if (!ghostReady) return;

            // A late-arriving or changed Appearance packet upgrades the ghost.
            if (hasPeerLook && appliedLookKey != peerLook.LookKey)
            {
                MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Applying peer look - rebuilding ghost.");
                DespawnGhost(keepPeer: true);
                return;
            }

            // Interpolated playback: find the two snapshots straddling (now - InterpDelay) and
            // glide between them — exact positions, continuous yaw, no chasing. Snap on teleports.
            float renderAt = Time.time - InterpDelay;
            Snap older = snaps[0], newer = snaps[snaps.Count - 1];
            for (int i = snaps.Count - 1; i >= 0; i--)
            {
                if (snaps[i].At <= renderAt) { older = snaps[i]; newer = snaps[Mathf.Min(i + 1, snaps.Count - 1)]; break; }
            }
            float span = newer.At - older.At;
            float k = span > 0.0001f ? Mathf.Clamp01((renderAt - older.At) / span) : 1f;

            if (Vector3.Distance(older.P.Pos, newer.P.Pos) > 8f) k = 1f; // teleport: no tweening across it
            Vector3 pos = Vector3.LerpUnclamped(older.P.Pos, newer.P.Pos, k);
            float yaw = Mathf.LerpAngle(older.P.Yaw, newer.P.Yaw, k);
            ghost.Character.transform.position = pos;
            ghost.Character.transform.rotation = Quaternion.Euler(0f, yaw, 0f);

            if (ghostAnim == null) return;
            var lib = AddressableLibrary<AnimatorParameterLibrary>.Instance;
            // Damped ASYMMETRICALLY. The locomotion state scales its clip speed by the Speed
            // param and exits on stride progress — slam Speed to 0 and the walk clip freezes
            // mid-stride with the exit transition deadlocked (the frozen "spazzing" ghost;
            // convicted via stateTime 0.34->0.35 over 6s in telemetry). Fast attack keeps the
            // gait responsive; slow release mimics CharacterMover's decay so the stride keeps
            // playing through the exit back to idle.
            float currentSpeed = ghostAnim.GetFloat(lib.Speed.AssetName);
            ghostAnim.SetFloat(lib.Speed.AssetName, target.Speed,
                target.Speed >= currentSpeed ? 0.08f : 0.3f, Time.deltaTime);

            // Deadlock rescue: the locomotion state's clip speed is multiplied by Speed, and the
            // controller has no self-exit at Speed 0 — a stopped ghost freezes mid-stride (proven:
            // stateTime pinned at 0.34 while anim.speed=1). When the peer has clearly stopped and
            // the ghost is stuck outside idle, command the transition ourselves.
            if (target.Speed < 0.1f)
            {
                if (stoppedSince < 0f) stoppedSince = Time.time;
                if (Time.time - stoppedSince > 0.45f && idleStateHash != 0
                    && ghostAnim.GetCurrentAnimatorStateInfo(0).shortNameHash != idleStateHash)
                {
                    ghostAnim.CrossFade(idleStateHash, 0.25f);
                    MoonlightTogetherPlugin.Log.LogInfo("[LanGhost] Rescue CrossFade to idle (stopped but stuck in a scaled state).");
                }
            }
            else
            {
                stoppedSince = -1f;
            }
            ghostAnim.SetBool(lib.IsSitting, (target.Flags & Protocol.StateFlags.Sitting) != 0);
            ghostAnim.SetBool(lib.IsFishing, (target.Flags & Protocol.StateFlags.Fishing) != 0);
            ghostAnim.SetBool(lib.IsBroomRiding, (target.Flags & Protocol.StateFlags.BroomRiding) != 0);
            ghostAnim.SetBool(lib.IsEating, (target.Flags & Protocol.StateFlags.Eating) != 0);

            if (Time.time >= nextStatusLog)
            {
                nextStatusLog = Time.time + 2f;
                AnimatorStateInfo st = ghostAnim.GetCurrentAnimatorStateInfo(0);
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"[LanGhost] target speed {target.Speed:F2}, param Speed {ghostAnim.GetFloat(lib.Speed.AssetName):F2}, " +
                    $"anim.speed {ghostAnim.speed:F2}, stateTime {st.normalizedTime:F2}, stateHash {st.shortNameHash}, " +
                    $"spawns {spawnCount}, flags {target.Flags}.");
            }
        }

        private void DespawnGhost(bool keepPeer = false)
        {
            if (ghost != null) Object.Destroy(ghost.gameObject);
            ghost = null;
            ghostAnim = null;
            idleStateHash = 0;
            stoppedSince = -1f;
            ghostReady = false;
            appliedLookKey = null;
            if (!keepPeer)
            {
                hasTarget = false;
                hasPeerLook = false;
                snaps.Clear();
            }
        }

        private static bool WorldReady()
            => AssetLibrary.Exists
               && MonoBehaviourSingleton<PlayerView>.Exists
               && MonoBehaviourSingleton<RoomContainers>.Exists;

        private void OnDestroy() => transport?.Dispose();
    }
}
