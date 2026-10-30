using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Uohd.Enclosures
{
    // Topology only: no column intervals, land, roofs, barriers or sky distance in this format.
    public static class EnclosureCodec
    {
        public const int MaxBytes = 16 * 1024 * 1024;
        public const int FormatVersion = 2;
        public static byte[] Encode(RoomTable table)
        {
            byte[] raw;
            using (var m = new MemoryStream())
            {
                var w = new Writer(m); w.Int(table.Map); w.Int(table.X); w.Int(table.Y); w.UInt(table.Revision); w.Byte(table.Dynamic ? 1 : 0);
                w.Int(table.Coverage.Length);
                foreach (var b in table.Coverage) { WriteBox(w, table, b, false); }
                w.Int(table.Rooms.Length);
                foreach (var r in table.Rooms)
                {
                    w.Short(r.Volume); w.Short(r.Wing); w.Byte((int)r.Type); w.Byte(r.Boundary ? 1 : 0); w.Int(r.Boxes.Length);
                    foreach (var b in r.Boxes) { WriteBox(w, table, b, true); }
                }
                if (m.Length > MaxBytes) { throw new InvalidDataException("Room table exceeds size limit."); }
                raw = m.ToArray();
            }
            using (var m = new MemoryStream())
            {
                var w = new Writer(m); w.Int(0x554F5242); w.Byte(FormatVersion); w.Int(raw.Length); w.UInt(Checksum(raw));
                using (var compressed = new DeflateStream(m, CompressionLevel.Optimal, true)) { compressed.Write(raw, 0, raw.Length); }
                if (m.Length>MaxBytes) { throw new InvalidDataException("Compressed room table exceeds size limit."); }
                return m.ToArray();
            }
        }
        private static void WriteBox(Writer w, RoomTable table, RoomBox b, bool height)
        {
            if (height && (b.Floor <= EnclosureConstants.Below || b.Cap >= EnclosureConstants.Sky || b.Cap-b.Floor < EnclosureConstants.RoomClearance)) { throw new InvalidDataException("Invalid room height range."); }
            bool fine = b.X0 % 22 != 0 || b.X1 % 22 != 0 || b.Y0 % 22 != 0 || b.Y1 % 22 != 0;
            w.Byte(fine ? 1 : 0);
            int[] values = { b.X0, b.Y0, b.X1, b.Y1 };
            for (int i = 0; i < 4; i++)
            {
                int tile = FloorTile(values[i]), delta = tile - (i % 2 == 0 ? table.X : table.Y);
                if (delta < short.MinValue || delta > short.MaxValue) { throw new InvalidDataException("Room box outside table coordinate range."); }
                w.Short(unchecked((ushort)(short)delta));
            }
            if (fine) { foreach (int value in values) { w.Byte(value - FloorTile(value) * 22); } }
            if (height) { w.Short(unchecked((ushort)(short)b.Floor)); w.Short(unchecked((ushort)(short)b.Cap)); }
        }
        private static int FloorTile(int fine) { return fine >= 0 ? fine / 22 : (fine + 1) / 22 - 1; }
        private static RoomBox ReadBox(Reader r, RoomTable table, bool height)
        {
            bool fine = r.Bool(); int[] v = new int[4];
            for (int i = 0; i < 4; i++) { v[i] = checked(((i % 2 == 0 ? table.X : table.Y) + unchecked((short)r.Short())) * 22); }
            if (fine) { for (int i = 0; i < 4; i++) { v[i] += r.Enum(21); } }
            int floor = height ? unchecked((short)r.Short()) : 0, cap = height ? unchecked((short)r.Short()) : 0;
            if (v[0] >= v[2] || v[1] >= v[3] || height && (floor == EnclosureConstants.Below || cap == EnclosureConstants.Sky || cap - floor < EnclosureConstants.RoomClearance))
            { throw new InvalidDataException("Invalid room box."); }
            return new RoomBox { X0 = v[0], Y0 = v[1], X1 = v[2], Y1 = v[3], Floor = floor, Cap = cap };
        }
        public static RoomTable Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 13 || bytes.Length > MaxBytes) { throw new InvalidDataException("Invalid room archive size."); }
            byte[] raw;
            using (var m = new MemoryStream(bytes, false))
            {
                var r = new Reader(m);
                if (r.Int() != 0x554F5242 || r.Byte() != FormatVersion) { throw new InvalidDataException("Unsupported room archive format."); }
                int length = r.Int(); uint hash = r.UInt();
                if (length < 25 || length > MaxBytes) { throw new InvalidDataException("Invalid expanded room table size."); }
                raw = new byte[length];
                using (var compressed = new DeflateStream(m, CompressionMode.Decompress, true))
                {
                    int position = 0, read;
                    while (position < length && (read = compressed.Read(raw, position, length - position)) > 0) { position += read; }
                    if (position != length || compressed.ReadByte() != -1) { throw new InvalidDataException("Invalid expanded room table length."); }
                }
                if (Checksum(raw) != hash) { throw new InvalidDataException("Room table checksum mismatch."); }
            }
            using (var m = new MemoryStream(raw, false))
            {
                var r = new Reader(m); var table = new RoomTable { Map = r.Int(), X = r.Int(), Y = r.Int(), Revision = r.UInt(), Dynamic = r.Bool() };
                if (Math.Abs((long)table.X) > 1000000 || Math.Abs((long)table.Y) > 1000000) { throw new InvalidDataException("Invalid table origin."); }
                table.Coverage = new RoomBox[r.Count(1000000)];
                for (int i = 0; i < table.Coverage.Length; i++) { table.Coverage[i] = ReadBox(r, table, false); }
                table.Rooms = new RoomRecord[r.Count(65535)]; var identities = new HashSet<uint>();
                for (int i = 0; i < table.Rooms.Length; i++)
                {
                    var room = new RoomRecord { Volume = r.Short(), Wing = r.Short(), Type = (VolumeType)r.Enum(4), Boundary = r.Bool() };
                    if (room.Volume == 0 || room.Wing == 0 || room.Type == VolumeType.Outdoor || !identities.Add((uint)room.Volume << 16 | room.Wing)) { throw new InvalidDataException("Invalid room identity."); }
                    room.Boxes = new RoomBox[r.Count(1000000)]; if (room.Boxes.Length == 0) { throw new InvalidDataException("Empty room."); }
                    for (int j = 0; j < room.Boxes.Length; j++) { room.Boxes[j] = ReadBox(r, table, true); }
                    table.Rooms[i] = room;
                }
                if (m.Position != m.Length) { throw new InvalidDataException("Trailing room table bytes."); }
                return table;
            }
        }
        public static uint Checksum(byte[] bytes)
        { uint h = 2166136261; foreach (byte b in bytes) { h = unchecked((h ^ b) * 16777619); } return h; }
        internal sealed class Writer
        {
            private readonly Stream _s; public Writer(Stream s) { _s = s; }
            public void Byte(int n) { _s.WriteByte((byte)n); }
            public void Short(ushort n) { Byte(n >> 8); Byte(n); }
            public void Int(int n) { UInt(unchecked((uint)n)); }
            public void UInt(uint n) { for (int s = 24; s >= 0; s -= 8) { Byte((int)(n >> s)); } }
            public void ULong(ulong n) { UInt((uint)(n >> 32)); UInt((uint)n); }
        }
        internal sealed class Reader
        {
            private readonly Stream _s; public Reader(Stream s) { _s = s; }
            public int Byte() { int b = _s.ReadByte(); if (b < 0) { throw new EndOfStreamException(); } return b; }
            public int Enum(int max) { int n = Byte(); if (n > max) { throw new InvalidDataException("Invalid enum."); } return n; }
            public bool Bool() { return Enum(1) != 0; }
            public ushort Short() { return (ushort)(Byte() << 8 | Byte()); }
            public uint UInt() { return (uint)Byte() << 24 | (uint)Byte() << 16 | (uint)Byte() << 8 | (uint)Byte(); }
            public int Int() { return unchecked((int)UInt()); }
            public ulong ULong() { return (ulong)UInt() << 32 | UInt(); }
            public int Count(int max) { int n = Int(); if (n < 0 || n > max || n > _s.Length - _s.Position) { throw new InvalidDataException("Invalid count."); } return n; }
            public int Height() { int z = Int(); if (z < EnclosureConstants.Below || z > EnclosureConstants.Sky) { throw new InvalidDataException("Height outside format range."); } return z; }
        }
    }

 }
