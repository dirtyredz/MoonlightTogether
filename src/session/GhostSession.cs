using System;
using Chicken.Utilities;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// One session with one peer over any ITransport: the version handshake, the presence
    /// stream (sampling the local player), message routing, and the ghost lifecycle decisions
    /// (peer-alive, room gate, spawn/rebuild). Rendering lives in GhostPuppet; the world
    /// snapshot channel lives in WorldTransfer. Transport-agnostic: LanTransport for solo dev,
    /// SteamTransport for real sessions.
    /// </summary>
    internal sealed class GhostSession : IDisposable
    {
        private const float SendInterval = 0.05f;      // presence, 20Hz
        private const float AppearanceInterval = 5f;   // periodic resend covers loss + late join
        private const float PeerTimeout = 3f;
        private const float HelloGraceSeconds = 6f;

        private readonly ITransport transport;
        private readonly string tag;
        private readonly GhostPuppet puppet;
        private readonly WorldTransfer worldTransfer;

        private float nextSend;
        private float nextAppearanceSend;
        private string lastSentState = "";
        private SerializedGuid lastSentHeld;
        private float nextHeldResend;

        private Protocol.Presence target;
        private Protocol.Appearance peerLook;
        private SerializedGuid peerHeldGuid;
        private bool hasTarget;
        private bool hasPeerLook;
        private float lastPacketAt = -999f;

        // Version handshake: no ghost until a COMPATIBLE Hello arrives; a mismatch (or a peer
        // that sends presence but never a Hello — an older mod build) refuses once, clearly.
        private bool helloOk;
        private bool helloRefused;
        private float nextHelloSend;
        private float firstPresenceAt = -1f;

        private float nextDiagLog;

        /// <summary>The one live session, if any — how WorldVisit reaches the wire.</summary>
        internal static GhostSession Active { get; private set; }

        /// <summary>World requests must wait for this — the host drops pre-handshake requests.</summary>
        internal bool HandshakeOk => helloOk;

        /// <summary>A live peer is never silent: Hellos flow every 2s even at menus. 8s of
        /// nothing means they quit/crashed — the visit kick keys off this (LAN has no lobby
        /// callback to announce a departure).</summary>
        internal bool PeerAlive => Time.time - lastAnyMessageAt < 8f;
        private float lastAnyMessageAt;

        // World-snapshot channel, surfaced for WorldVisit.
        public event Action OnWorldRequested
        {
            add => worldTransfer.OnRequested += value;
            remove => worldTransfer.OnRequested -= value;
        }
        public event Action<byte[]> OnWorldBlobReceived
        {
            add => worldTransfer.OnBlobReceived += value;
            remove => worldTransfer.OnBlobReceived -= value;
        }

        public GhostSession(ITransport transport, string tag)
        {
            this.transport = transport;
            this.tag = tag;
            puppet = new GhostPuppet(tag);
            worldTransfer = new WorldTransfer(transport.Send, tag);
            transport.OnMessage += HandleMessage;
            lastAnyMessageAt = Time.time; // grace until the first packet
            Active = this;
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} Session started ({transport.Describe()}).");
        }

        public void RequestWorld() => transport.Send(Protocol.EncodeWorldRequest(), reliable: true);

        public void SendWorldBlob(byte[] blob)
        {
            ServedWorld = true;
            worldTransfer.SendBlob(blob);
        }

        /// <summary>The peer's world-heartbeat arrived (dayProgression, totalDay, weather guid).</summary>
        public event Action<float, int, SerializedGuid> OnHeartbeat;

        public void SendHeartbeat(float dayProgression, int totalDay, SerializedGuid weather)
            => transport.Send(Protocol.EncodeHeartbeat(dayProgression, totalDay, weather), reliable: false);

        /// <summary>The peer performed a world-changing action (verb, room, roomInstance, object, extra, amount, aux, aux2).</summary>
        public event Action<Protocol.WorldVerb, SerializedGuid, SerializedGuid, SerializedGuid, SerializedGuid, int, int, int> OnWorldAction;

        public void SendWorldAction(Protocol.WorldVerb verb, SerializedGuid room, SerializedGuid roomInstance,
                                    SerializedGuid obj, SerializedGuid extra, int amount = 0, int aux = 0, int aux2 = 0)
            => transport.Send(Protocol.EncodeWorldAction(verb, room, roomInstance, obj, extra, amount, aux, aux2), reliable: true);

        /// <summary>Fire an animator trigger on the peer's ghost (e.g. the tree-shake grab).</summary>
        public void FireGhostTrigger(AnimatorParameterAsset trigger) => puppet.FireTrigger(trigger);

        /// <summary>One real tool swing happened locally (per-swing, ToolSwingCapture).</summary>
        public void SendToolUse() => transport.Send(Protocol.EncodeAction(Protocol.ActionId.ToolUse), reliable: true);

        /// <summary>The world owner's creature positions arrived (room, roomInstance, snaps).</summary>
        public event Action<SerializedGuid, SerializedGuid, Protocol.CreatureSnap[]> OnCreatureState;

        /// <summary>The visiting guest's inventory snapshot arrived (name, entries) — satchel feed.</summary>
        public event Action<string, Protocol.InvEntry[]> OnGuestInventory;

        public void SendGuestInventory(string guestName, System.Collections.Generic.List<Protocol.InvEntry> entries)
            => transport.Send(Protocol.EncodeGuestInventory(guestName, entries), reliable: true);

        /// <summary>A ground item appeared on the peer's side (room, roomInst, pickupGuid, itemGuid, amount, quality, pos).</summary>
        public event Action<SerializedGuid, SerializedGuid, SerializedGuid, SerializedGuid, int, byte, Vector3> OnPickupSpawn;

        public void SendPickupSpawn(SerializedGuid room, SerializedGuid roomInstance, SerializedGuid pickupGuid,
                                    SerializedGuid itemGuid, int amount, byte quality, Vector3 pos)
            => transport.Send(Protocol.EncodePickupSpawn(room, roomInstance, pickupGuid, itemGuid, amount, quality, pos), reliable: true);

        public void SendCreatureStates(SerializedGuid room, SerializedGuid roomInstance, System.Collections.Generic.List<Protocol.CreatureSnap> snaps)
            => transport.Send(Protocol.EncodeCreatureState(room, roomInstance, snaps), reliable: false);

        /// <summary>True once we've streamed our world to the peer — i.e. they are (or are
        /// becoming) a guest in OUR world, so world-action mirroring applies.</summary>
        internal bool ServedWorld { get; private set; }

        /// <summary>The host's end-of-day sequence just started (guest fades out with them).</summary>
        public event Action OnHostSleep;

        public void SendHostSleep() => transport.Send(Protocol.EncodeHostSleep(), reliable: true);

        /// <summary>Mod version for the handshake; the Debug cfg override lets one local
        /// instance fake a mismatch so the refusal path is testable solo.</summary>
        private static string MyModVersion
            => string.IsNullOrEmpty(MoonlightTogetherPlugin.FakeVersion.Value)
                ? MoonlightTogetherPlugin.PluginVersion
                : MoonlightTogetherPlugin.FakeVersion.Value;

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

        public void Update()
        {
            transport.Poll();

            if (helloRefused) return; // incompatible peer: session is inert

            worldTransfer.Update();

            // Broadcast for the session's whole life — receiving the peer's Hello says nothing
            // about whether they ever received OURS (early Hellos are lost to unbound ports;
            // going quiet after our own helloOk caused the one-ghost-only bug).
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

            if ((!hasTarget || !helloOk) && Time.time >= nextDiagLog)
            {
                nextDiagLog = Time.time + 5f;
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"{tag} Waiting for peer... handshake {(helloOk ? "OK" : "pending")}, {transport.Describe()}");
            }
        }

        public void Dispose()
        {
            transport.Dispose();
            puppet.Despawn();
            if (Active == this) Active = null;
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} Session stopped.");
        }

        private void Refuse(string reason)
        {
            helloRefused = true;
            puppet.Despawn();
            MoonlightTogetherPlugin.Log.LogWarning(
                $"{tag} VERSION MISMATCH - session refused: {reason}. Both players need the same mod and game version.");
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
                lastSentHeld = held;
                nextHeldResend = Time.time + AppearanceInterval;
                transport.Send(Protocol.EncodeHeldItem(held), reliable: true);
            }
        }

        private void HandleMessage(byte[] data)
        {
            if (Protocol.Classify(data) != null) lastAnyMessageAt = Time.time;

            if (Protocol.TryDecodePresence(data, out Protocol.Presence p))
            {
                target = p;
                hasTarget = true;
                lastPacketAt = Time.time;
                if (firstPresenceAt < 0f) firstPresenceAt = Time.time;
                puppet.PushSnapshot(p);
            }
            else if (Protocol.TryDecodeHello(data, out string peerMod, out string peerGame))
            {
                if (helloOk || helloRefused) return;
                if (peerMod != MyModVersion) Refuse($"their mod {peerMod} vs ours {MyModVersion}");
                else if (peerGame != Application.version) Refuse($"their game {peerGame} vs ours {Application.version}");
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
                if (changed && puppet.Exists)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer look changed - rebuilding ghost.");
                    puppet.Despawn(keepSnapshots: true); // respawns next frame with the new look
                }
            }
            else if (Protocol.TryDecodeHeldItem(data, out SerializedGuid heldGuid))
            {
                peerHeldGuid = heldGuid;
            }
            else if (worldTransfer.TryHandle(data, helloOk))
            {
                // handled by the transfer channel
            }
            else if (Protocol.TryDecodeAction(data, out Protocol.ActionId action))
            {
                if (action == Protocol.ActionId.Harvest) puppet.FireHarvest();
                else if (action == Protocol.ActionId.ToolUse) puppet.FireToolUse(peerHeldGuid);
            }
            else if (Protocol.TryDecodeHeartbeat(data, out float prog, out int day, out SerializedGuid weather))
            {
                if (helloOk) OnHeartbeat?.Invoke(prog, day, weather);
            }
            else if (Protocol.TryDecodeWorldAction(data, out Protocol.WorldVerb verb, out SerializedGuid room,
                         out SerializedGuid roomInstance, out SerializedGuid obj, out SerializedGuid extra,
                         out int amount, out int aux, out int aux2))
            {
                if (helloOk) OnWorldAction?.Invoke(verb, room, roomInstance, obj, extra, amount, aux, aux2);
            }
            else if (Protocol.Classify(data) == Protocol.MsgType.HostSleep)
            {
                if (helloOk) OnHostSleep?.Invoke();
            }
            else if (Protocol.TryDecodeCreatureState(data, out SerializedGuid creatureRoom,
                         out SerializedGuid creatureRoomInstance, out Protocol.CreatureSnap[] snaps))
            {
                if (helloOk) OnCreatureState?.Invoke(creatureRoom, creatureRoomInstance, snaps);
            }
            else if (Protocol.TryDecodeGuestInventory(data, out string guestName, out Protocol.InvEntry[] guestEntries))
            {
                if (helloOk) OnGuestInventory?.Invoke(guestName, guestEntries);
            }
            else if (Protocol.TryDecodePickupSpawn(data, out SerializedGuid pickupRoom, out SerializedGuid pickupRoomInstance,
                         out SerializedGuid pickupGuid, out SerializedGuid pickupItem, out int pickupAmount,
                         out byte pickupQuality, out Vector3 pickupPos))
            {
                if (helloOk) OnPickupSpawn?.Invoke(pickupRoom, pickupRoomInstance, pickupGuid, pickupItem,
                    pickupAmount, pickupQuality, pickupPos);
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
            bool peerAlive = hasTarget && Time.time - lastPacketAt < PeerTimeout;
            if (!peerAlive)
            {
                if (puppet.Exists)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer timed out - ghost despawned.");
                    puppet.Despawn();
                    hasTarget = false;
                    hasPeerLook = false;
                }
                return;
            }

            // Room gate: the ghost only exists while both players are in the same room+instance.
            if (WorldReady() && !target.SameRoomAs(MyRoomPresence()))
            {
                if (puppet.Exists)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer left this room - ghost hidden.");
                    puppet.Despawn(keepSnapshots: true);
                }
                return;
            }

            if (!helloOk) return; // no ghost until versions are confirmed compatible

            if (!puppet.Exists)
            {
                if (WorldReady()) puppet.Spawn(target, hasPeerLook, peerLook);
                return;
            }

            // A late-arriving or changed Appearance packet upgrades the ghost.
            if (puppet.Ready && hasPeerLook && puppet.AppliedLookKey != peerLook.LookKey)
            {
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Applying peer look - rebuilding ghost.");
                puppet.Despawn(keepSnapshots: true);
                return;
            }

            puppet.Render(target, peerHeldGuid);
        }

        private static bool WorldReady()
            => AssetLibrary.Exists
               && MonoBehaviourSingleton<PlayerView>.Exists
               && MonoBehaviourSingleton<RoomContainers>.Exists;
    }
}
