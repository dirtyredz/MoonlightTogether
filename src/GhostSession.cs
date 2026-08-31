using System;
using System.Collections.Generic;
using Chicken.Utilities;
using Minigames.Core;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// One ghost session with one peer over any ITransport: samples the local player into the
    /// presence stream, and renders the peer as a ghost puppet — snapshot-interpolated movement,
    /// peer appearance, nameplate, room gating, action replay, timeout. Transport-agnostic:
    /// LanTransport for solo dev, SteamTransport for real sessions. All the rig-handling rules
    /// in here were earned the hard way — see docs/GOTCHAS.md before changing them.
    /// </summary>
    internal sealed class GhostSession : IDisposable
    {
        private const float SendInterval = 0.05f;      // presence, 20Hz
        private const float AppearanceInterval = 5f;   // periodic resend covers loss + late join
        private const float PeerTimeout = 3f;
        private const float InterpDelay = 0.15f;

        private readonly ITransport transport;
        private readonly string tag;

        private MinigameCharacterView ghost;
        private Animator ghostAnim; // the inner Unity Animator, driven directly
        private int idleStateHash;  // captured at spawn; the deadlock-rescue target
        private float stoppedSince = -1f;
        private bool ghostReady;
        private string appliedLookKey;

        // Snapshot interpolation: render the ghost InterpDelay in the past, gliding between two
        // buffered samples — never chase the newest packet (lerp-chasing a 20Hz staircase makes
        // sawtooth motion).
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
        private SerializedGuid lastSentHeld;
        private float nextHeldResend;

        private Protocol.Presence target;
        private Protocol.Appearance peerLook;
        private bool hasTarget;
        private bool hasPeerLook;
        private float lastPacketAt = -999f;

        private SerializedGuid peerHeldGuid;
        private SerializedGuid appliedHeldGuid;
        private AddressableHandle heldHandle;
        private ItemAsset appliedHeldItem;

        public GhostSession(ITransport transport, string tag)
        {
            this.transport = transport;
            this.tag = tag;
            transport.OnMessage += HandleMessage;
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} Session started ({transport.Describe()}).");
        }

        public void Update()
        {
            transport.Poll();
            SendPresence();
            DriveGhost();

            // While not yet connected, surface the transport's counters so "no ghost" is
            // diagnosable from the log (packets flowing or not).
            if (!hasTarget && Time.time >= nextDiagLog)
            {
                nextDiagLog = Time.time + 5f;
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Waiting for peer... {transport.Describe()}");
            }
        }

        private float nextDiagLog;

        public void Dispose()
        {
            transport.Dispose();
            DespawnGhost();
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} Session stopped.");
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
                GamePersistence.Instance.CurrentRoomInstanceGuid)), reliable: false);

            if (Time.time >= nextAppearanceSend
                && AppearanceSync.TryCaptureLook(out Protocol.Appearance myLook, MoonlightTogetherPlugin.DisplayName.Value))
            {
                nextAppearanceSend = Time.time + AppearanceInterval;
                transport.Send(Protocol.EncodeAppearance(myLook), reliable: true);
            }

            if (statePath != lastSentState)
            {
                if (statePath.Contains("Harvest") && !lastSentState.Contains("Harvest"))
                {
                    transport.Send(Protocol.EncodeAction(Protocol.ActionId.Harvest), reliable: true);
                }
                lastSentState = statePath;
            }

            ItemAsset grabbed = GamePersistence.Instance.Player.GrabbedItemEntry.ItemAsset;
            SerializedGuid held = grabbed != null ? grabbed.SerializedGuid : default;
            if (held != lastSentHeld || Time.time >= nextHeldResend)
            {
                if (held != lastSentHeld)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Sending held item: {(grabbed != null ? grabbed.name : "(empty)")}.");
                }
                lastSentHeld = held;
                nextHeldResend = Time.time + AppearanceInterval;
                transport.Send(Protocol.EncodeHeldItem(held), reliable: true);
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
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer look changed - rebuilding ghost.");
                    DespawnGhost(keepPeer: true); // respawns next frame with the new look
                }
            }
            else if (Protocol.TryDecodeHeldItem(data, out SerializedGuid heldGuid))
            {
                peerHeldGuid = heldGuid;
            }
            else if (Protocol.TryDecodeAction(data, out Protocol.ActionId action)
                     && ghostReady && ghostAnim != null && action == Protocol.ActionId.Harvest)
            {
                ghostAnim.SetTrigger(AddressableLibrary<AnimatorParameterLibrary>.Instance.Harvest);
            }
        }

        private static Protocol.Presence MyRoomPresence()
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
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer timed out - ghost despawned.");
                    DespawnGhost();
                }
                return;
            }

            // Room gate: the ghost only exists while both players are in the same room+instance.
            if (WorldReady() && !target.SameRoomAs(MyRoomPresence()))
            {
                if (ghost != null)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer left this room - ghost hidden.");
                    DespawnGhost(keepPeer: true);
                }
                return;
            }

            if (ghost == null)
            {
                if (!WorldReady()) return;
                SpawnGhost();
                return;
            }
            if (!ghostReady) return;

            // A late-arriving or changed Appearance packet upgrades the ghost.
            if (hasPeerLook && appliedLookKey != peerLook.LookKey)
            {
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Applying peer look - rebuilding ghost.");
                DespawnGhost(keepPeer: true);
                return;
            }

            ApplyInterpolatedMotion();
            ApplyAnimation();
            ApplyHeldItem();
        }

        private void SpawnGhost()
        {
            ghost = UnityEngine.Object.Instantiate(
                AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
            ghost.transform.position = target.Pos;
            ghost.Character.transform.position = target.Pos;
            // Wrapper components stay enabled (matching the known-good offline puppet), but we
            // never call LookAtDirection and write rotation directly — see GOTCHAS for the
            // head-desync/spin/freeze findings behind this recipe.
            ghost.Character.ClearLookAt();
            var animField = typeof(MinigameCharacterAnimator).GetField("animator",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            ghostAnim = animField?.GetValue(ghost.Animator) as Animator;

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
                $"{tag} Peer detected - ghost spawned at {target.Pos} ({(hasPeerLook ? "peer look" : "local-look fallback")}).");
        }

        private void ApplyInterpolatedMotion()
        {
            // Find the two snapshots straddling (now - InterpDelay) and glide between them —
            // exact positions, continuous yaw, no chasing. Snap across teleports.
            float renderAt = Time.time - InterpDelay;
            Snap older = snaps[0], newer = snaps[snaps.Count - 1];
            for (int i = snaps.Count - 1; i >= 0; i--)
            {
                if (snaps[i].At <= renderAt) { older = snaps[i]; newer = snaps[Mathf.Min(i + 1, snaps.Count - 1)]; break; }
            }
            float span = newer.At - older.At;
            float k = span > 0.0001f ? Mathf.Clamp01((renderAt - older.At) / span) : 1f;
            if (Vector3.Distance(older.P.Pos, newer.P.Pos) > 8f) k = 1f;

            ghost.Character.transform.position = Vector3.LerpUnclamped(older.P.Pos, newer.P.Pos, k);
            ghost.Character.transform.rotation = Quaternion.Euler(0f, Mathf.LerpAngle(older.P.Yaw, newer.P.Yaw, k), 0f);
        }

        private void ApplyAnimation()
        {
            if (ghostAnim == null) return;
            var lib = AddressableLibrary<AnimatorParameterLibrary>.Instance;

            // Asymmetric damping: fast attack keeps the gait responsive; slow release keeps the
            // stride playing through the walk state's exit (its clip speed scales with Speed).
            float currentSpeed = ghostAnim.GetFloat(lib.Speed.AssetName);
            ghostAnim.SetFloat(lib.Speed.AssetName, target.Speed,
                target.Speed >= currentSpeed ? 0.08f : 0.3f, Time.deltaTime);

            // Deadlock rescue: the locomotion state cannot leave itself at Speed 0 (its clock is
            // Speed-scaled, so it freezes mid-stride). Command the transition back to idle.
            if (target.Speed < 0.1f)
            {
                if (stoppedSince < 0f) stoppedSince = Time.time;
                if (Time.time - stoppedSince > 0.45f && idleStateHash != 0
                    && ghostAnim.GetCurrentAnimatorStateInfo(0).shortNameHash != idleStateHash)
                {
                    ghostAnim.CrossFade(idleStateHash, 0.25f);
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
        }

        private void ApplyHeldItem()
        {
            if (peerHeldGuid == appliedHeldGuid) return;
            ClearHeldItem();
            appliedHeldGuid = peerHeldGuid;
            if (peerHeldGuid.IsEmpty)
            {
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer emptied their hands.");
                return;
            }

            ItemAsset item = Asset.Load<ItemAsset>(peerHeldGuid);
            if (item == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"{tag} Held item guid {peerHeldGuid} did not resolve (version drift?).");
                return;
            }

            // The rig INSTANCE under the ghost — never the animator wrapper's serialized
            // reference, which can point at the prefab asset (a tool parented to a prefab
            // transform renders nowhere).
            BodyViewAsset rig = ghost.GetComponentInChildren<BodyViewAsset>(true);
            Transform locator = rig != null && rig.Locators != null ? rig.Locators.ItemGrabLocator : null;
            if (locator == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"{tag} Ghost rig has no ItemGrabLocator (rig={(rig != null ? rig.name : "null")}).");
                return;
            }
            if (!locator.IsChildOf(ghost.transform))
            {
                MoonlightTogetherPlugin.Log.LogWarning($"{tag} ItemGrabLocator is NOT under the ghost instance - refusing to attach there.");
                return;
            }

            appliedHeldItem = item;
            MinigameCharacterView owner = ghost;
            heldHandle = AddressableFactory.InstantiateItemViewTracked(item, locator, ItemEntryType.Normal,
                useFallbackItemView: false, view =>
                {
                    if (ghost != owner || view == null)
                    {
                        MoonlightTogetherPlugin.Log.LogWarning($"{tag} Held-item visual loaded but the ghost was rebuilt - dropped.");
                        return;
                    }
                    GhostHeldItem.Attach(view, locator);
                    ghostAnim?.SetBool(item.HoldAnimationParameter, true);
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Ghost now holds '{item.name}' (locator {locator.name} at {locator.position}).");
                });
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} Held-item visual loading: '{item.name}'...");
        }

        private void ClearHeldItem()
        {
            if (heldHandle != null)
            {
                AddressableFactory.DestroyTracked(heldHandle);
                heldHandle = null;
            }
            if (appliedHeldItem != null && ghostAnim != null)
            {
                ghostAnim.SetBool(appliedHeldItem.HoldAnimationParameter, false);
            }
            appliedHeldItem = null;
        }

        private void DespawnGhost(bool keepPeer = false)
        {
            ClearHeldItem();
            appliedHeldGuid = default;
            if (ghost != null) UnityEngine.Object.Destroy(ghost.gameObject);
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
    }
}
