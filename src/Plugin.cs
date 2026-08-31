using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Phase 0 spike build — no networking, no gameplay features. Two hotkey experiments
    /// (PLAN.md spikes 0a + 0b): a ghost puppet of the local player, and a Steam lobby probe.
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
        internal static ConfigEntry<KeyCode> LobbyProbeKey;

        private void Awake()
        {
            Log = Logger;

            GhostKey = Config.Bind(
                "Spikes", "GhostKey", KeyCode.F6,
                "Toggle the offline ghost puppet (spike 0b): spawns a copy of your character walking a circle.");
            LobbyProbeKey = Config.Bind(
                "Spikes", "LobbyProbeKey", KeyCode.F8,
                "Run the Steam lobby probe (spike 0a): CreateLobby + rich presence, results in the log.");

            var host = new GameObject("MoonlightTogetherSpikes");
            DontDestroyOnLoad(host);
            host.AddComponent<GhostSpike>();
            host.AddComponent<LobbyProbe>();

            Log.LogInfo($"{PluginName} {PluginVersion} spike build loaded. Ghost: {GhostKey.Value}, lobby probe: {LobbyProbeKey.Value}.");
        }
    }
}
