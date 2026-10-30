using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Uohd.Enclosures
{
    // One indexed file per map. Tables remain independently compressed and loaded on demand.
    public sealed class MapArchive
    {
        public const string FileName = "topology.uoma";
        private const int Magic = 0x414D4F55, Version = 1, Limit = 1000000;
        private sealed class Entry { public int X,Y,Length; public long Offset; }
        private readonly string _path;
        private readonly Entry[] _tables;
        private readonly Dictionary<ChunkKey,int[]> _chunks = new Dictionary<ChunkKey,int[]>();
        public readonly int Map;
        public readonly ulong Content;
        public readonly string Contract;
        public MapArchive(string directory)
        {
            _path=Path.Combine(directory,FileName);
            using (var stream=File.OpenRead(_path))
            using (var r=new BinaryReader(stream,Encoding.UTF8))
            {
                if (r.ReadInt32()!=Magic || r.ReadInt32()!=Version) { throw new InvalidDataException("Unsupported map topology archive."); }
                Map=r.ReadInt32(); Content=r.ReadUInt64();
                int length=Count(r,1048576); var contract=r.ReadBytes(length);
                if (contract.Length!=length) { throw new EndOfStreamException(); }
                Contract=Encoding.UTF8.GetString(contract);
                _tables=new Entry[Count(r,(int)Math.Min(Limit,(stream.Length-stream.Position)/20))];
                var keys=new HashSet<ChunkKey>();
                for (int i=0;i<_tables.Length;i++)
                {
                    var e=new Entry { X=r.ReadInt32(),Y=r.ReadInt32(),Offset=r.ReadInt64(),Length=r.ReadInt32() };
                    if (e.Length<=0 || e.Length>EnclosureCodec.MaxBytes || e.Offset<0 || e.Offset>stream.Length-e.Length || !keys.Add(new ChunkKey(Map,e.X,e.Y))) { throw new InvalidDataException("Invalid topology table index."); }
                    _tables[i]=e;
                }
                int chunks=Count(r,(int)Math.Min(Limit,(stream.Length-stream.Position)/12));
                for (int i=0;i<chunks;i++)
                {
                    var key=new ChunkKey(Map,r.ReadInt32(),r.ReadInt32()); var ids=new int[Count(r,(int)Math.Min(_tables.Length,(stream.Length-stream.Position)/4))];
                    for (int j=0;j<ids.Length;j++) { ids[j]=r.ReadInt32(); if (ids[j]<0 || ids[j]>=_tables.Length) { throw new InvalidDataException("Invalid topology spatial index."); } }
                    if (_chunks.ContainsKey(key)) { throw new InvalidDataException("Duplicate topology chunk."); } _chunks.Add(key,ids);
                }
                long offset=stream.Position;
                foreach (var e in _tables) { if (e.Offset!=offset) { throw new InvalidDataException("Invalid topology table offset."); } offset+=e.Length; }
                if (offset!=stream.Length) { throw new InvalidDataException("Invalid topology archive length."); }
            }
        }
        private static int Count(BinaryReader r,int max) { int n=r.ReadInt32(); if (n<0 || n>max) { throw new InvalidDataException("Invalid topology count."); } return n; }
        public ChunkKey[] At(int tileX,int tileY)
        {
            int[] ids; if (!_chunks.TryGetValue(new ChunkKey(Map,EnclosureConstants.ChunkOf(tileX),EnclosureConstants.ChunkOf(tileY)),out ids)) { return new ChunkKey[0]; }
            var keys=new ChunkKey[ids.Length]; for (int i=0;i<ids.Length;i++) { var e=_tables[ids[i]]; keys[i]=new ChunkKey(Map,e.X,e.Y); } return keys;
        }
        private readonly Dictionary<ChunkKey,int> _lookup = new Dictionary<ChunkKey,int>();
        public RoomTable Read(ChunkKey key)
        {
            if (_lookup.Count==0) { for (int i=0;i<_tables.Length;i++) { _lookup.Add(new ChunkKey(Map,_tables[i].X,_tables[i].Y),i); } }
            int id; if (!_lookup.TryGetValue(key,out id)) { throw new InvalidDataException("Missing topology table."); }
            var e=_tables[id]; var bytes=new byte[e.Length];
            using (var stream=File.OpenRead(_path))
            { stream.Position=e.Offset; int n=0; while (n<bytes.Length) { int count=stream.Read(bytes,n,bytes.Length-n); if (count==0) { throw new EndOfStreamException(); } n+=count; } }
            var table=EnclosureCodec.Decode(bytes);
            if (table.Map!=Map || table.X!=key.X || table.Y!=key.Y || table.Dynamic || table.Revision!=0) { throw new InvalidDataException("Invalid static topology table."); } return table;
        }
        public static void Write(string directory,int map,ulong content,string contract,IDictionary<ChunkKey,byte[]> tables,IDictionary<ChunkKey,ChunkKey[]> chunks)
        {
            var keys=new List<ChunkKey>(tables.Keys); keys.Sort(Compare);
            var ids=new Dictionary<ChunkKey,int>(); for (int i=0;i<keys.Count;i++) { ids.Add(keys[i],i); }
            using (var stream=File.Create(Path.Combine(directory,FileName)))
            using (var w=new BinaryWriter(stream,Encoding.UTF8))
            {
                w.Write(Magic); w.Write(Version); w.Write(map); w.Write(content);
                var text=Encoding.UTF8.GetBytes(contract); w.Write(text.Length); w.Write(text); w.Write(keys.Count);
                long entries=stream.Position;
                foreach (var key in keys) { w.Write(key.X); w.Write(key.Y); w.Write((long)0); w.Write(tables[key].Length); }
                var sorted=new List<ChunkKey>(chunks.Keys); sorted.Sort(Compare); w.Write(sorted.Count);
                foreach (var key in sorted)
                { w.Write(key.X); w.Write(key.Y); w.Write(chunks[key].Length); foreach (var anchor in chunks[key]) { w.Write(ids[anchor]); } }
                var offsets=new List<long>(); foreach (var key in keys) { offsets.Add(stream.Position); w.Write(tables[key]); }
                for (int i=0;i<keys.Count;i++) { stream.Position=entries+i*20+8; w.Write(offsets[i]); }
            }
        }
        private static int Compare(ChunkKey a,ChunkKey b) { return a.X!=b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y); }
    }
}
