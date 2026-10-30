using System;
using System.Collections.Generic;
using System.IO;

namespace Uohd.Enclosures
{
    public sealed class RoomStore
    {
        private readonly string _root;
        private readonly Dictionary<ChunkKey, RoomTable> _static = new Dictionary<ChunkKey, RoomTable>(), _dynamic = new Dictionary<ChunkKey, RoomTable>();
        private readonly Dictionary<int,MapArchive> _archives=new Dictionary<int,MapArchive>();
        public RoomStore(string root) { _root = root; }
        public bool Apply(RoomTable t)
        {
            if (!t.Dynamic || t.Revision == 0) { throw new InvalidDataException("Invalid room revision."); }
            var key = new ChunkKey(t.Map, t.X, t.Y); RoomTable previous;
            if (_dynamic.TryGetValue(key, out previous) && previous.Revision >= t.Revision) { return false; }
            _dynamic[key] = t; return true;
        }
        public RoomTable[] StaticAt(int map, int tileX, int tileY)
        {
            MapArchive archive;
            if (!_archives.TryGetValue(map,out archive))
            {
                string directory=Path.Combine(_root,map.ToString());
                if (!File.Exists(Path.Combine(directory,MapArchive.FileName))) { return new RoomTable[0]; }
                archive=new MapArchive(directory); if (archive.Map!=map) { throw new InvalidDataException("Wrong topology map."); } _archives.Add(map,archive);
            }
            var result=new List<RoomTable>();
            foreach (var key in archive.At(tileX,tileY))
            {
                RoomTable table;
                if (!_static.TryGetValue(key,out table))
                { table=archive.Read(key); if (_static.Count>=128) { _static.Clear(); } _static[key]=table; }
                result.Add(table);
            }
            return result.ToArray();
        }
        public SpatialStamp Locate(int map, EnclosureColumn geometry, int subX, int subY, int z)
        {
            if (geometry == null) { return new SpatialStamp(); }
            RoomTable selected = null;
            foreach (var t in _dynamic.Values) { if (t.Map == map && t.Covers(geometry.X, geometry.Y) && (selected == null || t.Revision > selected.Revision)) { selected = t; } }
            if (selected != null) { return selected.Locate(geometry, subX, subY, z); }
            foreach (var t in StaticAt(map, geometry.X, geometry.Y)) { var stamp = t.Locate(geometry, subX, subY, z); if (stamp.VolumeId != 0) { return stamp; } }
            // Outdoor classification still requires locally reconstructed land/air, not an absent archive entry.
            return new RoomTable { Map = map }.Locate(geometry, subX, subY, z);
        }
        public void Retain(int map, int x0, int y0, int x1, int y1)
        {
            var remove = new List<ChunkKey>(); foreach (var pair in _dynamic) { if (pair.Key.Map != map || !pair.Value.Near(x0, y0, x1, y1)) { remove.Add(pair.Key); } }
            foreach (var k in remove) { _dynamic.Remove(k); }
        }
        public void Clear() { _static.Clear(); _dynamic.Clear(); _archives.Clear(); }
    }
}
