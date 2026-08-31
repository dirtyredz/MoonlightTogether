using System;

namespace MoonlightTogether
{
    /// <summary>
    /// Menu-side load queries shared by the join flows (Steam and LAN): are we sitting at the
    /// main menu, and which save should a joining player be loaded into. Kept out of
    /// SpikeUtil (world-space spike helpers) and out of any one driver — SteamLobby used to
    /// own FindNewestSave, forcing the LAN flow through a Steam-named class.
    /// </summary>
    internal static class MenuLoad
    {
        /// <summary>True iff the app is sitting at the main menu ("how do we know we're at the
        /// menu" lives here — three components poll for it).</summary>
        internal static bool TryGetMainMenu(out AppMenuStateMachine menu)
        {
            menu = null;
            var app = UnityEngine.Object.FindObjectOfType<AppStateMachine>();
            if (app != null && app.CurrentState is AppMenuStateMachine m) menu = m;
            return menu != null;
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
                    MoonlightTogetherPlugin.Log.LogInfo($"[Session] DevGuestSave pin: using '{meta.PlayerName}' ({meta.Guid}).");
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
                MoonlightTogetherPlugin.Log.LogWarning($"[Session] DevGuestSave pin '{pin}' matched no save - falling back to newest.");
            }
            return newest;
        }
    }
}
