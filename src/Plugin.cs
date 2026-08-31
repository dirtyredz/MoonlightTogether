using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Entry point: config binds, run-in-background, Harmony patches (save guard +
    /// diagnostics), and the component roster — Phase 0 smoke-test spikes, the LAN and Steam
    /// ghost sessions, and Phase 3 world visiting.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInProcess("Moonlight Peaks.exe")]
    public sealed class MoonlightTogetherPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.dirtyredz.moonlightpeaks.moonlighttogether";
        public const string PluginName = "Moonlight Together";
        public const string PluginVersion = ModBuildInfo.Version;

        internal static ManualLogSource Log;

        internal static ConfigEntry<KeyCode> GhostKey;
        internal static ConfigEntry<KeyCode> AppearanceKey;
        internal static ConfigEntry<KeyCode> LobbyProbeKey;
        internal static ConfigEntry<KeyCode> StateMirrorKey;
        internal static ConfigEntry<KeyCode> LanGhostKey;
        internal static ConfigEntry<KeyCode> SteamGhostKey;
        internal static ConfigEntry<KeyCode> VisitKey;
        internal static ConfigEntry<string> DisplayName;
        internal static ConfigEntry<string> FriendSteamId;
        internal static ConfigEntry<bool> AutoVisitHost;
        internal static ConfigEntry<string> FakeVersion;
        internal static ConfigEntry<string> VisitCleanupList;

        private void Awake()
        {
            Log = Logger;

            GhostKey = Config.Bind(
                "Spikes", "GhostKey", KeyCode.F6,
                "Toggle the offline ghost puppet (spike 0b): spawns a copy of your character walking a circle.");
            AppearanceKey = Config.Bind(
                "Spikes", "AppearanceKey", KeyCode.F7,
                "Toggle the mutated-look puppet (spike 0c): guid round-trip with one item swapped.");
            LobbyProbeKey = Config.Bind(
                "Spikes", "LobbyProbeKey", KeyCode.F8,
                "Run the Steam lobby probe (spike 0a): CreateLobby + rich presence, results in the log.");
            StateMirrorKey = Config.Bind(
                "Spikes", "StateMirrorKey", KeyCode.F9,
                "Toggle the delayed twin (spike 0d): replays your position/speed/state 0.5s late.");
            LanGhostKey = Config.Bind(
                "Spikes", "LanGhostKey", KeyCode.F10,
                "Toggle the LAN ghost session (spike 0e): two game instances on this PC see each other as ghosts over loopback.");
            SteamGhostKey = Config.Bind(
                "Session", "SteamGhostKey", KeyCode.F11,
                "Host a Steam ghost session: creates a friends-only lobby and opens the invite overlay. Press again to leave. Invited friends join automatically.");
            DisplayName = Config.Bind(
                "Session", "DisplayName", "Vampire",
                "Name shown on your ghost's nameplate in your friends' games.");
            AutoVisitHost = Config.Bind(
                "Session", "AutoVisitHost", true,
                "When you join a friend's session, automatically travel into their world (a visit copy). Off = classic ghost mode: each player stays in their own world.");
            FriendSteamId = Config.Bind(
                "Session", "FriendSteamId", "",
                "SteamID64 of the friend to auto-invite when you host (fallback for when the Steam overlay doesn't work). The host log prints each player's own ID when hosting.");
            VisitKey = Config.Bind(
                "Session", "VisitKey", KeyCode.F12,
                "Visit your friend's world (needs an active ghost session): their world is copied over, you exit to menu, and load in as yourself. Nothing you do there persists.");
            FakeVersion = Config.Bind(
                "Debug", "FakeVersion", "",
                "Debug only: pretend to be this mod version in the handshake (empty = real). Set in ONE instance to test the mismatch refusal.");
            VisitCleanupList = Config.Bind(
                "Debug", "VisitCleanupList", "",
                "Internal: borrowed visit save slots pending deletion at startup. Managed by the mod.");

            // Multiplayer must keep simulating when the window loses focus — a throttled
            // background instance both renders its ghost at a crawl and starves the peer of
            // presence packets (the source of the "spazzing half-walk" in two-instance tests).
            Application.runInBackground = true;

            var host = new GameObject("MoonlightTogetherSpikes");
            DontDestroyOnLoad(host);
            host.AddComponent<GhostSpike>();
            host.AddComponent<AppearanceSpike>();
            host.AddComponent<LobbyProbe>();
            host.AddComponent<StateMirrorSpike>();
            host.AddComponent<LanGhostSpike>();
            host.AddComponent<SteamLobby>();
            host.AddComponent<ConnectPanel>();
            host.AddComponent<SessionHud>();
            host.AddComponent<WorldVisit>();

            var harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(VisitGuard));
            harmony.PatchAll(typeof(VisitDiagnostics));
            harmony.PatchAll(typeof(PauseMenuButton));

            Log.LogInfo($"{PluginName} {PluginVersion} loaded. Keys - ghost: {GhostKey.Value}, appearance: {AppearanceKey.Value}, " +
                $"lobby probe: {LobbyProbeKey.Value}, state mirror: {StateMirrorKey.Value}, LAN ghost: {LanGhostKey.Value}, " +
                $"Steam session: {SteamGhostKey.Value}, visit: {VisitKey.Value}.");
        }
    }
}
