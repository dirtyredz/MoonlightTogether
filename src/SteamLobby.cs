using System;
using Steamworks;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// The real invite/join flow (spike 0f in-game side; needs two Steam accounts to test):
    ///
    /// HOST: press SteamGhostKey → create a friends-only lobby → the Steam overlay's invite
    /// dialog opens → invite a friend. When they join the lobby, a GhostSession over Steam P2P
    /// starts automatically.
    /// FRIEND: accepts the invite from Steam (game already running with the mod) →
    /// GameLobbyJoinRequested fires → auto-join the lobby → session starts. No key needed.
    /// Press the key again (either side) to leave.
    ///
    /// Single-peer for now: the first other lobby member becomes the session peer.
    /// </summary>
    internal sealed class SteamLobby : MonoBehaviour
    {
        internal static SteamLobby Instance;

        private GhostSession session;
        private CSteamID lobby = CSteamID.Nil;
        private CSteamID sessionPeer = CSteamID.Nil;
        private bool joinedAsGuest;

        internal bool IsActive => session != null || lobby != CSteamID.Nil;
        internal CSteamID CurrentLobby => lobby;

        private void Awake() => Instance = this;

        /// <summary>Create a lobby if none exists (ConnectPanel's entry point).</summary>
        internal void EnsureHosting()
        {
            if (!IsActive && callbacksReady) Host();
        }

        internal void StopSession() => Leave();

        private CallResult<LobbyCreated_t> lobbyCreated;
        private Callback<GameLobbyJoinRequested_t> joinRequested;
        private Callback<LobbyEnter_t> lobbyEntered;
        private Callback<LobbyChatUpdate_t> lobbyChatUpdate;
        private bool callbacksReady;
        private bool launchArgsChecked;
        private bool autoLoadPending;
        private float nextAutoLoadPoll;

        private void Update()
        {
            // The joiner path needs callbacks registered before any invite arrives; register as
            // soon as Steam is up (Callback.Create itself is safe pre-init, but be conservative).
            if (!callbacksReady && SteamManager.Initialized)
            {
                callbacksReady = true;
                lobbyCreated = CallResult<LobbyCreated_t>.Create(HandleLobbyCreated);
                joinRequested = Callback<GameLobbyJoinRequested_t>.Create(HandleJoinRequested);
                lobbyEntered = Callback<LobbyEnter_t>.Create(HandleLobbyEntered);
                lobbyChatUpdate = Callback<LobbyChatUpdate_t>.Create(HandleLobbyChatUpdate);
            }

            // Accepting an invite while the game is NOT running makes Steam LAUNCH the game
            // with "+connect_lobby <id>" instead of firing GameLobbyJoinRequested — join it
            // ourselves once Steam is up.
            if (callbacksReady && !launchArgsChecked)
            {
                launchArgsChecked = true;
                string[] args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (args[i].Equals("+connect_lobby", StringComparison.OrdinalIgnoreCase)
                        && ulong.TryParse(args[i + 1], out ulong launchLobby))
                    {
                        MoonlightTogetherPlugin.Log.LogInfo(
                            $"[SteamLobby] Launched via invite - joining lobby {launchLobby}.");
                        joinedAsGuest = true;
                        SteamMatchmaking.JoinLobby(new CSteamID(launchLobby));
                        break;
                    }
                }
            }

            // The key is now just a shortcut for the Play Together menu (pause-menu button).
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.SteamGhostKey.Value))
            {
                ConnectPanel.Instance?.Toggle();
            }

            // Menu takeover: a session started while no save is loaded (launched via invite, or
            // accepted one from the main menu) — load the player's most recent save for them so
            // joining feels like joining, not like navigating their own save list.
            if (autoLoadPending && Time.time >= nextAutoLoadPoll)
            {
                nextAutoLoadPoll = Time.time + 0.5f;
                TryAutoLoadLastSave();
            }

            session?.Update();
        }

        /// <summary>Most recently played save (by meta timestamp — the list itself is unsorted).
        /// In DevMode a save pinned via DevGuestSave (name or guid) wins — two instances on one
        /// PC share the library, so "newest" would answer the same for both.</summary>
        internal static GameMetaPersistence FindNewestSave()
        {
            string pin = MoonlightTogetherPlugin.DevMode.Value ? MoonlightTogetherPlugin.DevGuestSave?.Value?.Trim() : null;

            GameMetaPersistence newest = null;
            foreach (GameMetaPersistence meta in PersistenceService.GameMetaPersistences)
            {
                if (meta == null) continue;
                if (!string.IsNullOrEmpty(pin)
                    && (string.Equals(meta.PlayerName, pin, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(meta.Guid.ToString(), pin, StringComparison.OrdinalIgnoreCase)))
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"[SteamLobby] DevGuestSave pin: using '{meta.PlayerName}' ({meta.Guid}).");
                    return meta;
                }
                // ISO-8601 "O" timestamps compare ordinally as chronologically.
                if (newest == null || string.CompareOrdinal(meta.TimeLastPlayed, newest.TimeLastPlayed) > 0)
                {
                    newest = meta;
                }
            }
            if (!string.IsNullOrEmpty(pin))
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[SteamLobby] DevGuestSave pin '{pin}' matched no save - falling back to newest.");
            }
            return newest;
        }

        private void TryAutoLoadLastSave()
        {
            if (GamePersistence.Instance != null) { autoLoadPending = false; return; } // already in-world
            var app = FindObjectOfType<AppStateMachine>();
            if (app == null || !(app.CurrentState is AppMenuStateMachine menu)) return;
            if (PersistenceService.GameMetaPersistences.Count == 0) return; // list still loading

            GameMetaPersistence newest = FindNewestSave();
            if (newest == null) return;

            autoLoadPending = false;
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[SteamLobby] Joining session - auto-loading your last save ('{newest.PlayerName}').");
            menu.LoadGame(newest.Guid);
        }

        private void Host()
        {
            if (!SteamManager.Initialized)
            {
                MoonlightTogetherPlugin.Log.LogWarning("[SteamLobby] Steam not initialized.");
                return;
            }
            MoonlightTogetherPlugin.Log.LogInfo(
                $"[SteamLobby] Hosting as '{SteamFriends.GetPersonaName()}' ({SteamUser.GetSteamID().m_SteamID}) - " +
                "give that number to your friend for their FriendSteamId cfg entry. Creating lobby...");
            lobbyCreated.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 4));
        }

        private void HandleLobbyCreated(LobbyCreated_t result, bool ioFailure)
        {
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                MoonlightTogetherPlugin.Log.LogWarning($"[SteamLobby] Lobby creation failed ({result.m_eResult}).");
                return;
            }
            lobby = new CSteamID(result.m_ulSteamIDLobby);
            SteamMatchmaking.SetLobbyJoinable(lobby, true);
            MoonlightTogetherPlugin.Log.LogInfo($"[SteamLobby] Lobby {lobby} created - pick a friend to invite.");

            // Overlay-free fallback: the overlay frequently fails to hook a BepInEx game, and
            // ActivateGameOverlayInviteDialog silently no-ops without it. A direct lobby invite
            // goes through the Steam CLIENT instead - the friend gets a normal Steam
            // notification and accepting it fires GameLobbyJoinRequested in their game.
            string friendCfg = MoonlightTogetherPlugin.FriendSteamId.Value?.Trim();
            if (!string.IsNullOrEmpty(friendCfg))
            {
                if (ulong.TryParse(friendCfg, out ulong friendId))
                {
                    var friend = new CSteamID(friendId);
                    bool sent = SteamMatchmaking.InviteUserToLobby(lobby, friend);
                    MoonlightTogetherPlugin.Log.LogInfo(
                        $"[SteamLobby] Direct invite to '{SteamFriends.GetFriendPersonaName(friend)}' ({friendId}): {(sent ? "sent" : "FAILED")}.");
                }
                else
                {
                    MoonlightTogetherPlugin.Log.LogWarning(
                        $"[SteamLobby] FriendSteamId '{friendCfg}' is not a valid SteamID64 - no direct invite sent.");
                }
            }
        }

        private void HandleJoinRequested(GameLobbyJoinRequested_t request)
        {
            MoonlightTogetherPlugin.Log.LogInfo($"[SteamLobby] Invite accepted from {request.m_steamIDFriend} - joining lobby...");
            joinedAsGuest = true;
            SteamMatchmaking.JoinLobby(request.m_steamIDLobby);
        }

        private void HandleLobbyEntered(LobbyEnter_t entered)
        {
            lobby = new CSteamID(entered.m_ulSteamIDLobby);
            // Joiner side: the host is already in the lobby — start the session with the first
            // member that isn't us. (Host side starts via LobbyChatUpdate when the friend enters.)
            CSteamID me = SteamUser.GetSteamID();
            int members = SteamMatchmaking.GetNumLobbyMembers(lobby);
            for (int i = 0; i < members; i++)
            {
                CSteamID member = SteamMatchmaking.GetLobbyMemberByIndex(lobby, i);
                if (member != me)
                {
                    StartSession(member);
                    return;
                }
            }
            MoonlightTogetherPlugin.Log.LogInfo("[SteamLobby] Lobby entered - waiting for a friend to join.");
        }

        private void HandleLobbyChatUpdate(LobbyChatUpdate_t update)
        {
            const uint entered = 1; // k_EChatMemberStateChangeEntered
            if (new CSteamID(update.m_ulSteamIDLobby) != lobby) return;

            var who = new CSteamID(update.m_ulSteamIDUserChanged);
            if ((update.m_rgfChatMemberStateChange & entered) != 0 && session == null && who != SteamUser.GetSteamID())
            {
                StartSession(who);
            }
            else if ((update.m_rgfChatMemberStateChange & entered) == 0 && who == sessionPeer)
            {
                MoonlightTogetherPlugin.Log.LogInfo("[SteamLobby] Peer left - session over.");
                Leave(); // full teardown to Idle, including our own lobby membership
            }
        }

        private void StartSession(CSteamID peer)
        {
            sessionPeer = peer;
            ConnectPanel.Instance?.HideAfterJoin();
            session = new GhostSession(new SteamTransport(peer), "[SteamGhost]");
            if (GamePersistence.Instance == null)
            {
                // Seamless join: with auto-visit on, skip loading the guest's own world — their
                // look is read straight from their save FILE and they travel directly.
                if (joinedAsGuest && MoonlightTogetherPlugin.AutoVisitHost.Value) WorldVisit.QueueSeamlessJoin();
                else autoLoadPending = true; // menu takeover into their own save (ghost mode)
            }
            else if (joinedAsGuest)
            {
                WorldVisit.QueueAutoVisit(); // already in-world: classic travel via live capture
            }
        }

        private void Leave()
        {
            autoLoadPending = false;
            joinedAsGuest = false;
            ConnectPanel.Instance?.HideAfterJoin();
            session?.Dispose();
            session = null;
            sessionPeer = CSteamID.Nil;
            if (lobby != CSteamID.Nil)
            {
                SteamMatchmaking.LeaveLobby(lobby);
                lobby = CSteamID.Nil;
            }
            MoonlightTogetherPlugin.Log.LogInfo("[SteamLobby] Left the session.");
        }

        private void OnDestroy() => session?.Dispose();
    }
}
