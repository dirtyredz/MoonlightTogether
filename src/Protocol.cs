using System;
using System.Collections.Generic;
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
            Presence = 1,    // pos, yaw, speed, state flags, room identity — unreliable, ~20Hz
            ActionEvent = 2, // one-shot animation trigger (harvest, ...) — fired on transitions
            Appearance = 3,  // display name + body-view guid + customization item guids — periodic
            HeldItem = 4,    // grabbed-item guid (empty = hands free) — on change + periodic
            Hello = 5,       // mod + game version handshake — repeated until acknowledged-by-behavior
            WorldRequest = 6, // "send me your world" — visiting (Phase 3)
            WorldChunk = 7,   // one 32KB slice of the serialized world snapshot
            Heartbeat = 8,    // clock/day/weather of the sender's OWN world — periodic (Phase 4)
            WorldAction = 9,  // "I did VERB to grid object X in room R" — mirrored on the peer (Phase 4)
            HostSleep = 10,   // host's end-of-day sequence just started — guest fades out with them
            CreatureState = 11, // batch of creature positions in the owner's current room — ~4Hz, unreliable
            PickupSpawn = 12,   // a ground item appeared (host-random produce/loot) — peer creates the twin
            GuestInventory = 13, // the visiting guest's full inventory snapshot — feeds the host-side satchel
        }

        public readonly struct InvEntry
        {
            public readonly SerializedGuid Item;
            public readonly byte Quality;
            public readonly int Amount;
            public InvEntry(SerializedGuid item, byte quality, int amount) { Item = item; Quality = quality; Amount = amount; }
        }

        public static byte[] EncodeGuestInventory(string guestName, List<InvEntry> entries)
        {
            using var ms = new MemoryStream(80 + entries.Count * 21);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.GuestInventory);
            WriteShortString(w, guestName);
            w.Write((byte)Math.Min(entries.Count, 255));
            for (int i = 0; i < entries.Count && i < 255; i++)
            {
                WriteGuid(w, entries[i].Item);
                w.Write(entries[i].Quality);
                w.Write(entries[i].Amount);
            }
            return ms.ToArray();
        }

        public static bool TryDecodeGuestInventory(byte[] data, out string guestName, out InvEntry[] entries)
        {
            guestName = null; entries = null;
            if (Classify(data) != MsgType.GuestInventory) return false;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
                guestName = ReadShortString(r);
                entries = new InvEntry[r.ReadByte()];
                for (int i = 0; i < entries.Length; i++)
                {
                    SerializedGuid item = ReadGuid(r);
                    byte quality = r.ReadByte();
                    entries[i] = new InvEntry(item, quality, r.ReadInt32());
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        public static byte[] EncodePickupSpawn(SerializedGuid room, SerializedGuid roomInstance,
            SerializedGuid pickupGuid, SerializedGuid itemGuid, int amount, byte quality, Vector3 pos)
        {
            using var ms = new MemoryStream(96);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.PickupSpawn);
            WriteGuid(w, room);
            WriteGuid(w, roomInstance);
            WriteGuid(w, pickupGuid);
            WriteGuid(w, itemGuid);
            w.Write(amount);
            w.Write(quality);
            w.Write(pos.x); w.Write(pos.y); w.Write(pos.z);
            return ms.ToArray();
        }

        public static bool TryDecodePickupSpawn(byte[] data, out SerializedGuid room, out SerializedGuid roomInstance,
            out SerializedGuid pickupGuid, out SerializedGuid itemGuid, out int amount, out byte quality, out Vector3 pos)
        {
            room = default; roomInstance = default; pickupGuid = default; itemGuid = default;
            amount = 0; quality = 0; pos = default;
            if (Classify(data) != MsgType.PickupSpawn || data.Length < 4 + 64 + 4 + 1 + 12) return false;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
                room = ReadGuid(r);
                roomInstance = ReadGuid(r);
                pickupGuid = ReadGuid(r);
                itemGuid = ReadGuid(r);
                amount = r.ReadInt32();
                quality = r.ReadByte();
                pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                return true;
            }
            catch (Exception) { return false; }
        }

        public readonly struct CreatureSnap
        {
            public readonly SerializedGuid Guid;
            public readonly Vector3 Pos;
            public readonly float Yaw;
            public CreatureSnap(SerializedGuid guid, Vector3 pos, float yaw) { Guid = guid; Pos = pos; Yaw = yaw; }
        }

        public static byte[] EncodeCreatureState(SerializedGuid room, SerializedGuid roomInstance, List<CreatureSnap> snaps)
        {
            using var ms = new MemoryStream(40 + snaps.Count * 32);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.CreatureState);
            WriteGuid(w, room);
            WriteGuid(w, roomInstance);
            w.Write((byte)Math.Min(snaps.Count, 255));
            for (int i = 0; i < snaps.Count && i < 255; i++)
            {
                WriteGuid(w, snaps[i].Guid);
                w.Write(snaps[i].Pos.x); w.Write(snaps[i].Pos.y); w.Write(snaps[i].Pos.z);
                w.Write(snaps[i].Yaw);
            }
            return ms.ToArray();
        }

        public static bool TryDecodeCreatureState(byte[] data, out SerializedGuid room, out SerializedGuid roomInstance,
                                                  out CreatureSnap[] snaps)
        {
            room = default; roomInstance = default; snaps = null;
            if (Classify(data) != MsgType.CreatureState || data.Length < 4 + 32 + 1) return false;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
                room = ReadGuid(r);
                roomInstance = ReadGuid(r);
                snaps = new CreatureSnap[r.ReadByte()];
                for (int i = 0; i < snaps.Length; i++)
                {
                    SerializedGuid guid = ReadGuid(r);
                    var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    snaps[i] = new CreatureSnap(guid, pos, r.ReadSingle());
                }
                return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>World-changing verbs mirrored between host and visiting guest.</summary>
        public enum WorldVerb : byte
        {
            Harvest = 1,   // a harvest completed (crop, forage, tree shake — guid = the grid object)
            Water = 2,     // plant crossed "watered today" (extra = water type asset guid)
            Destroy = 3,   // grid object destroyed (chop, shovel, scythe-clear — guid = the object)
            TreeShake = 4, // visual: the tree wobble + leaf particles (amount 1 = real shake w/ char anim, 0 = chop feedback)
            ScytheHit = 5, // one scythe hit on vegetation/grass (amount = damage) — stages + VFX replay
            Place = 6,     // grid object placed/created (extra = item asset, amount = x, aux = y, aux2 = rotation)
            ChestState = 7,// chest lid visual (amount 1 = opened, 0 = closed)
            ChopDamage = 8,// axe damage on a tree/stump (amount = delta) — peer runs its own fell on death
            PickupTaken = 9, // a ground item was collected (guid = pickup persistence) — peer despawns quietly
            ChestDelta = 10, // chest contents changed (extra = item, amount = ±count, aux = quality)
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
            ToolUse = 2, // swing/dig/pour — the ghost plays its HELD tool's own use-trigger
        }

        public readonly struct Presence
        {
            public readonly Vector3 Pos;
            public readonly float Yaw;
            public readonly float Speed;
            public readonly StateFlags Flags;
            public readonly SerializedGuid RoomGuid;
            public readonly SerializedGuid RoomInstanceGuid;
            public Presence(Vector3 pos, float yaw, float speed, StateFlags flags,
                            SerializedGuid roomGuid, SerializedGuid roomInstanceGuid)
            { Pos = pos; Yaw = yaw; Speed = speed; Flags = flags; RoomGuid = roomGuid; RoomInstanceGuid = roomInstanceGuid; }

            public bool SameRoomAs(in Presence other)
                => RoomGuid == other.RoomGuid && RoomInstanceGuid == other.RoomInstanceGuid;
        }

        public readonly struct Appearance
        {
            public readonly string Name;
            public readonly SerializedGuid BodyView;
            public readonly SerializedGuid[] Items;
            public Appearance(string name, SerializedGuid bodyView, SerializedGuid[] items)
            { Name = name; BodyView = bodyView; Items = items; }

            /// <summary>Stable key so a look change can trigger a ghost rebuild.</summary>
            public string LookKey => BodyView + "|" + string.Join<SerializedGuid>(",", Items);
        }

        public static byte[] EncodePresence(in Presence p)
        {
            using var ms = new MemoryStream(64);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.Presence);
            w.Write(p.Pos.x); w.Write(p.Pos.y); w.Write(p.Pos.z);
            w.Write(p.Yaw);
            w.Write(p.Speed);
            w.Write((byte)p.Flags);
            WriteGuid(w, p.RoomGuid);
            WriteGuid(w, p.RoomInstanceGuid);
            return ms.ToArray();
        }

        public static byte[] EncodeAppearance(in Appearance a)
        {
            using var ms = new MemoryStream(64 + a.Items.Length * 16);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.Appearance);
            byte[] name = System.Text.Encoding.UTF8.GetBytes(a.Name ?? "");
            w.Write((byte)Math.Min(name.Length, 64));
            w.Write(name, 0, Math.Min(name.Length, 64));
            WriteGuid(w, a.BodyView);
            w.Write((byte)Math.Min(a.Items.Length, 255));
            for (int i = 0; i < a.Items.Length && i < 255; i++) WriteGuid(w, a.Items[i]);
            return ms.ToArray();
        }

        public static bool TryDecodeAppearance(byte[] data, out Appearance a)
        {
            a = default;
            if (Classify(data) != MsgType.Appearance) return false;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
                string name = System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte()));
                SerializedGuid body = ReadGuid(r);
                var items = new SerializedGuid[r.ReadByte()];
                for (int i = 0; i < items.Length; i++) items[i] = ReadGuid(r);
                a = new Appearance(name, body, items);
                return true;
            }
            catch (Exception) { return false; } // malformed peer data is dropped, never thrown
        }

        public static byte[] EncodeAction(ActionId action)
        {
            return new[] { Magic0, Magic1, Version, (byte)MsgType.ActionEvent, (byte)action };
        }

        /// <summary>Returns the message type, or null for anything malformed/foreign/wrong-version.
        /// Minimum is the 4-byte header — WorldRequest legitimately has no payload (a 5-byte
        /// minimum here silently ate every visit request); per-type decoders enforce their own
        /// payload lengths.</summary>
        public static MsgType? Classify(byte[] data)
        {
            if (data == null || data.Length < 4) return null;
            if (data[0] != Magic0 || data[1] != Magic1 || data[2] != Version) return null;
            return (MsgType)data[3];
        }

        public static bool TryDecodePresence(byte[] data, out Presence p)
        {
            p = default;
            if (Classify(data) != MsgType.Presence || data.Length < 4 + 21 + 32) return false;
            using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
            var pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float yaw = r.ReadSingle();
            float speed = r.ReadSingle();
            var flags = (StateFlags)r.ReadByte();
            p = new Presence(pos, yaw, speed, flags, ReadGuid(r), ReadGuid(r));
            return true;
        }

        public static byte[] EncodeHello(string modVersion, string gameVersion)
        {
            using var ms = new MemoryStream(40);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.Hello);
            WriteShortString(w, modVersion);
            WriteShortString(w, gameVersion);
            return ms.ToArray();
        }

        public static bool TryDecodeHello(byte[] data, out string modVersion, out string gameVersion)
        {
            modVersion = gameVersion = null;
            if (Classify(data) != MsgType.Hello) return false;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
                modVersion = ReadShortString(r);
                gameVersion = ReadShortString(r);
                return true;
            }
            catch (Exception) { return false; }
        }

        private static void WriteShortString(BinaryWriter w, string s)
        {
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(s ?? "");
            w.Write((byte)Math.Min(bytes.Length, 64));
            w.Write(bytes, 0, Math.Min(bytes.Length, 64));
        }

        private static string ReadShortString(BinaryReader r)
            => System.Text.Encoding.UTF8.GetString(r.ReadBytes(r.ReadByte()));

        public const int WorldChunkSize = 32 * 1024; // fits a UDP datagram with headroom

        public static byte[] EncodeWorldRequest()
            => new[] { Magic0, Magic1, Version, (byte)MsgType.WorldRequest };

        public static byte[] EncodeHostSleep()
            => new[] { Magic0, Magic1, Version, (byte)MsgType.HostSleep };

        public static byte[] EncodeWorldChunk(int totalBytes, ushort totalChunks, ushort index, byte[] blob, int offset, int length)
        {
            using var ms = new MemoryStream(16 + length);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.WorldChunk);
            w.Write(totalBytes);
            w.Write(totalChunks);
            w.Write(index);
            w.Write((ushort)length);
            w.Write(blob, offset, length);
            return ms.ToArray();
        }

        public static bool TryDecodeWorldChunk(byte[] data, out int totalBytes, out ushort totalChunks, out ushort index, out byte[] chunk)
        {
            totalBytes = 0; totalChunks = 0; index = 0; chunk = null;
            if (Classify(data) != MsgType.WorldChunk) return false;
            try
            {
                using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
                totalBytes = r.ReadInt32();
                totalChunks = r.ReadUInt16();
                index = r.ReadUInt16();
                chunk = r.ReadBytes(r.ReadUInt16());
                return totalBytes > 0 && totalBytes <= 64 * 1024 * 1024 && index < totalChunks;
            }
            catch (Exception) { return false; }
        }

        public static byte[] EncodeHeldItem(SerializedGuid itemGuid)
        {
            using var ms = new MemoryStream(20);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.HeldItem);
            WriteGuid(w, itemGuid);
            return ms.ToArray();
        }

        public static bool TryDecodeHeldItem(byte[] data, out SerializedGuid itemGuid)
        {
            itemGuid = default;
            if (Classify(data) != MsgType.HeldItem || data.Length < 4 + 16) return false;
            using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
            itemGuid = ReadGuid(r);
            return true;
        }

        public static byte[] EncodeWorldAction(WorldVerb verb, SerializedGuid roomGuid, SerializedGuid roomInstanceGuid,
                                               SerializedGuid objectGuid, SerializedGuid extraGuid, int amount = 0, int aux = 0, int aux2 = 0)
        {
            using var ms = new MemoryStream(84);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.WorldAction);
            w.Write((byte)verb);
            WriteGuid(w, roomGuid);
            WriteGuid(w, roomInstanceGuid);
            WriteGuid(w, objectGuid);
            WriteGuid(w, extraGuid);
            w.Write(amount);
            w.Write(aux);
            w.Write(aux2);
            return ms.ToArray();
        }

        public static bool TryDecodeWorldAction(byte[] data, out WorldVerb verb, out SerializedGuid roomGuid,
                                                out SerializedGuid roomInstanceGuid, out SerializedGuid objectGuid,
                                                out SerializedGuid extraGuid, out int amount, out int aux, out int aux2)
        {
            verb = default; roomGuid = default; roomInstanceGuid = default; objectGuid = default; extraGuid = default; amount = 0; aux = 0; aux2 = 0;
            if (Classify(data) != MsgType.WorldAction || data.Length < 4 + 1 + 64 + 12) return false;
            using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
            verb = (WorldVerb)r.ReadByte();
            roomGuid = ReadGuid(r);
            roomInstanceGuid = ReadGuid(r);
            objectGuid = ReadGuid(r);
            extraGuid = ReadGuid(r);
            amount = r.ReadInt32();
            aux = r.ReadInt32();
            aux2 = r.ReadInt32();
            return true;
        }

        public static byte[] EncodeHeartbeat(float dayProgression, int totalDay, SerializedGuid weather)
        {
            using var ms = new MemoryStream(32);
            using var w = new BinaryWriter(ms);
            WriteHeader(w, MsgType.Heartbeat);
            w.Write(dayProgression);
            w.Write(totalDay);
            WriteGuid(w, weather);
            return ms.ToArray();
        }

        public static bool TryDecodeHeartbeat(byte[] data, out float dayProgression, out int totalDay, out SerializedGuid weather)
        {
            dayProgression = 0f; totalDay = 0; weather = default;
            if (Classify(data) != MsgType.Heartbeat || data.Length < 4 + 4 + 4 + 16) return false;
            using var r = new BinaryReader(new MemoryStream(data, 4, data.Length - 4));
            dayProgression = r.ReadSingle();
            totalDay = r.ReadInt32();
            weather = ReadGuid(r);
            return dayProgression >= 0f && dayProgression <= 1f;
        }

        private static void WriteGuid(BinaryWriter w, SerializedGuid guid)
            => w.Write(guid.ToGuid().ToByteArray()); // 16 bytes

        private static SerializedGuid ReadGuid(BinaryReader r)
            => SerializedGuid.FromString(new Guid(r.ReadBytes(16)).ToString());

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
