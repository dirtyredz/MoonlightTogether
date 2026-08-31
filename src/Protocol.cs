using System;
using System.IO;
using UnityEngine;

namespace MoonlightTogether
{
    /// <summary>
    /// Wire protocol v1 — mod-owned, never the game's serializer (PLAN.md decision 3).
    /// Every packet: magic 'MT' (2) | protocol version (1) | message type (1) | payload.
    /// Little-endian binary for the presence stream; unknown versions/types are dropped.
    /// Spike scope: no room guids yet — Phase 1 adds room gating to Presence.
    /// </summary>
    internal static class Protocol
    {
        public const byte Version = 1;
        private const byte Magic0 = (byte)'M';
        private const byte Magic1 = (byte)'T';

        public enum MsgType : byte
        {
            Presence = 1,    // pos, yaw, speed, state flags — unreliable, ~20Hz
            ActionEvent = 2, // one-shot animation trigger (harvest, ...) — fired on transitions
        }

        [Flags]
        public enum StateFlags : byte
        {
            None = 0,
            Sitting = 1 << 0,
            Fishing = 1 << 1,
            BroomRiding = 1 << 2,
            Eating = 1 << 3,
        }

        public enum ActionId : byte
        {
            Harvest = 1,
        }

        public readonly struct Presence
        {
            public readonly Vector3 Pos;
            public readonly float Yaw;
            public readonly float Speed;
            public readonly StateFlags Flags;
            public Presence(Vector3 pos, float yaw, float speed, StateFlags flags)
            { Pos = pos; Yaw = yaw; Speed = speed; Flags = flags; }
        }

        public static byte[] EncodePresence(in Presence p)
        {
            using var ms = new MemoryStream(26);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.Presence);
            w.Write(p.Pos.x); w.Write(p.Pos.y); w.Write(p.Pos.z);
            w.Write(p.Yaw);
            w.Write(p.Speed);
            w.Write((byte)p.Flags);
            return ms.ToArray();
        }

        public static byte[] EncodeAction(ActionId action)
        {
            return new[] { Magic0, Magic1, Version, (byte)MsgType.ActionEvent, (byte)action };
        }

        /// <summary>Returns the message type, or null for anything malformed/foreign/wrong-version.</summary>
        public static MsgType? Classify(byte[] data)
        {
            if (data == null || data.Length < 5) return null;
            if (data[0] != Magic0 || data[1] != Magic1 || data[2] != Version) return null;
            return (MsgType)data[3];
        }

        public static bool TryDecodePresence(byte[] data, out Presence p)
        {
            p = default;
            if (Classify(data) != MsgType.Presence || data.Length < 4 + 21) return false;
            using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
            var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            p = new Presence(pos, r.ReadSingle(), r.ReadSingle(), (StateFlags)r.ReadByte());
            return true;
        }

        public static bool TryDecodeAction(byte[] data, out ActionId action)
        {
            action = default;
            if (Classify(data) != MsgType.ActionEvent || data.Length < 5) return false;
            action = (ActionId)data[4];
            return true;
        }

        private static void WriteHeader(BinaryWriter w, MsgType type)
        {
            w.Write(Magic0); w.Write(Magic1); w.Write(Version); w.Write((byte)type);
        }
    }
}
