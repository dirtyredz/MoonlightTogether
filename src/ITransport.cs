using System;

namespace MoonlightTogether
{
    /// <summary>
    /// The transport seam (PLAN.md decision 2): everything above this line is
    /// transport-agnostic; below it live LanTransport (dev, loopback) and later
    /// SteamTransport (SteamNetworkingMessages). No Steamworks call may exist outside
    /// the Steam implementation (CLAUDE.md rule).
    ///
    /// Single-peer for the spike; Phase 1 grows a PeerId. Poll() pumps receives on the
    /// main thread — the same shape SteamNetworkingMessages.ReceiveMessagesOnChannel needs,
    /// so the Steam implementation slots in without touching callers.
    /// </summary>
    internal interface ITransport : IDisposable
    {
        /// <summary>Fired from within Poll(), on the main thread, once per received datagram.</summary>
        event Action<byte[]> OnMessage;

        void Send(byte[] data);

        /// <summary>Drain pending receives; call once per frame.</summary>
        void Poll();

        string Describe();
    }
}
