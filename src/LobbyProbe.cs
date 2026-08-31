using Steamworks;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Spike 0a (PLAN.md) — settles whether app 2209900's Steamworks configuration permits the
    /// lobby/invite flows, which is publisher-side and untestable except live. One key press:
    /// rich presence set + CreateLobby, results logged. The lobby is left again immediately —
    /// this probe never keeps state.
    ///
    /// Never calls <c>SteamAPI.Init()</c> — the game's SteamManager already did (a second call
    /// throws), and its Update pump runs our callbacks for free. See docs/GOTCHAS.md.
    /// </summary>
    internal sealed class LobbyProbe : MonoBehaviour
    {
        private CallResult<LobbyCreated_t> lobbyCreated;
        private Callback<GameLobbyJoinRequested_t> joinRequested;
        private bool probeRan;

        private void Update()
        {
            // UnityEngine.Input fully qualified: the game ships its own global `Input` class.
            if (UnityEngine.Input.GetKeyDown(MoonlightTogetherPlugin.LobbyProbeKey.Value)) RunProbe();
        }

        private void RunProbe()
        {
            var log = MoonlightTogetherPlugin.Log;

            if (!SteamManager.Initialized)
            {
                log.LogWarning("[LobbyProbe] SteamManager not initialized - is the game running under Steam?");
                return;
            }

            if (!probeRan)
            {
                probeRan = true;
                // Registered once, lazily: proves a mod Callback<T> coexists with the game's
                // handlers in the shared CallbackDispatcher.
                lobbyCreated = CallResult<LobbyCreated_t>.Create(HandleLobbyCreated);
                joinRequested = Callback<GameLobbyJoinRequested_t>.Create(cb =>
                    log.LogInfo($"[LobbyProbe] GameLobbyJoinRequested fired! lobby={cb.m_steamIDLobby} friend={cb.m_steamIDFriend} - overlay invites WORK."));
            }

            log.LogInfo($"[LobbyProbe] Running as '{SteamFriends.GetPersonaName()}' ({SteamUser.GetSteamID()}).");

            SteamNetworkingUtils.InitRelayNetworkAccess();
            log.LogInfo("[LobbyProbe] InitRelayNetworkAccess called (SDR warmup).");

            bool rp = SteamFriends.SetRichPresence("connect", "moonlight-together-probe");
            log.LogInfo($"[LobbyProbe] SetRichPresence(\"connect\", ...) returned {rp}.");

            SteamAPICall_t call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 4);
            lobbyCreated.Set(call);
            log.LogInfo("[LobbyProbe] CreateLobby(FriendsOnly, 4) requested, waiting for callback...");
        }

        private void HandleLobbyCreated(LobbyCreated_t cb, bool ioFailure)
        {
            var log = MoonlightTogetherPlugin.Log;
            if (ioFailure)
            {
                log.LogError("[LobbyProbe] CreateLobby IO failure (Steam not reachable).");
                return;
            }

            log.LogInfo($"[LobbyProbe] LobbyCreated: result={cb.m_eResult} lobby={cb.m_ulSteamIDLobby}");
            if (cb.m_eResult == EResult.k_EResultOK)
            {
                log.LogInfo("[LobbyProbe] VERDICT: lobby creation WORKS on this app id. Leaving the probe lobby again.");
                SteamMatchmaking.LeaveLobby(new CSteamID(cb.m_ulSteamIDLobby));
            }
            else
            {
                log.LogWarning("[LobbyProbe] VERDICT: lobby creation refused - fall back to the in-mod friend picker (PLAN.md decision 7).");
            }
            SteamFriends.ClearRichPresence();
        }
    }
}
