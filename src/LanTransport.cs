using System;
using System.Net;
using System.Net.Sockets;

namespace MoonlightTogether
{
    /// <summary>
    /// Loopback UDP transport for solo development (two game instances on one PC — Steam P2P
    /// can't distinguish them because both share one SteamID, see docs/GOTCHAS.md).
    ///
    /// Auto-pairing: try to bind port A — first instance gets it and talks to port B; a second
    /// instance finds A taken, binds B, and talks to A. No configuration, no roles.
    /// </summary>
    internal sealed class LanTransport : ITransport
    {
        private const int PortA = 24801;
        private const int PortB = 24802;

        private readonly UdpClient udp;
        private readonly IPEndPoint remote;
        private readonly int localPort;

        public event Action<byte[]> OnMessage;

        public LanTransport()
        {
            try
            {
                udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, PortA));
                localPort = PortA;
                remote = new IPEndPoint(IPAddress.Loopback, PortB);
            }
            catch (SocketException)
            {
                udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, PortB));
                localPort = PortB;
                remote = new IPEndPoint(IPAddress.Loopback, PortA);
            }
        }

        public void Send(byte[] data, bool reliable) => udp.Send(data, data.Length, remote);
        // (reliability is moot on loopback UDP — loss is effectively zero)

        public void Poll()
        {
            while (udp.Available > 0)
            {
                IPEndPoint from = null;
                byte[] data;
                try { data = udp.Receive(ref from); }
                catch (SocketException) { return; } // ICMP port-unreachable from a missing peer

                // Loopback-only by construction, but check anyway - protocol handles the rest.
                if (from != null && IPAddress.IsLoopback(from.Address)) OnMessage?.Invoke(data);
            }
        }

        public string Describe() => $"LAN loopback, listening {localPort} -> sending {remote.Port}";

        public void Dispose() => udp?.Dispose();
    }
}
