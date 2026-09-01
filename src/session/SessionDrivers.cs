namespace MoonlightTogether
{
    /// <summary>
    /// The one place that knows every session driver (Steam lobby, DevMode LAN loopback).
    /// Callers needing "is any session live / stop whatever is live" go through here instead
    /// of poking the concrete singletons — three call sites used to hand-roll the combination
    /// differently, and one forgot the LAN driver entirely (it only worked because a LAN
    /// session also populates GhostSession.Active).
    /// </summary>
    internal static class SessionDrivers
    {
        internal static bool AnyActive =>
            GhostSession.Active != null
            || (SteamLobby.Instance != null && SteamLobby.Instance.IsActive)
            || (LanGhostSpike.Instance != null && LanGhostSpike.Instance.IsActive);

        /// <summary>Stop whichever driver is live (inactive ones are left untouched so their
        /// teardown paths don't log/no-op needlessly).</summary>
        internal static void StopAll()
        {
            if (SteamLobby.Instance != null && SteamLobby.Instance.IsActive) SteamLobby.Instance.StopSession();
            if (LanGhostSpike.Instance != null && LanGhostSpike.Instance.IsActive) LanGhostSpike.Instance.StopSession();
        }
    }
}
