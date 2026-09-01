using System;
using System.Collections.Generic;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Chunked world-snapshot transfer over the session transport: paced, backpressure-aware
    /// sending (Steam's send buffer rejects bursts — rejected reliable chunks must be retried,
    /// never dropped) and indexed reassembly with progress logging. Extracted from GhostSession
    /// per the structure review.
    /// </summary>
    internal sealed class WorldTransfer
    {
        private readonly Func<byte[], bool, bool> send; // (data, reliable) -> accepted
        private readonly string tag;

        private readonly Queue<byte[]> outgoing = new Queue<byte[]>();
        private byte[][] incoming;
        private int incomingTotalBytes;
        private int incomingReceived;
        private float nextProgressLog;

        /// <summary>The peer asked for our world (only raised post-handshake by the session).</summary>
        public event Action OnRequested;

        /// <summary>A complete snapshot arrived and reassembled.</summary>
        public event Action<byte[]> OnBlobReceived;

        internal WorldTransfer(Func<byte[], bool, bool> send, string tag)
        {
            this.send = send;
            this.tag = tag;
        }

        internal void SendBlob(byte[] blob)
        {
            ushort totalChunks = (ushort)((blob.Length + Protocol.WorldChunkSize - 1) / Protocol.WorldChunkSize);
            for (ushort i = 0; i < totalChunks; i++)
            {
                int offset = i * Protocol.WorldChunkSize;
                int length = Math.Min(Protocol.WorldChunkSize, blob.Length - offset);
                outgoing.Enqueue(Protocol.EncodeWorldChunk(blob.Length, totalChunks, i, blob, offset, length));
            }
            MoonlightTogetherPlugin.Log.LogInfo($"{tag} World snapshot queued: {blob.Length} bytes in {totalChunks} chunks.");
        }

        /// <summary>Per-frame: drain the send queue with backpressure, log receive progress.</summary>
        internal void Update()
        {
            for (int i = 0; i < 2 && outgoing.Count > 0; i++)
            {
                if (!send(outgoing.Peek(), true)) break; // transport full - retry next frame
                outgoing.Dequeue();
                if (outgoing.Count == 0)
                {
                    MoonlightTogetherPlugin.Log.LogInfo($"{tag} World snapshot fully sent.");
                }
            }

            if (incoming != null && Time.time >= nextProgressLog)
            {
                nextProgressLog = Time.time + 2f;
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} World transfer: {incomingReceived}/{incoming.Length} chunks...");
            }
        }

        /// <summary>Routes transfer messages; returns false for anything that isn't ours.</summary>
        internal bool TryHandle(byte[] data, bool handshakeOk)
        {
            if (Protocol.Classify(data) == Protocol.MsgType.WorldRequest)
            {
                if (outgoing.Count > 0)
                {
                    // The requester re-sends until chunks flow; don't restart a running transfer.
                    return true;
                }
                MoonlightTogetherPlugin.Log.LogInfo(
                    $"{tag} Peer requests our world (handshake OK: {handshakeOk}, handler attached: {OnRequested != null}).");
                if (handshakeOk) OnRequested?.Invoke(); // never ship a world to an unverified peer
                return true;
            }

            if (!Protocol.TryDecodeWorldChunk(data, out int totalBytes, out ushort totalChunks, out ushort index, out byte[] chunk))
            {
                return false;
            }
            if (!handshakeOk) return true;

            if (incoming == null || incoming.Length != totalChunks || incomingTotalBytes != totalBytes)
            {
                incoming = new byte[totalChunks][];
                incomingTotalBytes = totalBytes;
                incomingReceived = 0;
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} Receiving world snapshot: {totalBytes} bytes in {totalChunks} chunks...");
            }
            if (incoming[index] == null)
            {
                incoming[index] = chunk;
                incomingReceived++;
            }
            if (incomingReceived == totalChunks)
            {
                var blob = new byte[totalBytes];
                int at = 0;
                foreach (byte[] part in incoming)
                {
                    if (at + part.Length > totalBytes)
                    {
                        MoonlightTogetherPlugin.Log.LogWarning($"{tag} World snapshot chunks exceed declared size - discarded.");
                        incoming = null;
                        return true;
                    }
                    Array.Copy(part, 0, blob, at, part.Length);
                    at += part.Length;
                }
                incoming = null;
                MoonlightTogetherPlugin.Log.LogInfo($"{tag} World snapshot complete ({blob.Length} bytes).");
                OnBlobReceived?.Invoke(blob);
            }
            return true;
        }
    }
}
