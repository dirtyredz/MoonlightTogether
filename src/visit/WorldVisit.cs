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

        private enum Stage { Idle, AwaitingBlob, WaitingForMenu, MenuNotice, MenuExit }

        private void Awake()
        {
            Instance = this;
            session = new SessionSubscription(
                s => { s.OnWorldRequested += HandleWorldRequested; s.OnWorldBlobReceived += HandleWorldBlob; },
                s => { s.OnWorldRequested -= HandleWorldRequested; s.OnWorldBlobReceived -= HandleWorldBlob; });
        }

        private Stage stage = Stage.Idle;

        /// <summary>True while a visit transition (transfer, menu hop, load) is in flight.</summary>
        internal bool Busy => stage != Stage.Idle;

        /// <summary>True when we're standing IN the borrowed world with no transition in
        /// flight — the semantic "visit has settled" query (SleepShow's wake-up cue), so
        /// callers never inspect loader internals themselves. Requires the player view: the
        /// world DATA loads well before the room visually exists, and "settled" means
        /// standing in it, not merely loaded.</summary>
        internal bool SettledInBorrowedWorld =>
            !Busy && VisitGuard.IsVisiting
            && ReferenceEquals(GamePersistence.Instance, BorrowedWorldLoader.Loaded)
            && Chicken.Utilities.MonoBehaviourSingleton<PlayerView>.Exists;
        private static bool autoVisitQueued;
        private static bool seamlessQueued;
        private EntityCustomizationPersistence myDiskLook;
        private SessionSubscription session;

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

        private void Update()
        {
            VisitGuard.RunLegacyCleanupSweep(stage == Stage.Idle);
            VisitGuard.RepairLastPlayedPointer(homeGuid);
            session.Update();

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
                SessionDrivers.StopAll();
                stage = Stage.MenuNotice;
                nextMenuPoll = 0f;
                EventBus.OnExitGameRequest.Dispatch();
            }

            if ((stage == Stage.MenuNotice || stage == Stage.MenuExit) && Time.time >= nextMenuPoll)
            {
                nextMenuPoll = Time.time + 0.5f;
                if (MenuLoad.TryGetMainMenu(out _))
                {
                    BorrowedWorldLoader.Clear(); // drop the RAM copies - that IS the cleanup (and clears VisitGuid)
                    if (stage == Stage.MenuNotice)
                    {
                        SessionHud.ShowNotice("Your host has disconnected.\nThe session has ended.");
                    }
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
            GameMetaPersistence newest = MenuLoad.FindNewestSave();
            if (newest == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[Visit] Seamless join: no saves found - create a character first.");
                return;
            }

            var loadResult = PersistenceService.Instance.TryLoadGamePersistenceAsync(newest.Guid).GetAwaiter().GetResult();
            GamePersistence own = loadResult.Persistence;
            if (own == null || loadResult.GameResult == LoadGameResult.Unrecoverable)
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

        /// <summary>Leave the borrowed world to the MAIN MENU (user decision: leaving should
        /// land you at the menu, same place a host-drop kick does — not auto-load a save).</summary>
        internal void GoHome()
        {
            if (!VisitGuard.IsVisiting || stage != Stage.Idle) return;
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Leaving - returning to the main menu...");
            stage = Stage.MenuExit;
            nextMenuPoll = 0f;
            EventBus.OnExitGameRequest.Dispatch();
        }

        /// <summary>The host's day rolled: fetch their world again and reload in — the guest's
        /// copy must never trail the live world by a day (heartbeat triggers this).</summary>
        internal void RequestResync()
        {
            if (!VisitGuard.IsVisiting || stage != Stage.Idle || GhostSession.Active == null) return;
            MoonlightTogetherPlugin.Log.LogInfo("[Visit] Host started a new day - fetching a fresh copy of their world...");
            stage = Stage.AwaitingBlob;
            requestTimeoutAt = Time.time + 60f;
            GhostSession.Active.RequestWorld();
        }

        /// <summary>Peer wants to visit US: serialize the live world and stream it over.</summary>
        private void HandleWorldRequested()
        {
            if (GamePersistence.Instance == null)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[Visit] Peer requested our world but no save is loaded - ignored.");
                return;
            }
            // Never serialize mid-cutscene (sleep sequence above all): the snapshot would
            // capture our player in a half-finished wake-up state, and the guest loading it
            // lands in cutscene limbo with dead menus (seen in testing: "woke up in the
            // coffin, game locked"). The guest re-requests every 3s until we're free.
            if (Entity.Behaviours.EntityPlayerConfiner.IsPlayerConfined.Value || GameDirectorStateMachine.IsActive)
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] Peer requested our world mid-cutscene - serving once it finishes (they retry).");
                return;
            }
            // Same rule for room transitions: a snapshot taken mid-room-switch captures the
            // player half-teleported (observed: guest loaded it invisible with dead input).
            if (AppGameStateMachine.Instance != null && AppGameStateMachine.Instance.CurrentState is GameSwitchRoomState)
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] Peer requested our world mid-room-switch - serving once it settles (they retry).");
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
            bool resync = VisitGuard.IsVisiting; // fresh copy of a world we're already inside
            if (GamePersistence.Instance != null && !resync)
            {
                homeGuid = GamePersistence.Instance.Guid; // never the borrowed guid (resync case)
            }

            // RAM only: BorrowedWorldLoader serves this graph to the game's load pipeline.
            // Nothing is written to the save library — no slot, no meta, nothing to clean up.
            // During a resync the OLD copy stays Loaded (and save-guarded) until this one serves.
            BorrowedWorldLoader.Pending = visited;

            pendingLoadGuid = visitGuid;
            stage = Stage.WaitingForMenu;
            if (GamePersistence.Instance != null)
            {
                log.LogInfo(resync
                    ? "[Visit] Fresh copy of the host's world arrived - reloading to catch up with their new day."
                    : "[Visit] Their world arrived (kept in memory - your save list is untouched). Leaving your world; it saves normally. Press the visit key again anytime to go home.");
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
            if (MenuLoad.TryGetMainMenu(out AppMenuStateMachine menu))
            {
                MoonlightTogetherPlugin.Log.LogInfo("[Visit] At the menu - loading the borrowed world...");
                menu.LoadGame(pendingLoadGuid);
                stage = Stage.Idle; // from here it's just "a world is loaded" + VisitGuard
            }
        }
    }
}
