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
            if (geometry == null) { return new SpatialStamp(); }
            var region = geometry.At(subX + 11, subY + 11);
            if (region == null) { return new SpatialStamp(); }
            AirSpan local = null;
            foreach (var a in region.Air) { if (z >= a.Floor && z < a.Cap) { local = a; break; } }
            if (local == null || local.Cap - local.Floor < EnclosureConstants.CapClearance) { return new SpatialStamp(); }
            int fx = geometry.X * 22 + subX + 11, fy = geometry.Y * 22 + subY + 11;
            RoomRecord match = null;
            foreach (var room in Rooms)
            {
                foreach (var b in room.Boxes)
                {
                    // Local geometry masks solids and rejects roofless air in a coarse boundary box.
                    if (b.Contains(fx, fy, z) && local.Floor == b.Floor && local.Cap == b.Cap)
                    {
                        if (match != null && (match.Volume != room.Volume || match.Wing != room.Wing)) { throw new InvalidOperationException("Ambiguous room topology."); }
                        match = room; break;
                    }
                }
            }
            bool onRoof = false;
            foreach (var roof in geometry.Roofs) { if (roof.Top == local.Floor && z >= roof.Top) { onRoof = true; } }
            return new SpatialStamp { Known = match != null ? !match.Boundary : local.Cap == EnclosureConstants.Sky && local.Floor != EnclosureConstants.Below,
                Floor = local.Floor, Cap = onRoof ? EnclosureConstants.Sky : local.Cap, OnRoofTop = onRoof,
                VolumeId = match == null ? 0 : VolumeBuilder.Identity(Map, X, Y, match.Volume, 2),
                WingId = match == null ? 0 : VolumeBuilder.Identity(Map, X, Y, match.Wing, 3), Type = match == null ? VolumeType.Outdoor : match.Type };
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
                            { if (other.Cap == a.Cap && other.Floor == a.Floor && other.VolumeId != a.VolumeId) { ambiguous = true; break; } }
                            if (ambiguous) { break; }
                        }
                        // Solids are reconstructed locally. Only multiple air owners require fine XY bounds.
                        g.Boxes.Add(new RoomBox { X0 = c.X * 22 + (ambiguous ? r.X0 : 0), Y0 = c.Y * 22 + (ambiguous ? r.Y0 : 0),
                            X1 = c.X * 22 + (ambiguous ? r.X1 : 22), Y1 = c.Y * 22 + (ambiguous ? r.Y1 : 22), Floor = a.Floor, Cap = a.Cap });
                    }
                }
            }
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
