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
        // Static tables per index chunk, including empty chunks; lookups run thousands of times per refresh.
        private readonly Dictionary<ChunkKey, RoomTable[]> _chunks = new Dictionary<ChunkKey, RoomTable[]>();
        private static readonly RoomTable[] NoTables = new RoomTable[0];
        // Outdoor classification only needs locally reconstructed land/air; no room records are matched.
        private static readonly RoomTable Outdoors = new RoomTable();
        public RoomStore(string root) { _root = root; }
        public bool Apply(RoomTable t)
        {
            if (!t.Dynamic || t.Revision == 0) { throw new InvalidDataException("Invalid room revision."); }
            var key = new ChunkKey(t.Map, t.X, t.Y); RoomTable previous;
            if (_dynamic.TryGetValue(key, out previous) && previous.Revision >= t.Revision) { return false; }
            _dynamic[key] = t; return true;
        }
        // The returned array is shared; callers must not modify it.
        public RoomTable[] StaticAt(int map, int tileX, int tileY)
        {
            var chunk = new ChunkKey(map, EnclosureConstants.ChunkOf(tileX), EnclosureConstants.ChunkOf(tileY)); RoomTable[] result;
            if (_chunks.TryGetValue(chunk, out result)) { return result; }
            MapArchive archive;
            if (!_archives.TryGetValue(map,out archive))
            {
                string directory=Path.Combine(_root,map.ToString());
                if (!File.Exists(Path.Combine(directory,MapArchive.FileName))) { return NoTables; }
                archive=new MapArchive(directory); if (archive.Map!=map) { throw new InvalidDataException("Wrong topology map."); } _archives.Add(map,archive);
            }
            var keys = archive.At(tileX,tileY); result = keys.Length == 0 ? NoTables : new RoomTable[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                RoomTable table;
                if (!_static.TryGetValue(keys[i],out table))
                { table=archive.Read(keys[i]); if (_static.Count>=128) { _static.Clear(); _chunks.Clear(); } _static[keys[i]]=table; }
                result[i] = table;
            }
            if (_chunks.Count >= 4096) { _chunks.Clear(); }
            _chunks[chunk] = result; return result;
        }
        // Consumer access only: the same newest-covering replacement selection used
        // by Locate. An authoritative dynamic replacement excludes all static tables,
        // including when it intentionally contains no indoor rooms.
        public RoomTable[] AuthoritativeAt(int map, int tileX, int tileY)
        {
            RoomTable selected = null;
            foreach (var t in _dynamic.Values)
            { if (t.Map == map && t.Covers(tileX, tileY) && (selected == null || t.Revision > selected.Revision)) { selected = t; } }
            return selected == null ? StaticAt(map, tileX, tileY) : new[] { selected };
        }
        public SpatialStamp Locate(int map, EnclosureColumn geometry, int subX, int subY, int z)
        {
            AirSpan local;
            if (!RoomTable.Probe(geometry, subX, subY, z, out local)) { return new SpatialStamp(); }
            int fx = geometry.X * 22 + subX + 11, fy = geometry.Y * 22 + subY + 11;
            RoomTable selected = null;
            foreach (var t in _dynamic.Values) { if (t.Map == map && t.Covers(geometry.X, geometry.Y) && (selected == null || t.Revision > selected.Revision)) { selected = t; } }
            if (selected != null) { return WithRoofDeck(selected.Stamp(geometry, local, z, selected.Match(fx, fy, z, local))); }
            foreach (var t in StaticAt(map, geometry.X, geometry.Y)) { var match = t.Match(fx, fy, z, local); if (match != null) { return WithRoofDeck(t.Stamp(geometry, local, z, match)); } }
            // Outdoor classification still requires locally reconstructed land/air, not an absent archive entry.
            return WithRoofDeck(Outdoors.Stamp(geometry, local, z, null));

            SpatialStamp WithRoofDeck(SpatialStamp stamp)
            {
                if (!stamp.Known || stamp.OnRoofTop || stamp.Type != VolumeType.Outdoor || local.Cap != EnclosureConstants.Sky) { return stamp; }
                var region = geometry.At(subX + 11, subY + 11);
                foreach (var slab in geometry.Slabs)
                {
                    if (slab.Top != local.Floor || z < slab.Top) { continue; }
                    foreach (var below in region.Air)
                    {
                        if (below.Cap != slab.Z || below.Floor >= below.Cap) { continue; }
                        // A floor can be the roof of the occupied storey underneath.
                        // Open-sided air under a stoop or bridge does not establish a roof deck.
                        var owner = Locate(map, geometry, subX, subY, below.Floor);
                        if (owner.Known && owner.VolumeId != 0 &&
                            (owner.Type == VolumeType.EnclosedRoom || owner.Type == VolumeType.AtriumOrMezzanine))
                        { stamp.OnRoofTop = true; return stamp; }
                    }
                }
                return stamp;
            }
        }
        public void Retain(int map, int x0, int y0, int x1, int y1)
        {
            var remove = new List<ChunkKey>(); foreach (var pair in _dynamic) { if (pair.Key.Map != map || !pair.Value.Near(x0, y0, x1, y1)) { remove.Add(pair.Key); } }
            foreach (var k in remove) { _dynamic.Remove(k); }
        }
        public void Clear() { _static.Clear(); _chunks.Clear(); _dynamic.Clear(); _archives.Clear(); }
    }
}
