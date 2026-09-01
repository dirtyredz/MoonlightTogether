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
    ///
    /// Windows UDP trap: a send to a port nobody has bound yet queues a ConnectionReset error
    /// on OUR socket (ICMP port unreachable), and those queued errors wedge the receive path —
    /// exactly what start/stop toggling between two instances produces. SIO_UDP_CONNRESET
    /// disables that behavior; the poll loop also survives individual bad receives.
    /// </summary>
    internal sealed class LanTransport : ITransport
    {
        private const int PortA = 24801;
        private const int PortB = 24802;
        private const int SioUdpConnReset = -1744830452; // SIO_UDP_CONNRESET

        private readonly UdpClient udp;
        private readonly IPEndPoint remote;
        private readonly int localPort;
        private int sent;
        private int received;

        public event Action<byte[]> OnMessage;

        /// <summary>True when this instance found port A taken and joined as the second party —
        /// the LAN stand-in for "accepted an invite" (lets seamless join be tested locally).</summary>
        internal bool JoinedExisting => localPort == PortB;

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
            try
            {
                udp.Client.IOControl(SioUdpConnReset, new byte[] { 0 }, null);
            }
            catch (Exception)
            {
                // Non-Windows or restricted socket: live with reset errors; Poll survives them.
            }
            // World-snapshot bursts (dozens of 32KB chunks) overflow the ~64KB default buffers
            // and drop chunks mid-transfer — size for the whole burst.
            udp.Client.ReceiveBufferSize = 4 * 1024 * 1024;
            udp.Client.SendBufferSize = 4 * 1024 * 1024;
        }

        public bool Send(byte[] data, bool reliable)
        {
            // (reliability is moot on loopback UDP — loss is effectively zero)
            udp.Send(data, data.Length, remote);
            sent++;
            return true;
        }

        public void Poll()
        {
            for (int i = 0; i < 128 && udp.Available > 0; i++)
            {
                IPEndPoint from = null;
                byte[] data;
                try
                {
                    data = udp.Receive(ref from);
                }
                catch (SocketException)
                {
                    continue; // one stale reset error must not abandon the rest of the queue
                }
                if (from != null && IPAddress.IsLoopback(from.Address))
                {
                    received++;
                    OnMessage?.Invoke(data);
                }
            }
        }

        public string Describe()
            => $"LAN loopback, listening {localPort} -> sending {remote.Port} (sent {sent}, received {received})";

        public void Dispose() => udp?.Dispose();
    }
}
