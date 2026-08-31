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

        // Version handshake: no ghost until a COMPATIBLE Hello arrives; a mismatch (or a peer
        // that sends presence but never a Hello — an older mod build) refuses once, clearly.
        private bool helloOk;
        private bool helloRefused;
        private float nextHelloSend;
        private float firstPresenceAt = -1f;
        private const float HelloGraceSeconds = 6f;

        private SerializedGuid peerHeldGuid;
        private SerializedGuid appliedHeldGuid;
        private float nextHeldRetry;
        private AddressableHandle heldHandle;
        private ItemAsset appliedHeldItem;

        /// <summary>The one live session, if any — how WorldVisit reaches the wire.</summary>
        internal static GhostSession Active { get; private set; }

        /// <summary>Human-readable session state for the on-screen HUD — the missing feedback
        /// that made testers kill working sessions by retrying.</summary>
        internal string StatusLine()
        {
            if (helloRefused) return "session refused: version mismatch";
            if (!helloOk) return "connecting... (handshake pending)";
            string peer = hasPeerLook && !string.IsNullOrEmpty(peerLook.Name) ? peerLook.Name : "friend";
            if (!WorldReady()) return $"connected to {peer} - load a save to appear to them";
            if (!hasTarget || Time.time - lastPacketAt >= PeerTimeout)
                return $"connected to {peer} - waiting for them to load a save";
            if (!target.SameRoomAs(MyRoomPresence())) return $"{peer} is in another area - meet up to see each other";
            return $"{peer} is here";
        }

        // World-snapshot transfer (visiting): request/response events + chunk reassembly.
        public event Action OnWorldRequested;
        public event Action<byte[]> OnWorldBlobReceived;
        private byte[][] incomingChunks;
        private int incomingTotalBytes;
        private int incomingReceived;

        public GhostSession(ITransport transport, string tag)
        {
            this.transport = transport;
            this.tag = tag;
            transport.OnMessage += HandleMessage;
            Active = this;
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} Session started ({transport.Describe()}).");
        }

        public void RequestWorld() => transport.Send(Protocol.EncodeWorldRequest(), reliable: true);

        private readonly Queue<byte[]> outgoingChunks = new Queue<byte[]>();

        public void SendWorldBlob(byte[] blob)
        {
            // Paced: blasting the whole burst in one frame overflows socket buffers and drops
            // chunks mid-transfer (convicted: 30 chunks sent, reception stalled). Queued here,
            // drained a few per frame from Update.
            ushort totalChunks = (ushort)((blob.Length + Protocol.WorldChunkSize - 1) / Protocol.WorldChunkSize);
            for (ushort i = 0; i < totalChunks; i++)
            {
                int offset = i * Protocol.WorldChunkSize;
                int length = Math.Min(Protocol.WorldChunkSize, blob.Length - offset);
                outgoingChunks.Enqueue(Protocol.EncodeWorldChunk(blob.Length, totalChunks, i, blob, offset, length));
            }
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} World snapshot queued: {blob.Length} bytes in {totalChunks} chunks.");
        }

        private void DrainOutgoingChunks()
        {
            // Real backpressure: only advance the queue when the transport ACCEPTED the chunk —
            // Steam's send buffer rejects bursts, and dropping rejected reliable chunks stalls
            // the whole transfer on the receiving side.
            for (int i = 0; i < 2 && outgoingChunks.Count > 0; i++)
            {
                if (!transport.Send(outgoingChunks.Peek(), reliable: true)) return; // retry next frame
                outgoingChunks.Dequeue();
                if (outgoingChunks.Count == 0)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} World snapshot fully sent.");
                }
            }
        }

        /// <summary>Mod version for the handshake; the Debug cfg override lets one local
        /// instance fake a mismatch so the refusal path is testable solo.</summary>
        private static string MyModVersion
            => string.IsNullOrEmpty(MoonlightTogetherPlugin.FakeVersion.Value)
                ? MoonlightTogetherPlugin.PluginVersion
                : MoonlightTogetherPlugin.FakeVersion.Value;

        public void Update()
        {
            transport.Poll();

            if (helloRefused) return; // incompatible peer: session is inert

            DrainOutgoingChunks();

            // Broadcast for the session's whole life — receiving the peer's Hello says nothing
            // about whether they ever received OURS (sessions started seconds apart lose the
            // early Hellos to the unbound port; going quiet after our own helloOk left the late
            // side refusing on the no-handshake grace: the one-ghost-only bug).
            if (Time.time >= nextHelloSend)
            {
                nextHelloSend = Time.time + 2f;
                transport.Send(Protocol.EncodeHello(MyModVersion, Application.version), reliable: true);
            }

            // Presence flowing but no Hello for a while = a mod build that predates the handshake.
            if (!helloOk && hasTarget && firstPresenceAt > 0f && Time.time - firstPresenceAt > HelloGraceSeconds)
            {
                Refuse($"peer sent no version handshake (mod older than {MoonlightTogetherPlugin.PluginVersion}?)");
                return;
            }

            SendPresence();
            DriveGhost();

            // While not yet connected, surface the transport's counters so "no ghost" is
            // diagnosable from the log (packets flowing or not).
            if (incomingChunks != null && Time.time >= nextChunkLog)
            {
                nextChunkLog = Time.time + 2f;
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"{tag} World transfer: {incomingReceived}/{incomingChunks.Length} chunks...");
            }

            if ((!hasTarget || !helloOk) && Time.time >= nextDiagLog)
            {
                nextDiagLog = Time.time + 5f;
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"{tag} Waiting for peer... handshake {(helloOk ? "OK" : "pending")}, {transport.Describe()}");
            }
        }

        private void Refuse(string reason)
        {
            helloRefused = true;
            DespawnGhost();
            MoonlightTogetherPlugin.Log.LogWarning(
                $"{tag} VERSION MISMATCH - session refused: {reason}. Both players need the same mod and game version.");
        }

        private float nextDiagLog;
        private float nextChunkLog;

        public void Dispose()
        {
            transport.Dispose();
            DespawnGhost();
            if (Active == this) Active = null;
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
                if (firstPresenceAt < 0f) firstPresenceAt = Time.time;
                snaps.Add(new Snap(Time.time, p));
                if (snaps.Count > 64) snaps.RemoveAt(0);
            }
            else if (Protocol.TryDecodeHello(data, out string peerMod, out string peerGame))
            {
                if (helloOk || helloRefused) return;
                if (peerMod != MyModVersion)
                {
                    Refuse($"their mod {peerMod} vs ours {MyModVersion}");
                }
                else if (peerGame != Application.version)
                {
                    Refuse($"their game {peerGame} vs ours {Application.version}");
                }
                else
                {
                    helloOk = true;
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Handshake OK (mod {peerMod}, game {peerGame}).");
                }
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
            else if (Protocol.Classify(data) == Protocol.MsgType.WorldRequest)
            {
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"{tag} Peer requests our world (handshake OK: {helloOk}, handler attached: {OnWorldRequested != null}).");
                if (helloOk) OnWorldRequested?.Invoke(); // never ship a world to an unverified peer
            }
            else if (Protocol.TryDecodeWorldChunk(data, out int totalBytes, out ushort totalChunks, out ushort index, out byte[] chunk))
            {
                if (!helloOk) return;
                if (incomingChunks == null || incomingChunks.Length != totalChunks || incomingTotalBytes != totalBytes)
                {
                    incomingChunks = new byte[totalChunks][];
                    incomingTotalBytes = totalBytes;
                    incomingReceived = 0;
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Receiving world snapshot: {totalBytes} bytes in {totalChunks} chunks...");
                }
                if (incomingChunks[index] == null)
                {
                    incomingChunks[index] = chunk;
                    incomingReceived++;
                }
                if (incomingReceived == totalChunks)
                {
                    var blob = new byte[totalBytes];
                    int at = 0;
                    foreach (byte[] part in incomingChunks)
                    {
                        if (at + part.Length > totalBytes)
                        {
                            MoonlightTogetherPlugin.Log.LogWarning($"{tag} World snapshot chunks exceed declared size - discarded.");
                            incomingChunks = null;
                            return;
                        }
                        Array.Copy(part, 0, blob, at, part.Length);
                        at += part.Length;
                    }
                    incomingChunks = null;
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} World snapshot complete ({blob.Length} bytes).");
                    OnWorldBlobReceived?.Invoke(blob);
                }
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

            if (!helloOk) return; // no ghost until versions are confirmed compatible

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
            if (peerHeldGuid == appliedHeldGuid || Time.time < nextHeldRetry) return;
            ClearHeldItem();
            if (peerHeldGuid.IsEmpty)
            {
                appliedHeldGuid = peerHeldGuid;
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer emptied their hands.");
                return;
            }

            ItemAsset item = Asset.Load<ItemAsset>(peerHeldGuid);
            if (item == null)
            {
                appliedHeldGuid = peerHeldGuid; // permanent for this guid — version drift won't heal
                MoonlightTogetherPlugin.Log.LogWarning($"{tag} Held item guid {peerHeldGuid} did not resolve (version drift?).");
                return;
            }

            Transform locator = FindGrabLocator();
            if (locator == null)
            {
                nextHeldRetry = Time.time + 1f; // rig may still be loading async — retry
                return;
            }
            appliedHeldGuid = peerHeldGuid;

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

        /// <summary>
        /// The minigame puppet rig ships with its BodyViewAsset.Locators UNWIRED (puppets never
        /// hold items in the minigames), so cascade: any wired locator component → a transform
        /// named like the grab locator → the right-hand bone. The skeleton is shared with the
        /// player rig, so the named node usually exists even where the wiring doesn't.
        /// </summary>
        private Transform FindGrabLocator()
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
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Grab locator by name: '{t.name}'.");
                    return t;
                }
            }
            foreach (Transform t in all)
            {
                string n = t.name.ToLowerInvariant();
                if ((n.Contains("hand") && (n.Contains("_r") || n.Contains("right") || n.EndsWith(".r"))))
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Grab locator fallback: right-hand bone '{t.name}'.");
                    return t;
                }
            }

            var candidates = new System.Text.StringBuilder();
            foreach (Transform t in all)
            {
                string n = t.name.ToLowerInvariant();
                if (n.Contains("hand") || n.Contains("grab") || n.Contains("hold") || n.Contains("locator"))
                {
                    candidates.Append(t.name).Append(", ");
                }
            }
            MoonlightTogetherPlugin.Log.LogWarning(
                $"{tag} No grab locator anywhere on the ghost rig. Hand/locator-ish nodes: [{candidates}]");
            return null;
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
