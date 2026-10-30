using System;
using System.Collections.Generic;
using System.IO;

namespace Uohd.Enclosures
{
    public static class EnclosureWire
    {
        public const ushort Subcommand = 0x79;
        public const int Version = 2, FragmentBytes = 60000;
        public const int Subscribe = 0, Data = 1, Reset = 2, Unavailable = 3, Template = 4, Placement = 5;
        public static byte[] Control(int operation, ulong content)
        {
            using (var m = new MemoryStream())
            {
                var w = new EnclosureCodec.Writer(m); w.Byte(Version); w.Byte(operation); w.ULong(content);
                return Packet(m.ToArray());
            }
        }
        public static IEnumerable<byte[]> Encode(RoomTable chunk, int operation = Data)
        {
            byte[] bytes = EnclosureCodec.Encode(chunk); uint hash = EnclosureCodec.Checksum(bytes);
            for (int offset = 0; offset < bytes.Length; offset += FragmentBytes)
            {
                using (var m = new MemoryStream())
                {
                    var w = new EnclosureCodec.Writer(m); w.Byte(Version); w.Byte(operation);
                    w.Int(chunk.Map); w.Int(chunk.X); w.Int(chunk.Y); w.UInt(chunk.Revision);
                    w.Int(bytes.Length); w.Int(offset); w.UInt(hash);
                    m.Write(bytes, offset, Math.Min(FragmentBytes, bytes.Length - offset)); yield return Packet(m.ToArray());
                }
            }
        }
        public static byte[] Place(uint owner, uint revision, int map, int x, int y, int z, uint definition, int chunks)
        {
            using (var m = new MemoryStream())
            {
                var w = new EnclosureCodec.Writer(m); w.Byte(Version); w.Byte(Placement); w.UInt(owner); w.UInt(revision);
                w.Int(map); w.Int(x); w.Int(y); w.Int(z); w.UInt(definition); w.Int(chunks); return Packet(m.ToArray());
            }
        }
        private static byte[] Packet(byte[] body)
        {
            var result = new byte[body.Length + 5]; result[0] = 0xBF; result[1] = (byte)(result.Length >> 8); result[2] = (byte)result.Length;
            result[3] = (byte)(Subcommand >> 8); result[4] = (byte)Subcommand; Buffer.BlockCopy(body, 0, result, 5, body.Length); return result;
        }
        public static ulong ReadControl(byte[] body, int operation)
        {
            if (body == null || body.Length != 10 || body[0] != Version || body[1] != operation) { throw new InvalidDataException("Invalid enclosure control."); }
            using (var m = new MemoryStream(body, false)) { var r = new EnclosureCodec.Reader(m); r.Byte(); r.Byte(); return r.ULong(); }
        }
    }

    /// <summary>Bounded atomic chunk assembly. A partial or malformed revision never replaces the cache.</summary>
    public sealed class RoomReceiver
    {
        private sealed class Pending
        {
            public uint Revision, Hash;
            public byte[] Bytes;
            public int Offset;
        }
        private readonly Dictionary<ChunkKey, Pending> _pending = new Dictionary<ChunkKey, Pending>();
        public RoomTable Receive(byte[] body, int operation = EnclosureWire.Data)
        {
            if (body == null || body.Length < 31 || body.Length > EnclosureWire.FragmentBytes + 30) { throw new InvalidDataException("Invalid enclosure fragment size."); }
            using (var m = new MemoryStream(body, false))
            {
                var r = new EnclosureCodec.Reader(m);
                if (r.Byte() != EnclosureWire.Version || r.Byte() != operation) { throw new InvalidDataException("Unsupported enclosure packet."); }
                var key = new ChunkKey(r.Int(), r.Int(), r.Int()); uint revision = r.UInt();
                int total = r.Int(), offset = r.Int(); uint hash = r.UInt(); int length = body.Length - 30;
                if (total <= 0 || total > EnclosureCodec.MaxBytes || offset < 0 || offset > total - length || revision == 0) { throw new InvalidDataException("Invalid enclosure fragment range."); }
                Pending pending;
                if (!_pending.TryGetValue(key, out pending) || pending.Revision < revision)
                {
                    if (offset != 0) { throw new InvalidDataException("Missing first enclosure fragment."); }
                    if (_pending.Count >= 4) { _pending.Clear(); }
                    _pending[key] = pending = new Pending { Revision = revision, Hash = hash, Bytes = new byte[total] };
                }
                if (revision < pending.Revision) { return null; }
                if (pending.Offset != offset || pending.Hash != hash || pending.Bytes.Length != total) { _pending.Remove(key); throw new InvalidDataException("Inconsistent enclosure fragments."); }
                Buffer.BlockCopy(body, 30, pending.Bytes, offset, length); pending.Offset += length;
                if (pending.Offset != total) { return null; }
                _pending.Remove(key);
                if (EnclosureCodec.Checksum(pending.Bytes) != hash) { throw new InvalidDataException("Enclosure checksum mismatch."); }
                var chunk = EnclosureCodec.Decode(pending.Bytes);
                if (chunk.Map != key.Map || chunk.X != key.X || chunk.Y != key.Y || chunk.Revision != revision || !chunk.Dynamic) { throw new InvalidDataException("Enclosure envelope mismatch."); }
                return chunk;
            }
        }
        public void Clear() { _pending.Clear(); }
    }
}
