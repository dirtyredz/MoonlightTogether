using System;
using System.Runtime.InteropServices;
using Steamworks;

namespace MoonlightTogether
{
    /// <summary>
    /// ITransport over SteamNetworkingMessages: sessionless P2P keyed by SteamID, NAT traversal
    /// via Valve's SDR relay, per-message reliability. The game's SteamManager has already run
    /// SteamAPI.Init and pumps callbacks every frame — never call Init here (docs/GOTCHAS.md).
    /// Trust model: sessions and messages are accepted ONLY from the expected peer.
    /// </summary>
    internal sealed class SteamTransport : ITransport
    {
        private const int Channel = 0;
        // Derived from the protocol so the two sides of the seam can never disagree — an
        // independent 8KB cap here silently dropped every 32KB world chunk (review finding).
        private const int MaxMessageBytes = Protocol.WorldChunkSize + 512;

        private SteamNetworkingIdentity peer;
        private readonly CSteamID peerId;
        private readonly Callback<SteamNetworkingMessagesSessionRequest_t> sessionRequest;
        private readonly IntPtr[] receiveBuffer = new IntPtr[32];

        public event Action<byte[]> OnMessage;

        public SteamTransport(CSteamID peerSteamId)
        {
            peerId = peerSteamId;
            peer = default;
            peer.SetSteamID(peerSteamId);
            SteamNetworkingUtils.InitRelayNetworkAccess();
            sessionRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(request =>
            {
                if (request.m_identityRemote.GetSteamID() == peerId)
                {
                    SteamNetworkingIdentity remote = request.m_identityRemote;
                    SteamNetworkingMessages.AcceptSessionWithUser(ref remote);
                    MoonlightTogetherPlugin.Log.LogInfo($"[SteamTransport] Accepted session from {peerId}.");
                }
            });
        }

        private float nextSendFailLog;

        public bool Send(byte[] data, bool reliable)
        {
            GCHandle pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                EResult result = SteamNetworkingMessages.SendMessageToUser(ref peer, pinned.AddrOfPinnedObject(), (uint)data.Length,
                    reliable ? Constants.k_nSteamNetworkingSend_Reliable
                             : Constants.k_nSteamNetworkingSend_UnreliableNoDelay,
                    Channel);
                if (result == EResult.k_EResultOK) return true;

                // Backpressure, not failure: a full send buffer (LimitExceeded) means "hold
                // and retry" — dropping reliable chunks here is what stalled the first Steam
                // world transfer at 25 chunks.
                if (UnityEngine.Time.unscaledTime >= nextSendFailLog)
                {
                    nextSendFailLog = UnityEngine.Time.unscaledTime + 2f;
                    MoonlightTogetherPlugin.Log.LogInfo($"[SteamTransport] Send deferred ({result}) - backpressure.");
                }
                return false;
            }
            finally
            {
                pinned.Free();
            }
        }

        public void Poll()
        {
            int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(Channel, receiveBuffer, receiveBuffer.Length);
            for (int i = 0; i < count; i++)
            {
                SteamNetworkingMessage_t message = SteamNetworkingMessage_t.FromIntPtr(receiveBuffer[i]);
                if (message.m_identityPeer.GetSteamID() == peerId
                    && message.m_cbSize > 0 && message.m_cbSize <= MaxMessageBytes)
                {
                    byte[] data = new byte[message.m_cbSize];
                    Marshal.Copy(message.m_pData, data, 0, message.m_cbSize);
                    OnMessage?.Invoke(data);
                }
                SteamNetworkingMessage_t.Release(receiveBuffer[i]);
            }
        }

        public string Describe()
            => $"Steam P2P with {SteamFriends.GetFriendPersonaName(peerId)} ({peerId})";

        public void Dispose()
        {
            SteamNetworkingIdentity remote = peer;
            SteamNetworkingMessages.CloseSessionWithUser(ref remote);
            sessionRequest?.Dispose();
        }
    }
}
