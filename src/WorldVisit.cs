using System;
using System.Collections.Generic;
using Chicken.Utilities;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 3 v1 — visiting a friend's world. Press VisitKey during a ghost session to request
    /// the peer's world; their instance serializes its live persistence graph and streams it
    /// over; this side writes it into a FRESH save slot (never the peer's GUID — on a shared
    /// test machine that would overwrite the real save), grafts YOUR look onto the copy's
    /// player (so you walk their world as yourself, not wearing their face), exits to the menu,
    /// and auto-loads in. The ghost session survives the transition — once both are in the same
    /// room of the same world, ghosts render as usual.
    ///
    /// v1 rules: the borrowed world is a frozen copy (worlds drift after the join); nothing
    /// you do there persists (VisitGuard suppresses ALL saves of it) or travels back; going
    /// home = quit to menu and load your own save. Borrowed slots are deleted on next startup.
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
                    if (!visitGuid.IsEmpty)
                    {
                        try
                        {
                            PersistenceService.Instance.DeleteGamePersistenceAsync(visitGuid).GetAwaiter().GetResult();
                            MoonlightTogetherPlugin.Log.LogInfo($"[Visit] Borrowed slot {visitGuid} deleted.");
                        }
                        catch (Exception) { /* next-launch cleanup list still has it */ }
                    }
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

        /// <summary>
        /// The borrowed slot's save card, built by hand: the game's CreateMetaData reads the
        /// STATIC Instance for its Guid — it stomped a real save once (in-world) and NREs at
        /// the main menu (seamless join). Never call it on a non-Instance graph.
        /// </summary>
        private static GameMetaPersistence BuildMetaFor(GamePersistence graph)
        {
            int coins = 0;
            foreach (InventoryPersistence inventory in graph.Player.Inventories)
            {
                if (inventory.Guid != AddressableLibrary<AssetLibrary>.Instance.WalletInventoryEntity.SerializedGuid) continue;
                foreach (InventorySlotPersistence slot in inventory.Slots)
                {
                    if (!(slot.ItemAsset != AddressableLibrary<AssetLibrary>.Instance.CoinItemAsset)) coins += slot.Amount;
                }
            }
            var vars = AddressableLibrary<VariableLibrary>.Instance;
            return new GameMetaPersistence
            {
                Guid = graph.Guid,
                PlayerName = vars.PlayerName.GetStringValue(graph),
                Coins = coins,
                DayInSeason = vars.DayInSeason.GetIntValue(graph),
                Year = vars.Year.GetIntValue(graph),
                SeasonAssetGuid = vars.Season.GetAssetValue(graph)?.SerializedGuid ?? SerializedGuid.Empty,
                Playtime = graph.Player.Playtime,
                TimeCreated = graph.TimeCreated,
                TimeLastPlayed = DateTime.UtcNow.ToString("O"),
            };
        }

        /// <summary>The peer's world arrived: fresh slot, graft our look, exit, auto-load.</summary>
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

            // Fresh slot GUID: never the peer's (same-machine testing shares one save library).
            visited.Guid = SerializedGuid.NewGuid();
            visitGuid = visited.Guid;
            if (GamePersistence.Instance != null) homeGuid = GamePersistence.Instance.Guid; // else set at seamless start

            GameMetaPersistence meta = BuildMetaFor(visited); // never CreateMetaData on a non-Instance graph
            PersistenceService.Instance.SaveGamePersistenceAsync(visited, meta).GetAwaiter().GetResult();
            RememberForCleanup(visitGuid);
            VisitGuard.VisitGuid = visitGuid;

            pendingLoadGuid = visitGuid;
            stage = Stage.WaitingForMenu;
            if (GamePersistence.Instance != null)
            {
                log.LogInfo($"[Visit] Borrowed world staged as slot {visitGuid} - leaving your world (it saves normally). Press the visit key again anytime to go home.");
                EventBus.OnExitGameRequest.Dispatch();
            }
            else
            {
                // Seamless join: already at the menu — the next poll loads straight in.
                log.LogInfo($"[Visit] Borrowed world staged as slot {visitGuid} - loading in. Press the visit key anytime to go home.");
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
                    try
                    {
                        PersistenceService.Instance.DeleteGamePersistenceAsync(visitGuid).GetAwaiter().GetResult();
                        MoonlightTogetherPlugin.Log.LogInfo($"[Visit] Borrowed slot {visitGuid} deleted.");
                    }
                    catch (Exception)
                    {
                        // still on the next-launch cleanup list
                    }
                }
            }
        }

        // ---- borrowed-slot cleanup (they must never linger in the save list) ----

        private void RememberForCleanup(SerializedGuid guid)
        {
            string existing = MoonlightTogetherPlugin.VisitCleanupList.Value;
            MoonlightTogetherPlugin.VisitCleanupList.Value =
                string.IsNullOrEmpty(existing) ? guid.ToString() : existing + ";" + guid;
        }

        /// <summary>
        /// Continuous borrowed-slot cleanup — not just at startup. A guest can leave the
        /// borrowed world through the game's OWN quit (or close the game), bypassing the
        /// go-home/kick delete paths; the slot must never sit in the save list until a restart.
        /// Never sweeps mid-flow (stage guard) so a freshly staged slot can't be deleted
        /// before it loads.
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
