using System.Collections.Generic;
using Chicken.Utilities;
using Minigames.Core;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Spike 0d (PLAN.md) — a full local ghost rehearsal. Spawns a "delayed twin" that replays
    /// your position, speed, and a state allowlist (sit/fish/broom/eat) 0.5s late — exactly the
    /// data a real ghost packet will carry, with the delay standing in for network lag.
    /// Verifies the puppet's animator actually has the allowlist parameters (each bool is
    /// read back once after its first set; a param the controller lacks reads back false).
    /// </summary>
    internal sealed class StateMirrorSpike : MonoBehaviour
    {
        private const float DelaySeconds = 0.5f;

        private readonly struct Sample
        {
            public readonly float Time;
            public readonly Vector3 Pos;
            public readonly float Speed;
            public readonly string State;
            public Sample(float time, Vector3 pos, float speed, string state)
            { Time = time; Pos = pos; Speed = speed; State = state; }
        }

        private readonly Queue<Sample> samples = new Queue<Sample>();
        private readonly HashSet<string> verifiedParams = new HashSet<string>();
        private MinigameCharacterView puppet;
        private bool ready;
        private Vector3 lastAppliedPos;
        private string lastAppliedState = "";
        private float nextPositionLog;

        private void Update()
        {
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.StateMirrorKey.Value))
            {
                if (puppet == null) Spawn();
                else Despawn();
            }

            if (puppet == null)
            {
                if (ready)
                {
                    MoonlightTogetherPlugin.Log.LogInfo("[StateMirror] Twin destroyed externally (room switch?). State reset.");
                    Reset();
                }
                return;
            }
            if (!ready || !MonoBehaviourSingleton<PlayerView>.Exists) return;

            RecordSample();
            ReplayDelayed();
        }

        private void Spawn()
        {
            if (!AssetLibrary.Exists
                || !MonoBehaviourSingleton<PlayerView>.Exists
                || !MonoBehaviourSingleton<RoomContainers>.Exists)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[StateMirror] Not in a loaded world yet - load a save first.");
                return;
            }

            // Round-1 lesson: a sideways offset clips through walls indoors. The twin now replays
            // your exact path (real ghosts occupy the friend's true position anyway) — walk and it
            // trails you; stand still and it catches up and overlaps, which is fine for a spike.
            lastAppliedPos = SpikeUtil.PlayerBody.position;

            puppet = Object.Instantiate(
                AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
            puppet.transform.position = lastAppliedPos;
            puppet.Character.transform.position = lastAppliedPos;
            SpikeUtil.LogSpawn("[StateMirror]", lastAppliedPos);
            puppet.Setup(null, () =>
            {
                if (puppet == null) return;
                ready = true;
                MoonlightTogetherPlugin.Log.LogInfo(
                    "[StateMirror] Delayed twin ready - it replays your exact path 0.5s late. Walk, sit, fish, ride the broom.");
            }, setupEntityComponents: false);
        }

        private void RecordSample()
        {
            PlayerView player = MonoBehaviourSingleton<PlayerView>.Instance;
            samples.Enqueue(new Sample(
                Time.time,
                player.Mover.transform.position, // the ROOT never moves - see GOTCHAS
                player.Mover.DesiredSmoothVelocity.magnitude,
                StatePath(player.StateMachine)));
        }

        /// <summary>
        /// Full nested state path, e.g. "PlayerInteractionStateMachine/PlayerFishingStateMachine/
        /// FishingCastState". Round-3 finding: activities live in NESTED machines — the top-level
        /// CurrentState only ever says "PlayerInteractionStateMachine", so descend to the leaf.
        /// Read live each frame, never exit events (GOTCHAS).
        /// </summary>
        private static string StatePath(StateMachine machine)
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

        private void ReplayDelayed()
        {
            bool applied = false;
            Sample toApply = default;
            while (samples.Count > 0 && Time.time - samples.Peek().Time >= DelaySeconds)
            {
                toApply = samples.Dequeue();
                applied = true;
            }
            if (!applied) return;

            Vector3 target = toApply.Pos;
            Vector3 move = target - lastAppliedPos;
            puppet.Character.transform.position = target;
            if (move.sqrMagnitude > 0.0001f)
            {
                puppet.Character.LookAtDirection(move.normalized, LookAtType.Full);
            }
            lastAppliedPos = target;

            if (Time.time >= nextPositionLog)
            {
                nextPositionLog = Time.time + 5f;
                MoonlightTogetherPlugin.Log.LogInfo($"[StateMirror] Twin at {target}, state '{toApply.State}', speed {toApply.Speed:F1}.");
            }

            var lib = AddressableLibrary<AnimatorParameterLibrary>.Instance;
            puppet.Animator.SetFloat(lib.Speed, toApply.Speed);
            MirrorBool(lib.IsSitting, toApply.State.Contains("Sit"));
            MirrorBool(lib.IsFishing, toApply.State.Contains("Fishing"));
            MirrorBool(lib.IsBroomRiding, toApply.State.Contains("Broom"));
            MirrorBool(lib.IsEating, toApply.State.Contains("Consume") || toApply.State.Contains("Eat"));

            // One-shot actions are triggers, not bools — fire on the state transition. Harvest
            // is the demo; the Phase-1 protocol will carry transition events for the whole set.
            if (toApply.State != lastAppliedState)
            {
                if (toApply.State.Contains("Harvest") && !lastAppliedState.Contains("Harvest"))
                {
                    puppet.Animator.SetTrigger(lib.Harvest);
                    MoonlightTogetherPlugin.Log.LogInfo("[StateMirror] Harvest trigger fired on the twin.");
                }
                lastAppliedState = toApply.State;
            }
        }

        private void MirrorBool(AnimatorParameterAsset param, bool value)
        {
            puppet.Animator.SetBool(param, value);
            // One-time existence check per param: a controller without it reads back false.
            if (value && verifiedParams.Add(param.AssetName))
            {
                bool readBack = puppet.Animator.GetBool(param);
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"[StateMirror] Param '{param.AssetName}' set true, reads back {readBack}" +
                    (readBack ? " - exists on the puppet animator." : " - MISSING on the puppet animator!"));
            }
        }

        private void Despawn()
        {
            Object.Destroy(puppet.gameObject);
            Reset();
            MoonlightTogetherPlugin.Log.LogInfo("[StateMirror] Twin despawned.");
        }

        private void Reset()
        {
            puppet = null;
            ready = false;
            samples.Clear();
            verifiedParams.Clear();
            lastAppliedState = "";
        }
    }
}
