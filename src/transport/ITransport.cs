using System;

namespace MoonlightTogether
{
    /// <summary>
    /// The transport seam (PLAN.md decision 2): everything above this line is
    /// transport-agnostic; below it live LanTransport (dev, loopback) and SteamTransport
    /// (SteamNetworkingMessages). No TRANSPORT-level Steamworks outside the Steam
    /// implementation; lobby/social Steamworks lives only in the Steam-family files and
    /// DevMode spikes (the full contract is CLAUDE.md's seam rule).
    ///
    /// Single-peer for now; Phase 1 multi-peer grows a PeerId. Poll() pumps receives on the
    /// main thread — the shape SteamNetworkingMessages.ReceiveMessagesOnChannel needs.
    /// </summary>
    internal interface ITransport : IDisposable
    {
        /// <summary>Fired from within Poll(), on the main thread, once per received datagram.</summary>
        event Action<byte[]> OnMessage;

        /// <summary>reliable: delivery-guaranteed control data (appearance, actions);
        /// unreliable: the presence stream, where a lost packet is superseded anyway.
        /// Returns false when the transport could not accept the message right now (send
        /// buffer full) — callers streaming bulk data must hold and retry, not drop.</summary>
        bool Send(byte[] data, bool reliable);

        /// <summary>Drain pending receives; call once per frame.</summary>
        void Poll();

        string Describe();
    }
}
