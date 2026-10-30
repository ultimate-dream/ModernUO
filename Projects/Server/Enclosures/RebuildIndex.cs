using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace Uohd.Enclosures
{
    // Server-only dependencies and closed decoration anchors. Never copied to the client.
    public sealed class RebuildIndex
    {
        public const string FileName="rebuild.uori";
        private readonly Dictionary<ChunkKey,ChunkKey[]> _regions=new Dictionary<ChunkKey,ChunkKey[]>();
        private readonly HashSet<string> _doors=new HashSet<string>();
        public readonly List<DoorBaseline> Doors=new List<DoorBaseline>();
        public RebuildIndex(string directory,int map)
        {
            string path=Path.Combine(directory,FileName); if (!File.Exists(path)) { return; }
            using (var file=File.OpenRead(path))
            using (var stream=new DeflateStream(file,CompressionMode.Decompress))
            using (var r=new BinaryReader(stream))
            {
                if (r.ReadInt32()!=0x49524F55 || r.ReadInt32()!=1 || r.ReadInt32()!=map) { throw new InvalidDataException("Invalid rebuild index."); }
                int count=Count(r); for (int i=0;i<count;i++) { var d=new DoorBaseline { X=r.ReadInt32(),Y=r.ReadInt32(),Z=r.ReadInt32(),Graphic=r.ReadInt32() }; Doors.Add(d); _doors.Add(DoorKey(d.X,d.Y,d.Z,d.Graphic)); }
                count=Count(r);
                for (int i=0;i<count;i++)
                {
                    var keys=new ChunkKey[Count(r)]; for (int j=0;j<keys.Length;j++) { keys[j]=new ChunkKey(map,r.ReadInt32(),r.ReadInt32()); }
                    foreach (var key in keys)
                    {
                        ChunkKey[] prior;
                        if (_regions.TryGetValue(key,out prior))
                        { var union=new HashSet<ChunkKey>(prior); union.UnionWith(keys); var merged=new ChunkKey[union.Count]; union.CopyTo(merged); _regions[key]=merged; }
                        else { _regions.Add(key,keys); }
                    }
                }
                if (stream.ReadByte()!=-1) { throw new InvalidDataException("Trailing rebuild index bytes."); }
            }
        }
        private static int Count(BinaryReader r) { int n=r.ReadInt32(); if (n<0 || n>1000000) { throw new InvalidDataException("Invalid rebuild count."); } return n; }
        private static string DoorKey(int x,int y,int z,int graphic) { return x+":"+y+":"+z+":"+graphic; }
        public bool HasDoor(int x,int y,int z,int graphic) { return _doors.Contains(DoorKey(x,y,z,graphic)); }
        public ChunkKey[] Region(ChunkKey key) { ChunkKey[] keys; return _regions.TryGetValue(key,out keys) ? keys : new ChunkKey[0]; }
        public static void Write(string directory,int map,IList<DoorBaseline> doors,IList<ChunkKey[]> groups)
        {
            using (var file=File.Create(Path.Combine(directory,FileName)))
            using (var stream=new DeflateStream(file,CompressionLevel.Optimal))
            using (var w=new BinaryWriter(stream))
            {
                w.Write(0x49524F55); w.Write(1); w.Write(map); w.Write(doors.Count);
                foreach (var d in doors) { w.Write(d.X); w.Write(d.Y); w.Write(d.Z); w.Write(d.Graphic); }
                w.Write(groups.Count); foreach (var keys in groups) { w.Write(keys.Length); foreach (var k in keys) { w.Write(k.X); w.Write(k.Y); } }
            }
        }
    }
}
