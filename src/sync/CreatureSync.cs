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
    /// controls this creature" state — non-interruptible, wander cleared), and steers it:
    /// pathfound SetDestination for small gaps, Teleport for big corrections. Ambient
    /// critters (butterflies) have no stable identity and stay local; NPCs track roughly via
    /// the synced clock already.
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
                if (character == null || !(character.CharacterView is CreatureView creature)) continue;
                if (!targets.TryGetValue(creature.Guid, out Vector3 target)) continue;
                if (creature.Mover == null) continue;

                Park(creature);
                Vector3 toTarget = target - character.transform.position;
                toTarget.y = 0f;
                float distance = toTarget.magnitude;
                if (distance <= SettleDistance) continue;
                Vector3 velocity = Vector3.ClampMagnitude(toTarget * SteerGain, MaxSpeed);
                creature.Mover.Move(velocity);
            }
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
                if (character == null || !(character.CharacterView is CreatureView creature)) continue;
                if (creature.Guid.IsEmpty) continue;
                sendBuffer.Add(new Protocol.CreatureSnap(creature.Guid,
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
                CreatureView view = FindCreature(snap.Guid);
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

        private static CreatureView FindCreature(SerializedGuid guid)
        {
            foreach (EntityCharacter character in EntityCharacter.Instances)
            {
                if (character != null && character.CharacterView is CreatureView creature && creature.Guid == guid)
                {
                    return creature;
                }
            }
            return null;
        }

        /// <summary>Hold the creature in the game's own director-control state (re-asserted:
        /// the game can pull creatures out of it when its dialogue state toggles).</summary>
        private static void Park(CreatureView view)
        {
            var machine = view.CreatureBehaviour != null ? view.CreatureBehaviour.StateMachine : null;
            if (machine == null || machine.CurrentState is CreatureDirectorState) return;
            machine.GotoState<CreatureDirectorState>(new object[] { true }); // manuallyGoToNextState: never self-exits
        }
    }
}
