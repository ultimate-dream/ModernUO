using System;
using System.Collections.Generic;

namespace Uohd.Enclosures
{
    public sealed class RoomBox
    {
        // Absolute fine-grid bounds, exclusive maxima. Usually tile aligned; no solid geometry is stored.
        public int X0, Y0, X1, Y1, Floor, Cap;
        public bool Contains(int x, int y, int z) { return x >= X0 && x < X1 && y >= Y0 && y < Y1 && z >= Floor && z < Cap; }
    }
    public sealed class RoomRecord
    {
        public ushort Volume, Wing;
        public VolumeType Type;
        public bool Boundary;
        public RoomBox[] Boxes = new RoomBox[0];
    }
    public sealed class RoomTable
    {
        public int Map, X, Y; // stable table key: map and anchor tile (hull-local for templates)
        public uint Revision;
        public bool Dynamic;
        public RoomRecord[] Rooms = new RoomRecord[0];
        public RoomBox[] Coverage = new RoomBox[0]; // dynamic replacement coverage; Z fields are unused
        public bool Covers(int tileX, int tileY)
        { foreach (var b in Coverage) { if (tileX * 22 >= b.X0 && tileX * 22 < b.X1 && tileY * 22 >= b.Y0 && tileY * 22 < b.Y1) { return true; } } return false; }
        public bool Near(int x0, int y0, int x1, int y1)
        {
            foreach (var b in Coverage) { if (b.X0 < (x1 + 1) * 22 && b.X1 > x0 * 22 && b.Y0 < (y1 + 1) * 22 && b.Y1 > y0 * 22) { return true; } }
            return false;
        }
        public SpatialStamp Locate(EnclosureColumn geometry, int subX, int subY, int z)
        {
            AirSpan local;
            if (!Probe(geometry, subX, subY, z, out local)) { return new SpatialStamp(); }
            return Stamp(geometry, local, z, Match(geometry.X * 22 + subX + 11, geometry.Y * 22 + subY + 11, z, local));
        }
        // The local air span containing z, if it is tall enough to report. Shared by every table at one point.
        internal static bool Probe(EnclosureColumn geometry, int subX, int subY, int z, out AirSpan local)
        {
            local = null;
            var region = geometry == null ? null : geometry.At(subX + 11, subY + 11);
            if (region == null) { return false; }
            foreach (var a in region.Air) { if (z >= a.Floor && z < a.Cap) { local = a; break; } }
            return local != null && local.Cap - local.Floor >= EnclosureConstants.CapClearance;
        }
        internal RoomRecord Match(int fx, int fy, int z, AirSpan local)
        {
            var index = _index;
            if (index == null || !ReferenceEquals(index.Rooms, Rooms)) { _index = index = BuildIndex(Rooms); }
            int tx = Floor22(fx) - index.X, ty = Floor22(fy) - index.Y;
            if (tx < 0 || ty < 0 || tx >= index.W || ty >= index.H) { return null; }
            int cell = ty * index.W + tx;
            RoomRecord match = null; int matchedRoom = -1;
            // Entries are in room order, then box order, as a scan of Rooms would visit them.
            for (int i = index.Start[cell], end = index.Start[cell + 1]; i < end; i++)
            {
                int r = index.Room[i]; if (r == matchedRoom) { continue; }
                var b = index.Box[i];
                // Local geometry masks solids and rejects roofless air in a coarse boundary box.
                if (b.Contains(fx, fy, z) && local.Floor == b.Floor && local.Cap == b.Cap)
                {
                    var room = index.Rooms[r];
                    if (match != null && (match.Volume != room.Volume || match.Wing != room.Wing)) { throw new InvalidOperationException("Ambiguous room topology."); }
                    match = room; matchedRoom = r;
                }
            }
            return match;
        }
        internal SpatialStamp Stamp(EnclosureColumn geometry, AirSpan local, int z, RoomRecord match)
        {
            bool onRoof = false;
            foreach (var roof in geometry.Roofs) { if (roof.Top == local.Floor && z >= roof.Top) { onRoof = true; } }
            return new SpatialStamp { Known = match != null ? !match.Boundary : local.Cap == EnclosureConstants.Sky && local.Floor != EnclosureConstants.Below,
                Floor = local.Floor, Cap = onRoof ? EnclosureConstants.Sky : local.Cap, OnRoofTop = onRoof,
                VolumeId = match == null ? 0 : VolumeBuilder.Identity(Map, X, Y, match.Volume, 2),
                WingId = match == null ? 0 : VolumeBuilder.Identity(Map, X, Y, match.Wing, 3), Type = match == null ? VolumeType.Outdoor : match.Type };
        }
        // Lazy tile index over the boxes, so a lookup tests only the boxes overlapping its tile
        // instead of every box of a table (the largest town tables hold thousands).
        // Published as one object, so a concurrent reader sees either no index or a complete one.
        private sealed class TileIndex
        {
            public RoomRecord[] Rooms;
            public int X, Y, W, H;
            public int[] Start, Room;
            public RoomBox[] Box;
        }
        private TileIndex _index;
        private static int Floor22(int v) { return v >= 0 ? v / 22 : (v + 1) / 22 - 1; }
        private static TileIndex BuildIndex(RoomRecord[] rooms)
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            foreach (var room in rooms)
            {
                foreach (var b in room.Boxes)
                {
                    if (b.X1 <= b.X0 || b.Y1 <= b.Y0) { continue; }
                    x0 = Math.Min(x0, Floor22(b.X0)); y0 = Math.Min(y0, Floor22(b.Y0)); x1 = Math.Max(x1, Floor22(b.X1 - 1)); y1 = Math.Max(y1, Floor22(b.Y1 - 1));
                }
            }
            if (x0 > x1) { x0 = y0 = 0; x1 = y1 = -1; }
            int w = x1 - x0 + 1, h = y1 - y0 + 1; var start = new int[w * h + 1]; var index = new TileIndex { Rooms = rooms, X = x0, Y = y0, W = w, H = h, Start = start };
            for (int pass = 0; pass < 2; pass++)
            {
                var fill = pass == 0 ? null : (int[])start.Clone();
                int[] entryRoom = pass == 0 ? null : new int[start[w * h]]; RoomBox[] entryBox = pass == 0 ? null : new RoomBox[start[w * h]];
                for (int r = 0; r < rooms.Length; r++)
                {
                    foreach (var b in rooms[r].Boxes)
                    {
                        if (b.X1 <= b.X0 || b.Y1 <= b.Y0) { continue; }
                        for (int ty = Floor22(b.Y0); ty <= Floor22(b.Y1 - 1); ty++)
                        {
                            for (int tx = Floor22(b.X0); tx <= Floor22(b.X1 - 1); tx++)
                            {
                                int cell = (ty - y0) * w + tx - x0;
                                if (pass == 0) { start[cell + 1]++; } else { int at = fill[cell]++; entryRoom[at] = r; entryBox[at] = b; }
                            }
                        }
                    }
                }
                if (pass == 0) { for (int i = 0; i < w * h; i++) { start[i + 1] += start[i]; } }
                else { index.Room = entryRoom; index.Box = entryBox; }
            }
            return index;
        }
    }
    public static class RoomTopology
    {
        private sealed class Group
        {
            public ulong Volume, Wing;
            public VolumeType Type;
            public bool Boundary;
            public readonly List<RoomBox> Boxes = new List<RoomBox>();
        }
        public static RoomTable Build(int map, int x, int y, uint revision, bool dynamic, IList<EnclosureColumn> columns)
        {
            var groups = new Dictionary<string, Group>(); var coverage = new List<RoomBox>();
            foreach (var c in columns)
            {
                coverage.Add(new RoomBox { X0 = c.X * 22, Y0 = c.Y * 22, X1 = (c.X + 1) * 22, Y1 = (c.Y + 1) * 22 });
                foreach (var r in c.Regions)
                {
                    foreach (var a in r.Air)
                    {
                        if (a.Cap == EnclosureConstants.Sky || a.Floor == EnclosureConstants.Below || a.Cap - a.Floor < EnclosureConstants.RoomClearance || a.VolumeId == 0) { continue; }
                        string key = a.VolumeId + ":" + a.WingId;
                        Group g;
                        if (!groups.TryGetValue(key, out g)) { groups.Add(key, g = new Group { Volume = a.VolumeId, Wing = a.WingId, Type = a.Type }); }
                        g.Boundary |= a.Boundary;
                        bool ambiguous = false;
                        foreach (var otherRegion in c.Regions)
                        {
                            foreach (var other in otherRegion.Air)
                            { if (other.Cap == a.Cap && other.Floor == a.Floor && (other.VolumeId != a.VolumeId || other.WingId != a.WingId)) { ambiguous = true; break; } }
                            if (ambiguous) { break; }
                        }
                        // Solids are reconstructed locally. Only multiple air owners (rooms, or wings of a cut
                        // mega-canopy) at the same heights in one tile require fine XY bounds.
                        g.Boxes.Add(new RoomBox { X0 = c.X * 22 + (ambiguous ? r.X0 : 0), Y0 = c.Y * 22 + (ambiguous ? r.Y0 : 0),
                            X1 = c.X * 22 + (ambiguous ? r.X1 : 22), Y1 = c.Y * 22 + (ambiguous ? r.Y1 : 22), Floor = a.Floor, Cap = a.Cap });
                    }
                }
            }
            CompleteFurnitureCoverage(columns, groups.Values);
            var sorted = new List<Group>(groups.Values); sorted.Sort((a,b) => a.Volume != b.Volume ? a.Volume.CompareTo(b.Volume) : a.Wing.CompareTo(b.Wing));
            var volumes = new Dictionary<ulong, ushort>(); var wings = new Dictionary<ulong, ushort>(); var rooms = new List<RoomRecord>();
            foreach (var g in sorted)
            {
                ushort volume, wing;
                if (!volumes.TryGetValue(g.Volume, out volume)) { if (volumes.Count == 65535) { throw new InvalidOperationException("Room table exceeds 65535 volumes."); } volumes.Add(g.Volume, volume = (ushort)(volumes.Count + 1)); }
                if (!wings.TryGetValue(g.Wing, out wing)) { if (wings.Count == 65535) { throw new InvalidOperationException("Room table exceeds 65535 wings."); } wings.Add(g.Wing, wing = (ushort)(wings.Count + 1)); }
                rooms.Add(new RoomRecord { Volume = volume, Wing = wing, Type = g.Type, Boundary = g.Boundary, Boxes = Merge(g.Boxes).ToArray() });
            }
            return new RoomTable { Map = map, X = x, Y = y, Revision = revision, Dynamic = dynamic, Rooms = rooms.ToArray(), Coverage = Merge(coverage).ToArray() };
        }
        // Short air above low furniture is not a walkable ownership corridor, but
        // the architectural room still owns that column. Extend only an unambiguous
        // adjacent room with the identical ceiling and a support plane within 8 Z.
        // Never merge volumes, cross glazing, fill open sky, or invent standalone rooms.
        private static void CompleteFurnitureCoverage(IList<EnclosureColumn> columns, IEnumerable<Group> groups)
        {
            var donors = new Dictionary<Group,RoomBox[]>();
            foreach (var group in groups) { donors.Add(group,group.Boxes.ToArray()); }
            foreach (var c in columns) foreach (var region in c.Regions) foreach (var air in region.Air)
            {
                if (air.VolumeId != 0 || air.Cap == EnclosureConstants.Sky
                    || air.Cap-air.Floor < EnclosureConstants.LinkOverlap
                    || air.Cap-air.Floor >= EnclosureConstants.RoomClearance) { continue; }
                bool opening=false;
                foreach (var interval in region.Intervals)
                    if (interval.Kind == IntervalKind.Opening && interval.Top >= air.Floor) { opening=true; break; }
                if (opening) { continue; }
                int x0=c.X*22+region.X0,y0=c.Y*22+region.Y0,x1=c.X*22+region.X1,y1=c.Y*22+region.Y1;
                Group owner=null; int floor=0; bool ambiguous=false;
                foreach (var donor in donors) foreach (var box in donor.Value)
                {
                    var group=donor.Key;
                    if (box.Cap != air.Cap || air.Floor <= box.Floor || air.Floor-box.Floor > 8) { continue; }
                    bool adjacent=(x0==box.X1 || x1==box.X0) && Math.Min(y1,box.Y1)>Math.Max(y0,box.Y0)
                        || (y0==box.Y1 || y1==box.Y0) && Math.Min(x1,box.X1)>Math.Max(x0,box.X0);
                    if (!adjacent) { continue; }
                    if (owner != null && (owner != group || floor != box.Floor)) { ambiguous=true; }
                    owner=group;floor=box.Floor;
                }
                // Existing coarse tile boxes can already own another fine region of
                // this tile. A short-air extension must never overlap that foreign owner.
                if (owner != null && !ambiguous)
                    foreach (var donor in donors) foreach (var box in donor.Value)
                        if (donor.Key != owner && box.X0<x1 && box.X1>x0 && box.Y0<y1 && box.Y1>y0
                            && box.Floor<air.Cap && box.Cap>floor) { ambiguous=true; }
                if (owner != null && !ambiguous)
                    owner.Boxes.Add(new RoomBox { X0=x0,Y0=y0,X1=x1,Y1=y1,Floor=floor,Cap=air.Cap });
            }
        }

        // Sweep/merge exact matching faces, until neither axis can reduce the box count.
        public static List<RoomBox> Merge(List<RoomBox> boxes)
        {
            int previous;
            do { previous = boxes.Count; boxes = Sweep(boxes, false); boxes = Sweep(boxes, true); } while (boxes.Count < previous);
            boxes.Sort((a,b) => a.Floor != b.Floor ? a.Floor.CompareTo(b.Floor) : a.Cap != b.Cap ? a.Cap.CompareTo(b.Cap) : a.Y0 != b.Y0 ? a.Y0.CompareTo(b.Y0) : a.X0.CompareTo(b.X0));
            return boxes;
        }
        private static List<RoomBox> Sweep(List<RoomBox> boxes, bool vertical)
        {
            boxes.Sort((a,b) => {
                int c = a.Floor.CompareTo(b.Floor); if (c != 0) { return c; } c = a.Cap.CompareTo(b.Cap); if (c != 0) { return c; }
                c = (vertical ? a.X0 : a.Y0).CompareTo(vertical ? b.X0 : b.Y0); if (c != 0) { return c; }
                c = (vertical ? a.X1 : a.Y1).CompareTo(vertical ? b.X1 : b.Y1); if (c != 0) { return c; }
                return (vertical ? a.Y0 : a.X0).CompareTo(vertical ? b.Y0 : b.X0);
            });
            var result = new List<RoomBox>(); RoomBox last = null;
            foreach (var b in boxes)
            {
                if (last != null && last.Floor == b.Floor && last.Cap == b.Cap && (vertical ? last.X0 == b.X0 && last.X1 == b.X1 && last.Y1 >= b.Y0 : last.Y0 == b.Y0 && last.Y1 == b.Y1 && last.X1 >= b.X0))
                { if (vertical) { last.Y1 = Math.Max(last.Y1, b.Y1); } else { last.X1 = Math.Max(last.X1, b.X1); } }
                else { last = new RoomBox { X0 = b.X0, X1 = b.X1, Y0 = b.Y0, Y1 = b.Y1, Floor = b.Floor, Cap = b.Cap }; result.Add(last); }
            }
            return result;
        }
    }
}
