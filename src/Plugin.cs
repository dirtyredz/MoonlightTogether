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
        internal static ConfigEntry<bool> DevMode;
        internal static ConfigEntry<string> DevGuestSave;
        internal static ConfigEntry<string> FakeVersion;
        internal static ConfigEntry<string> VisitCleanupList;
        internal static ConfigEntry<string> GuestBoxItem;

        private void Awake()
        {
            Log = Logger;

            DevMode = Config.Bind(
                "Debug", "DevMode", false,
                "Enable the developer smoke-test hotkeys (offline puppets, LAN loopback session, probes). Regular play never needs these.");

            if (DevMode.Value)
            {
                DevGuestSave = Config.Bind(
                    "Debug", "DevGuestSave", "",
                    "DevMode: pin which save seamless-join/auto-load uses on THIS instance (character name or save guid). Needed for two-instance testing on one PC, where both instances share the save library.");
                GhostKey = Config.Bind(
                    "Spikes", "GhostKey", KeyCode.F6,
                    "DevMode: toggle the offline ghost puppet (spike 0b).");
                AppearanceKey = Config.Bind(
                    "Spikes", "AppearanceKey", KeyCode.F7,
                    "DevMode: toggle the mutated-look puppet (spike 0c).");
                LobbyProbeKey = Config.Bind(
                    "Spikes", "LobbyProbeKey", KeyCode.F8,
                    "DevMode: run the Steam lobby probe (spike 0a).");
                StateMirrorKey = Config.Bind(
                    "Spikes", "StateMirrorKey", KeyCode.F9,
                    "DevMode: toggle the delayed twin (spike 0d).");
                LanGhostKey = Config.Bind(
                    "Spikes", "LanGhostKey", KeyCode.F10,
                    "DevMode: toggle the LAN loopback ghost session (two instances on one PC).");
            }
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
            GuestBoxItem = Config.Bind(
                "General", "GuestBoxItem", "",
                "Exact item asset name to use for guest satchels (empty = auto-pick the plainest chest; the log lists all candidates).");
            VisitCleanupList = Config.Bind(
                "Debug", "VisitCleanupList", "",
                "Internal: borrowed visit save slots pending deletion at startup. Managed by the mod.");

            // Multiplayer must keep simulating when the window loses focus — a throttled
            // background instance both renders its ghost at a crawl and starves the peer of
            // presence packets (the source of the "spazzing half-walk" in two-instance tests).
            Application.runInBackground = true;

            var host = new GameObject("MoonlightTogetherSpikes");
            DontDestroyOnLoad(host);
            host.AddComponent<SteamLobby>();
            host.AddComponent<ConnectPanel>();
            host.AddComponent<SessionHud>();
            host.AddComponent<WorldVisit>();
            host.AddComponent<WorldHeartbeat>();
            host.AddComponent<SleepShow>();
            host.AddComponent<WorldActionSync>();
            host.AddComponent<CreatureSync>();
            host.AddComponent<PickupSync>();
            host.AddComponent<ChestSync>();
            host.AddComponent<GuestBox>();
            if (DevMode.Value)
            {
                host.AddComponent<GhostSpike>();
                host.AddComponent<AppearanceSpike>();
                host.AddComponent<LobbyProbe>();
                host.AddComponent<StateMirrorSpike>();
                host.AddComponent<LanGhostSpike>();
            }

            var harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(VisitGuard));
            harmony.PatchAll(typeof(BorrowedWorldLoader));
            harmony.PatchAll(typeof(DayRolloverGuard));
            harmony.PatchAll(typeof(WaterCapturePatch));
            harmony.PatchAll(typeof(HarvestCapturePatch));
            harmony.PatchAll(typeof(PickupSuppressorPatch));
            harmony.PatchAll(typeof(CaptureHuntDiagnostics));
            harmony.PatchAll(typeof(HitCapturePatch));
            harmony.PatchAll(typeof(ToolSwingCapture));
            harmony.PatchAll(typeof(PickupCapturePatch));
            harmony.PatchAll(typeof(GuestBoxLockPatch));
            harmony.PatchAll(typeof(VisitDiagnostics));
            harmony.PatchAll(typeof(PauseMenuButton));

            Log.LogInfo($"{PluginName} {PluginVersion} loaded. Play Together: pause-menu button or {SteamGhostKey.Value}; " +
                $"visit/go-home: {VisitKey.Value}." +
                (DevMode.Value ? $" DevMode keys - ghost: {GhostKey.Value}, appearance: {AppearanceKey.Value}, " +
                    $"probe: {LobbyProbeKey.Value}, mirror: {StateMirrorKey.Value}, LAN: {LanGhostKey.Value}." : ""));
        }
    }
}
