using System.Collections.Generic;
using UnityEngine;
using World.Creatures.States;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 4 — creature mirroring (farm animals + pets). The world OWNER streams the
    /// positions of the CreatureViews in its current room (~4Hz, unreliable); a VISITOR
    /// matches them by persistence guid (identical on the byte-copied world), parks each
    /// matched creature in the game's own CreatureDirectorState (the sanctioned "a director
    /// controls this creature" state — non-interruptible, wander cleared), and steers it by
    /// driving Mover.Move every frame toward the mirrored position, falling back to
    /// Mover.Teleport past TeleportDistance. NPCs are streamed too — IdentityOf covers every
    /// EntityCharacter, not just creatures. Ambient critters (butterflies) have no stable
    /// identity and stay local.
    /// KNOWN GAP: SendIfDue enumerates EntityCharacter.Instances from the start every tick and
    /// breaks at MaxPerPacket (24), so in a room with more than 24 entities the tail never
    /// syncs at all. Needs a rotating cursor or batching — see docs/BACKLOG.md.
    /// </summary>
    internal sealed class CreatureSync : MonoBehaviour
    {
        private const float SendInterval = 0.25f;
        private const float TeleportDistance = 8f;   // genuine correction only — small gaps are WALKED
        private const float SettleDistance = 0.15f;
        private const float SteerGain = 4f;          // per-second pull toward the target
        private const float MaxSpeed = 3.5f;
        private const int MaxPerPacket = 24;

        private SessionSubscription session;
        private float nextSend;
        private readonly List<Protocol.CreatureSnap> sendBuffer = new List<Protocol.CreatureSnap>(MaxPerPacket);
        private readonly HashSet<SerializedGuid> rvoBlocked = new HashSet<SerializedGuid>();
        private readonly Dictionary<SerializedGuid, Vector3> targets = new Dictionary<SerializedGuid, Vector3>();

        private void Awake()
        {
            session = new SessionSubscription(s => s.OnCreatureState += Apply, s => s.OnCreatureState -= Apply);
        }

        private void Update()
        {
            session.Update();
            SendIfDue();
            SteerPuppets();
        }

        /// <summary>Per-frame steering toward the latest reported positions (the ghost-puppet
        /// recipe: Mover.Move every frame walks the creature smoothly and drives its own
        /// animation — 4Hz pathfinding requests produced no movement at all, leaving the
        /// teleport correction as the only mover, i.e. "jumping across the screen").</summary>
        private void SteerPuppets()
        {
            if (targets.Count == 0) return;
            if (!VisitGuard.IsVisiting) { targets.Clear(); rvoBlocked.Clear(); return; }

            foreach (EntityCharacter character in EntityCharacter.Instances)
            {
                if (character == null) continue;
                ICharacterView view = character.CharacterView;
                SerializedGuid guid = IdentityOf(character);
                if (guid.IsEmpty || view == null || view.Mover == null) continue;
                if (!targets.TryGetValue(guid, out Vector3 target)) continue;

                Park(view);
                Vector3 toTarget = target - character.transform.position;
                toTarget.y = 0f;
                float distance = toTarget.magnitude;
                if (distance <= SettleDistance) continue;
                Vector3 velocity = Vector3.ClampMagnitude(toTarget * SteerGain, MaxSpeed);
                view.Mover.Move(velocity);
            }
        }

        /// <summary>Stable cross-machine identity: creatures by persistence guid, NPCs by
        /// their entity asset guid (asset guids are identical on every install).</summary>
        private static SerializedGuid IdentityOf(EntityCharacter character)
        {
            if (character.CharacterView is CreatureView creature) return creature.Guid;
            if (character.CharacterView is NpcView && character.Entity != null) return character.Entity.SerializedGuid;
            return default;
        }

        private void SendIfDue()
        {
            if (Time.time < nextSend) return;
            nextSend = Time.time + SendInterval;

            GhostSession active = GhostSession.Active;
            if (active == null || !active.HandshakeOk || !active.ServedWorld) return; // only the world owner streams
            if (GamePersistence.Instance == null || VisitGuard.IsVisiting) return;

            sendBuffer.Clear();
            foreach (EntityCharacter character in EntityCharacter.Instances)
            {
                if (character == null) continue;
                SerializedGuid guid = IdentityOf(character); // creatures AND NPCs
                if (guid.IsEmpty) continue;
                sendBuffer.Add(new Protocol.CreatureSnap(guid,
                    character.transform.position, character.transform.eulerAngles.y));
                if (sendBuffer.Count >= MaxPerPacket) break;
            }
            if (sendBuffer.Count == 0) return;

            RoomAsset room = GamePersistence.CurrentRoomAsset;
            active.SendCreatureStates(room != null ? room.SerializedGuid : default,
                GamePersistence.Instance.CurrentRoomInstanceGuid, sendBuffer);
        }

        private void Apply(SerializedGuid room, SerializedGuid roomInstance, Protocol.CreatureSnap[] snaps)
        {
            if (!VisitGuard.IsVisiting || GamePersistence.Instance == null || snaps == null) return;
            RoomAsset myRoom = GamePersistence.CurrentRoomAsset;
            if (myRoom == null || myRoom.SerializedGuid != room
                || GamePersistence.Instance.CurrentRoomInstanceGuid != roomInstance) return;

            foreach (Protocol.CreatureSnap snap in snaps)
            {
                ICharacterView view = FindPuppet(snap.Guid);
                if (view == null || view.Mover == null) continue; // not spawned on this copy (plot-time drift)

                Park(view);
                if (rvoBlocked.Add(snap.Guid)) view.Mover.AddRvoUsageBlocker("MoonlightTogether");

                targets[snap.Guid] = snap.Pos; // SteerPuppets walks them there each frame
                float distance = Vector3.Distance(view.Character.transform.position, snap.Pos);
                if (distance > TeleportDistance)
                {
                    view.Mover.Teleport(snap.Pos, forceToWalkablePosition: true, roundPositionToNodeCenter: false);
                }
            }
        }

        private static ICharacterView FindPuppet(SerializedGuid guid)
        {
            foreach (EntityCharacter character in EntityCharacter.Instances)
            {
                if (character != null && IdentityOf(character) == guid) return character.CharacterView;
            }
            return null;
        }

        /// <summary>Take control: creatures go into the game's own director-control state
        /// (re-asserted — dialogue toggles can pull them out); NPCs just get their
        /// schedule-driven destination cleared so the walker never fights the steering.</summary>
        private static void Park(ICharacterView view)
        {
            if (view is CreatureView creature)
            {
                var machine = creature.CreatureBehaviour != null ? creature.CreatureBehaviour.StateMachine : null;
                if (machine == null || machine.CurrentState is CreatureDirectorState) return;
                machine.GotoState<CreatureDirectorState>(new object[] { true }); // manuallyGoToNextState: never self-exits
            }
            else if (view is NpcView npc && npc.Mover != null && npc.Mover.HasPath)
            {
                npc.Mover.ClearDestination();
            }
        }
    }
}
