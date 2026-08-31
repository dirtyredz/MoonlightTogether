using System;
using System.Collections.Generic;
using Chicken.Utilities;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 3 v1 — visiting a friend's world. Press VisitKey during a ghost session to request
    /// the peer's world; their instance serializes its live persistence graph and streams it
    /// over; this side holds the copy IN MEMORY ONLY (BorrowedWorldLoader serves it to the
    /// game's load pipeline — nothing is ever written to the save library, so no phantom save
    /// can appear in the list), grafts YOUR look onto the copy's player (so you walk their
    /// world as yourself, not wearing their face), exits to the menu, and auto-loads in. The
    /// ghost session survives the transition — once both are in the same room of the same
    /// world, ghosts render as usual.
    ///
    /// v1 rules: the borrowed world is a frozen copy (worlds drift after the join); nothing
    /// you do there persists (VisitGuard suppresses ALL saves of it) or travels back; going
    /// home = quit to menu and load your own save. Dropping the RAM copy IS the cleanup.
    /// </summary>
    internal sealed class WorldVisit : MonoBehaviour
    {
        internal static WorldVisit Instance;

        private enum Stage { Idle, AwaitingBlob, WaitingForMenu, MenuNotice }

        private void Awake() => Instance = this;

        private Stage stage = Stage.Idle;
        private static bool autoVisitQueued;
        private static bool seamlessQueued;
        private EntityCustomizationPersistence myDiskLook;
        private GhostSession subscribed;

        /// <summary>
        /// Seamless join: guest is at the main menu — read their look straight from their most
        /// recent save FILE (no own-world load, no double loading screen) and travel directly
        /// into the host's world.
        /// </summary>
        internal static void QueueSeamlessJoin() => seamlessQueued = true;

        /// <summary>
        /// Guests joining a session travel to the host's world automatically ("load into MY
        /// save"): once the guest is in-world with the session live, the visit flow fires
        /// without a key press. Their own save loads first — that's where their character
        /// comes from — then the transfer whisks them over.
        /// </summary>
        internal static void QueueAutoVisit()
        {
            if (MoonlightTogetherPlugin.AutoVisitHost.Value) autoVisitQueued = true;
        }
        private SerializedGuid visitGuid;
        private SerializedGuid homeGuid;
        private SerializedGuid pendingLoadGuid;
        private float nextMenuPoll;
        private float requestTimeoutAt;
        private float nextRequestRetry;
        private float nextCleanupSweep;

        private void Update()
        {
            RunCleanupSweep();
            RepairLastPlayedPointer();
            ResubscribeIfSessionChanged();

            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.VisitKey.Value)) HandleVisitKey();

            if (autoVisitQueued && stage == Stage.Idle && !VisitGuard.IsVisiting
                && GhostSession.Active != null && GhostSession.Active.HandshakeOk
                && GamePersistence.Instance != null)
            {
                autoVisitQueued = false;
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] Auto-visit: traveling to the host's world...");
                stage = Stage.AwaitingBlob;
                requestTimeoutAt = Time.time + 60f;
                GhostSession.Active.RequestWorld();
            }
            if (autoVisitQueued && GhostSession.Active == null) autoVisitQueued = false; // session died first

            if (seamlessQueued)
            {
                if (GhostSession.Active == null) { seamlessQueued = false; }
                else if (stage == Stage.Idle && GamePersistence.Instance == null
                         && GhostSession.Active.HandshakeOk
                         && PersistenceService.GameMetaPersistences.Count > 0)
                {
                    TryStartSeamlessJoin();
                }
            }

            // Host dropped while we're standing in their borrowed world: exit to the MAIN MENU
            // with a notice. Keyed on peer SILENCE, not session teardown — Hellos flow every 2s
            // from a live peer, and LAN has no lobby callback to announce a departure.
            if (VisitGuard.IsVisiting && stage == Stage.Idle
                && (GhostSession.Active == null || !GhostSession.Active.PeerAlive))
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] Host disconnected - returning to the main menu.");
                SteamLobby.Instance?.StopSession();
                LanGhostSpike.Instance?.StopSession();
                stage = Stage.MenuNotice;
                nextMenuPoll = 0f;
                EventBus.OnExitGameRequest.Dispatch();
            }

            if (stage == Stage.MenuNotice && Time.time >= nextMenuPoll)
            {
                nextMenuPoll = Time.time + 0.5f;
                var app = FindObjectOfType<AppStateMachine>();
                if (app != null && app.CurrentState is AppMenuStateMachine)
                {
                    VisitGuard.VisitGuid = default;
                    BorrowedWorldLoader.BorrowedWorld = null; // drop the RAM copy - that IS the cleanup
                    SessionHud.ShowNotice("Your host has disconnected.\nThe session has ended.");
                    stage = Stage.Idle;
                }
            }

            // Re-send the request until chunks flow — the first one can race the handshake and
            // be (correctly) dropped by the host's security gate.
            if (stage == Stage.AwaitingBlob && Time.time >= nextRequestRetry)
            {
                nextRequestRetry = Time.time + 3f;
                GhostSession.Active?.RequestWorld();
            }

            if (stage == Stage.AwaitingBlob && Time.time >= requestTimeoutAt)
            {
                stage = Stage.Idle;
                MoonlightTogetherPlugin.Log.LogWarning(
                    "[Visit] No complete world within 60s - request reset. See the chunk-progress lines for where it stalled.");
            }

            if (stage == Stage.WaitingForMenu && Time.time >= nextMenuPoll)
            {
                nextMenuPoll = Time.time + 0.5f;
                TryLoadFromMenu();
            }
        }

        private void HandleVisitKey()
        {
            var log = MoonlightTogetherPlugin.Log;
            if (VisitGuard.IsVisiting)
            {
                GoHome();
                return;
            }
            if (GhostSession.Active == null)
            {
                log.LogWarning("[Visit] No active ghost session - connect to a friend first.");
                return;
            }
            if (GamePersistence.Instance == null)
            {
                log.LogWarning("[Visit] Load a save first.");
                return;
            }
            if (stage != Stage.Idle)
            {
                log.LogInfo("[Visit] A visit is already in progress.");
                return;
            }
            stage = Stage.AwaitingBlob;
            requestTimeoutAt = Time.time + 60f; // relay bandwidth ramps; a ~1MB save can take a while
            GhostSession.Active.RequestWorld();
            log.LogInfo("[Visit] Requested the peer's world...");
        }

        private void TryStartSeamlessJoin()
        {
            seamlessQueued = false;
            GameMetaPersistence newest = SteamLobby.FindNewestSave();
            if (newest == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[Visit] Seamless join: no saves found - create a character first.");
                return;
            }

            GamePersistence own = PersistenceService.Instance.LoadGamePersistenceAsync(newest.Guid).GetAwaiter().GetResult();
            if (own == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[Visit] Seamless join: could not read your save - load it manually instead.");
                return;
            }

            homeGuid = newest.Guid;
            myDiskLook = own.EntityCustomizations.FindOrCreate(AddressableLibrary<AssetLibrary>.Instance.PlayerEntity);
            stage = Stage.AwaitingBlob;
            requestTimeoutAt = Time.time + 60f;
            GhostSession.Active.RequestWorld();
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[Visit] Seamless join: traveling to the host's world as '{newest.PlayerName}' (look read from your save file).");
        }

        /// <summary>Leave the borrowed world back to your own save (the game's own quit UI can
        /// be gated inside a borrowed world — the mod provides the way home itself).</summary>
        internal void GoHome()
        {
            if (!VisitGuard.IsVisiting || stage != Stage.Idle) return;
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Going home...");
            pendingLoadGuid = homeGuid;
            stage = Stage.WaitingForMenu;
            EventBus.OnExitGameRequest.Dispatch();
        }

        private void ResubscribeIfSessionChanged()
        {
            if (GhostSession.Active == subscribed) return;
            if (subscribed != null)
            {
                subscribed.OnWorldRequested -= HandleWorldRequested;
                subscribed.OnWorldBlobReceived -= HandleWorldBlob;
            }
            subscribed = GhostSession.Active;
            if (subscribed != null)
            {
                subscribed.OnWorldRequested += HandleWorldRequested;
                subscribed.OnWorldBlobReceived += HandleWorldBlob;
            }
        }

        /// <summary>Peer wants to visit US: serialize the live world and stream it over.</summary>
        private void HandleWorldRequested()
        {
            if (GamePersistence.Instance == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[Visit] Peer requested our world but no save is loaded - ignored.");
                return;
            }
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Peer requested our world - serializing...");
            byte[] blob = SerializationUtility.SerializeData(GamePersistence.Instance);
            GhostSession.Active?.SendWorldBlob(blob);
        }

        /// <summary>The peer's world arrived: graft our look, hold it in RAM, exit, auto-load.</summary>
        private void HandleWorldBlob(byte[] blob)
        {
            try
            {
                HandleWorldBlobInner(blob);
            }
            catch (Exception e)
            {
                // Never die silently mid-stage: log, reset, and let a retry start clean.
                MoonlightTogetherPlugin.Log.LogError($"[Visit] Staging the borrowed world failed: {e}");
                stage = Stage.Idle;
                myDiskLook = null;
            }
        }

        private void HandleWorldBlobInner(byte[] blob)
        {
            var log = MoonlightTogetherPlugin.Log;
            if (stage != Stage.AwaitingBlob)
            {
                log.LogWarning("[Visit] Unsolicited world snapshot - ignored.");
                return;
            }

            GamePersistence visited;
            try
            {
                visited = SerializationUtility.DeserializeData<GamePersistence>(blob);
            }
            catch (Exception e)
            {
                log.LogError($"[Visit] Peer world failed to deserialize (version drift?): {e.Message}");
                stage = Stage.Idle;
                return;
            }
            if (visited == null)
            {
                log.LogError("[Visit] Peer world deserialized to nothing - aborted.");
                stage = Stage.Idle;
                return;
            }

            // Identity graft: replace the copy's player look with OURS — captured from the
            // still-loaded save, or (seamless join) read from the save file at the menu.
            EntityAsset playerEntity = AddressableLibrary<AssetLibrary>.Instance.PlayerEntity;
            EntityCustomizationPersistence mine = GamePersistence.Instance != null
                ? GamePersistence.Instance.EntityCustomizations.FindOrCreate(playerEntity)
                : myDiskLook;
            myDiskLook = null;
            if (mine == null)
            {
                log.LogError("[Visit] No source for your own look - aborted.");
                stage = Stage.Idle;
                return;
            }
            EntityCustomizationPersistence theirs = visited.EntityCustomizations.FindOrCreate(playerEntity);
            theirs.BodyView = new AssetRef<BodyViewAsset>(mine.BodyView.Asset);
            theirs.Customizations = new List<CustomizationPersistence>(mine.Customizations);

            // Fresh sentinel GUID: never the peer's (same-machine testing shares one save
            // library, and the guid must never collide with a real save on disk).
            visited.Guid = SerializedGuid.NewGuid();
            visitGuid = visited.Guid;
            if (GamePersistence.Instance != null) homeGuid = GamePersistence.Instance.Guid; // else set at seamless start

            // RAM only: BorrowedWorldLoader serves this graph to the game's load pipeline.
            // Nothing is written to the save library — no slot, no meta, nothing to clean up.
            BorrowedWorldLoader.BorrowedWorld = visited;
            VisitGuard.VisitGuid = visitGuid;

            pendingLoadGuid = visitGuid;
            stage = Stage.WaitingForMenu;
            if (GamePersistence.Instance != null)
            {
                log.LogInfo("[Visit] Their world arrived (kept in memory - your save list is untouched). Leaving your world; it saves normally. Press the visit key again anytime to go home.");
                EventBus.OnExitGameRequest.Dispatch();
            }
            else
            {
                // Seamless join: already at the menu — the next poll loads straight in.
                log.LogInfo("[Visit] Their world arrived (kept in memory - your save list is untouched). Loading in...");
                nextMenuPoll = 0f;
            }
        }

        private void TryLoadFromMenu()
        {
            var app = FindObjectOfType<AppStateMachine>();
            if (app == null) return;
            if (app.CurrentState is AppMenuStateMachine menu)
            {
                bool goingHome = pendingLoadGuid == homeGuid && !homeGuid.IsEmpty && pendingLoadGuid != visitGuid;
                MoonlightTogetherPlugin.Log.LogInfo(goingHome
                    ? "[Visit] At the menu - loading your own world..."
                    : "[Visit] At the menu - loading the borrowed world...");
                menu.LoadGame(pendingLoadGuid);
                stage = Stage.Idle; // from here it's just "a world is loaded" + VisitGuard

                if (goingHome)
                {
                    VisitGuard.VisitGuid = default;
                    BorrowedWorldLoader.BorrowedWorld = null; // drop the RAM copy - that IS the cleanup
                }
            }
        }

        // ---- legacy cleanup + Continue-pointer repair ----

        /// <summary>
        /// The game stamps "last played save" into its global file when the borrowed world
        /// loads. Left alone, the menu's Continue button would later chase a save that only
        /// ever existed in memory (worst case starting a brand-new game under that guid).
        /// While visiting, point it back at YOUR save.
        /// </summary>
        private void RepairLastPlayedPointer()
        {
            if (!VisitGuard.IsVisiting || homeGuid.IsEmpty) return;
            var global = GlobalPersistence.Instance;
            if (global == null || global.LastPlayedGameSave != VisitGuard.VisitGuid) return;
            global.LastPlayedGameSave = homeGuid;
            PersistenceService.Instance?.SaveGlobalPersistenceAsync(global).GetAwaiter().GetResult();
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Continue-button pointer repaired to your own save.");
        }

        /// <summary>
        /// LEGACY sweep: builds before 0.1.14 wrote borrowed worlds to real save slots and
        /// queued them here for deletion; some may still linger on disk (one did). Borrowed
        /// worlds are RAM-only now, so nothing new ever enters this list — this just drains
        /// what old builds left behind. Never sweeps mid-flow (stage guard).
        /// </summary>
        private void RunCleanupSweep()
        {
            if (Time.time < nextCleanupSweep) return;
            nextCleanupSweep = Time.time + 5f;

            if (stage != Stage.Idle) return;
            string list = MoonlightTogetherPlugin.VisitCleanupList.Value;
            if (string.IsNullOrEmpty(list)) return;
            if (PersistenceService.Instance == null) return; // services not up yet

            var keep = new List<string>();
            foreach (string s in list.Split(';'))
            {
                SerializedGuid guid = SerializedGuid.FromString(s);
                if (guid.IsEmpty) continue;
                if (GamePersistence.Instance != null && GamePersistence.Instance.Guid == guid)
                {
                    keep.Add(s); // currently loaded (session restored mid-visit?) - try next launch
                    continue;
                }
                try
                {
                    PersistenceService.Instance.DeleteGamePersistenceAsync(guid).GetAwaiter().GetResult();
                    MoonlightTogetherPlugin.Log.LogInfo($"[Visit] Cleaned up borrowed slot {guid}.");
                }
                catch (Exception e)
                {
                    MoonlightTogetherPlugin.Log.LogWarning($"[Visit] Could not clean borrowed slot {guid}: {e.Message}");
                    keep.Add(s);
                }
            }
            MoonlightTogetherPlugin.VisitCleanupList.Value = string.Join(";", keep);
        }
    }
}
