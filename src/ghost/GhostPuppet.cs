using System.Collections.Generic;
using Chicken.Utilities;
using Minigames.Core;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// The rendered ghost of one remote player: spawn/despawn, snapshot-interpolated movement,
    /// animation driving (asymmetric Speed damping + the idle CrossFade deadlock rescue),
    /// held-item visuals, nameplate. Pure presentation — protocol and peer state live in
    /// GhostSession. Every rig rule here was earned the hard way: see docs/GOTCHAS.md.
    /// </summary>
    internal sealed class GhostPuppet
    {
        private const float InterpDelay = 0.15f;

        private readonly string tag;

        private MinigameCharacterView ghost;
        private Animator ghostAnim; // the inner Unity Animator, driven directly
        private int idleStateHash;  // captured at spawn; the deadlock-rescue target
        private float stoppedSince = -1f;
        private bool ready;
        private string appliedLookKey;

        private readonly struct Snap
        {
            public readonly float At;
            public readonly Protocol.Presence P;
            public Snap(float at, Protocol.Presence p) { At = at; P = p; }
        }
        private readonly List<Snap> snaps = new List<Snap>(64);

        private SerializedGuid appliedHeldGuid;
        private float nextHeldRetry;
        private AddressableHandle heldHandle;
        private ItemAsset appliedHeldItem;

        internal GhostPuppet(string tag) => this.tag = tag;

        internal bool Exists
        {
            get
            {
                if (ghost == null && ready) ready = false; // room switch destroyed it externally
                return ghost != null;
            }
        }

        internal bool Ready => Exists && ready;
        internal string AppliedLookKey => appliedLookKey;

        internal void PushSnapshot(in Protocol.Presence p)
        {
            snaps.Add(new Snap(Time.time, p));
            if (snaps.Count > 64) snaps.RemoveAt(0);
        }

        internal void Spawn(in Protocol.Presence at, bool hasLook, in Protocol.Appearance look)
        {
            ghost = Object.Instantiate(
                AddressableLibrary<AssetLibrary>.Instance.MinigameCharacterView,
                MonoBehaviourSingleton<RoomContainers>.Instance.Objects);
            ghost.transform.position = at.Pos;
            ghost.Character.transform.position = at.Pos;
            // Wrapper components stay enabled (matching the known-good offline puppet), but we
            // never call LookAtDirection and write rotation directly — see GOTCHAS for the
            // head-desync/spin/freeze findings behind this recipe.
            ghost.Character.ClearLookAt();
            var animField = typeof(MinigameCharacterAnimator).GetField("animator",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            ghostAnim = animField?.GetValue(ghost.Animator) as Animator;

            string plateName = hasLook && !string.IsNullOrEmpty(look.Name) ? look.Name : "Friend";
            MinigameCharacterView spawned = ghost; // callback guard: ghost may be replaced
            void OnReady()
            {
                if (ghost != spawned) return;
                ready = true;
                // The ghost spawns idle — remember that state as the deadlock-rescue target.
                if (ghostAnim != null) idleStateHash = ghostAnim.GetCurrentAnimatorStateInfo(0).shortNameHash;
                GhostNameplate.Attach(ghost.Character.transform, plateName);
            }

            if (hasLook && look.Items.Length > 0)
            {
                appliedLookKey = look.LookKey;
                ghost.SetupWithCustomizations(null, AppearanceSync.Resolve(look.Items), OnReady,
                    setupEntityComponents: false);
            }
            else
            {
                appliedLookKey = null; // local-look fallback until an Appearance packet lands
                ghost.Setup(null, OnReady, setupEntityComponents: false);
            }
            MoonlightTogetherPlugin.Log.LogInfo(
                $"{tag} Peer detected - ghost spawned at {at.Pos} ({(hasLook ? "peer look" : "local-look fallback")}).");
        }

        /// <summary>Interpolated movement + animation + held item, once per frame while alive.</summary>
        internal void Render(in Protocol.Presence target, SerializedGuid heldGuid)
        {
            if (!Ready) return;
            ApplyInterpolatedMotion();
            ApplyAnimation(target);
            ApplyHeldItem(heldGuid);
        }

        /// <summary>True while the puppet fires its own animator triggers — ToolSwingCapture
        /// patches the SetTrigger extension globally and must never echo these back.</summary>
        internal static bool FiringGhostTrigger;

        internal void FireHarvest()
            => FireTrigger(AddressableLibrary<AnimatorParameterLibrary>.Instance?.Harvest);

        /// <summary>The peer used their held tool: play that tool's own use-trigger (every
        /// tool asset ships one — the same trigger the game fires on the real player).</summary>
        internal void FireToolUse(SerializedGuid heldGuid)
        {
            if (heldGuid.IsEmpty) return;
            FireTrigger(Asset.Load<ItemAsset>(heldGuid)?.ToolAddon?.AnimatorTriggerUse);
        }

        /// <summary>Fire an arbitrary animator trigger on the ghost (tree-shake grab, etc).</summary>
        internal void FireTrigger(AnimatorParameterAsset trigger)
        {
            if (!Ready || ghostAnim == null || trigger == null) return;
            FiringGhostTrigger = true;
            try { ghostAnim.SetTrigger(trigger); }
            finally { FiringGhostTrigger = false; }
        }

        internal void Despawn(bool keepSnapshots = false)
        {
            ClearHeldItem();
            appliedHeldGuid = default;
            if (ghost != null) Object.Destroy(ghost.gameObject);
            ghost = null;
            ghostAnim = null;
            idleStateHash = 0;
            stoppedSince = -1f;
            ready = false;
            appliedLookKey = null;
            if (!keepSnapshots) snaps.Clear();
        }

        private void ApplyInterpolatedMotion()
        {
            // Find the two snapshots straddling (now - InterpDelay) and glide between them —
            // exact positions, continuous yaw, no chasing. Snap across teleports.
            if (snaps.Count == 0) return;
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

        private void ApplyAnimation(in Protocol.Presence target)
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

        private void ApplyHeldItem(SerializedGuid heldGuid)
        {
            if (heldGuid == appliedHeldGuid || Time.time < nextHeldRetry) return;
            ClearHeldItem();
            if (heldGuid.IsEmpty)
            {
                appliedHeldGuid = heldGuid;
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Peer emptied their hands.");
                return;
            }

            ItemAsset item = Asset.Load<ItemAsset>(heldGuid);
            if (item == null)
            {
                appliedHeldGuid = heldGuid; // permanent for this guid — version drift won't heal
                MoonlightTogetherPlugin.Log.LogWarning($"{tag} Held item guid {heldGuid} did not resolve (version drift?).");
                return;
            }

            Transform locator = GhostHeldItem.FindGrabLocator(ghost, tag);
            if (locator == null)
            {
                nextHeldRetry = Time.time + 1f; // rig may still be loading async — retry
                return;
            }
            appliedHeldGuid = heldGuid;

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
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} Ghost now holds '{item.name}'.");
                });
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
    }
}
