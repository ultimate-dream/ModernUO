using System;
using System.Collections.Generic;

namespace Uohd.Enclosures
{
    public static class VolumeBuilder
    {
        private sealed class Node
        {
            public EnclosureColumn Column;
            public CellRegion Region;
            public AirSpan Span;
            public readonly List<int> Links = new List<int>();
            public readonly List<int> AirLinks = new List<int>();
            public readonly List<int> AccessFrom = new List<int>();
            public bool OpenSide, Exterior, ReachesExterior;
        }
        private static long Key(int x, int y) { return ((long)x << 32) | (uint)y; }

        /// <summary>Build a complete connected structural region, including an exterior margin, before partitioning into chunks.</summary>
        public static void Calculate(int map, IList<EnclosureColumn> columns, IList<EdgeBarrier> barriers,
            Func<int, int, int, ulong> parentVolume = null)
        {
            foreach (int step in CalculateSteps(map,columns,barriers,parentVolume)) { }
        }

        public static IEnumerable<int> CalculateSteps(int map,IList<EnclosureColumn> columns,IList<EdgeBarrier> barriers,Func<int,int,int,ulong> parentVolume=null)
        {
            var lookup = new Dictionary<long, EnclosureColumn>();
            var nodes = new List<Node>();
            var indexes = new Dictionary<AirSpan, int>();
            foreach (var c in columns)
            {
                yield return 1;
                lookup.Add(Key(c.X, c.Y), c);
                foreach (var r in c.Regions)
                {
                    foreach (var a in r.Air)
                    {
                        a.VolumeId = 0; a.WingId = 0; a.Type = VolumeType.Outdoor; a.SkyDist = -1; a.Boundary = false;
                        indexes.Add(a, nodes.Count); nodes.Add(new Node { Column = c, Region = r, Span = a });
                    }
                }
            }
            foreach (var c in columns)
            {
                yield return 1;
                // Only region seams need graph edges; rectangles' interiors are homogeneous.
                foreach (var r in c.Regions)
                {
                    for (int y = r.Y0; y < r.Y1; y++) { Connect(c, r, r.X1, y, true, lookup, indexes, nodes, barriers, parentVolume); }
                    for (int x = r.X0; x < r.X1; x++) { Connect(c, r, x, r.Y1, false, lookup, indexes, nodes, barriers, parentVolume); }
                    if (r.X0 == 0 && !lookup.ContainsKey(Key(c.X - 1, c.Y)) || r.Y0 == 0 && !lookup.ContainsKey(Key(c.X, c.Y - 1)))
                    { foreach (var a in r.Air) { a.Boundary = true; } }
                }
            }
            var queue = new Queue<int>();
            // A missing roof tile inside walls is not an open side to the street. Find
            // exterior sky horizontally at floor level, without stepping over a storey wall.
            for (int i=0;i<nodes.Count;i++)
            { var n=nodes[i]; if (n.Span.Cap==EnclosureConstants.Sky&&n.Span.Boundary) { n.Exterior=true; queue.Enqueue(i); } }
            while (queue.Count>0)
            {
                yield return 1; var n=nodes[queue.Dequeue()];
                foreach (int j in n.Links)
                { var b=nodes[j]; if (!b.Exterior&&b.Span.Cap==EnclosureConstants.Sky&&Math.Abs((long)b.Span.Floor-n.Span.Floor)<EnclosureConstants.RoomClearance) { b.Exterior=true; queue.Enqueue(j); } }
            }
            for(int i=0;i<nodes.Count;i++)
            {
                var n=nodes[i];
                if (n.Span.Cap==EnclosureConstants.Sky) { continue; }
                foreach (int j in n.Links)
                {
                    var b=nodes[j]; int lo=Math.Max(n.Span.Floor,b.Span.Floor),hi=Math.Min(n.Span.Cap,b.Span.Cap);
                    if (b.Exterior&&CanStep(n.Span,b.Span)&&!OpeningAt(n.Region,lo,hi)&&!OpeningAt(b.Region,lo,hi))
                    { n.OpenSide=true;n.ReachesExterior=true;queue.Enqueue(i);break; }
                }
            }
            // Exterior access is directed: walking down from a porch is possible,
            // but an overlapping air band above a high wall is not a step up.
            // Capped ownership links remain unchanged for galleries and atriums.
            while(queue.Count>0)
            {
                yield return 1;var n=nodes[queue.Dequeue()];
                foreach(int j in n.AccessFrom)
                {
                    var b=nodes[j];
                    if(b.Span.Cap!=EnclosureConstants.Sky&&!b.ReachesExterior)
                    { b.ReachesExterior=true;queue.Enqueue(j); }
                }
            }

            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].Span.Cap == EnclosureConstants.Sky) { nodes[i].Span.SkyDist = 0; queue.Enqueue(i); }
            }
            while (queue.Count > 0)
            {
                yield return 1;
                var n = nodes[queue.Dequeue()];
                foreach (var j in n.AirLinks)
                {
                    if (nodes[j].Span.SkyDist < 0) { nodes[j].Span.SkyDist = n.Span.SkyDist + 1; queue.Enqueue(j); }
                }
            }
            var seen = new bool[nodes.Count];
            for (int i = 0; i < nodes.Count; i++)
            {
                if (seen[i] || !RoomAir(nodes[i].Region,nodes[i].Span) || nodes[i].Span.Cap == EnclosureConstants.Sky) { continue; }
                var component = new List<int>();
                seen[i] = true; queue.Enqueue(i);
                int minFloor = int.MaxValue, maxFloor = int.MinValue, minCap = int.MaxValue, maxCap = int.MinValue;
                bool openSide = false, boundary = false;
                ulong id = ulong.MaxValue;
                while (queue.Count > 0)
                {
                    yield return 1;
                    int j = queue.Dequeue(); var n = nodes[j]; var a = n.Span;
                    component.Add(j);
                    minFloor = Math.Min(minFloor, a.Floor); maxFloor = Math.Max(maxFloor, a.Floor);
                    minCap = Math.Min(minCap, a.Cap); maxCap = Math.Max(maxCap, a.Cap);
                    boundary |= a.Boundary;
                    id = Math.Min(id, Identity(map, n.Column.X * 22 + n.Region.X0, n.Column.Y * 22 + n.Region.Y0, a.Floor, 0));
                    foreach (int k in n.Links)
                    {
                        // Open sky is a boundary, not a corridor joining unrelated buildings.
                        if (!seen[k] && nodes[k].Span.Cap != EnclosureConstants.Sky) { seen[k] = true; queue.Enqueue(k); }
                    }
                }
                int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
                foreach (int j in component)
                {
                    var n=nodes[j];var c=n.Column;
                    minX = Math.Min(minX, c.X); maxX = Math.Max(maxX, c.X); minY = Math.Min(minY, c.Y); maxY = Math.Max(maxY, c.Y);
                    // A reachable opening from the occupied base storey establishes
                    // a porch. A high ledge in the same air volume does not.
                    if(n.Span.Floor==minFloor&&n.ReachesExterior) { openSide=true; }
                }
                var type = openSide ? (Math.Max(maxX - minX, maxY - minY) >= 14 && Math.Min(maxX - minX, maxY - minY) <= 4 ? VolumeType.Underpass : VolumeType.ArcadeOrPorch)
                    : maxFloor - minFloor >= EnclosureConstants.AtriumFloorDelta && maxCap == minCap ? VolumeType.AtriumOrMezzanine : VolumeType.EnclosedRoom;
                // Ordinary buildings keep one canopy across storage borders; only mega-canopies use chunk cuts.
                bool mega = (maxX-minX+1)*(maxY-minY+1) > 1024 || maxX-minX+1 > 64 || maxY-minY+1 > 64;
                var wingSeen = new HashSet<int>();
                foreach (int j in component)
                {
                    if (!wingSeen.Add(j)) { continue; }
                    var root = nodes[j]; int cx = EnclosureConstants.ChunkOf(root.Column.X), cy = EnclosureConstants.ChunkOf(root.Column.Y);
                    var wing = new List<int>(); queue.Enqueue(j); ulong wingId = ulong.MaxValue;
                    while (queue.Count > 0)
                    {
                        yield return 1;
                        int k = queue.Dequeue(); var n = nodes[k]; wing.Add(k);
                        wingId = Math.Min(wingId, Identity(map, n.Column.X * 22 + n.Region.X0, n.Column.Y * 22 + n.Region.Y0, n.Span.Floor, 1));
                        foreach (int next in n.Links)
                        {
                            var nn = nodes[next];
                            if (nn.Span.Cap != EnclosureConstants.Sky && (!mega || EnclosureConstants.ChunkOf(nn.Column.X) == cx && EnclosureConstants.ChunkOf(nn.Column.Y) == cy) && wingSeen.Add(next))
                            { queue.Enqueue(next); }
                        }
                    }
                    foreach (int k in wing)
                    { var a = nodes[k].Span; a.VolumeId = id; a.WingId = wingId; a.Type = type; a.Boundary = boundary; }
                }
            }
            foreach (var c in columns) { yield return 1; Normals(new[] { c },lookup); }
        }

        private static void Connect(EnclosureColumn c, CellRegion r, int x, int y, bool vertical,
            Dictionary<long, EnclosureColumn> columns, Dictionary<AirSpan, int> indexes, List<Node> nodes,
            IList<EdgeBarrier> barriers, Func<int, int, int, ulong> parent)
        {
            int tx = c.X + x / 22, ty = c.Y + y / 22;
            EnclosureColumn other;
            if (!columns.TryGetValue(Key(tx, ty), out other))
            { foreach (var a in r.Air) { a.Boundary = true; } return; }
            var rr = other.At(x % 22, y % 22);
            if (rr == null || rr == r) { return; }
            foreach (var a in r.Air)
            {
                foreach (var b in rr.Air)
                {
                    int lo = Math.Max(a.Floor, b.Floor), hi = Math.Min(a.Cap, b.Cap);
                    if (hi-lo<EnclosureConstants.LinkOverlap || !EdgeOpen(c.X*22+x,c.Y*22+y,vertical,lo,hi,barriers)) { continue; }
                    int ai=indexes[a],bi=indexes[b];
                    if (!nodes[ai].AirLinks.Contains(bi)) { nodes[ai].AirLinks.Add(bi); nodes[bi].AirLinks.Add(ai); }
                    if (!RoomAir(r,a) || !RoomAir(rr,b)) { continue; }
                    if (hi - lo < EnclosureConstants.RoomClearance || !EdgeOpen(c.X * 22 + x, c.Y * 22 + y, vertical, lo, hi, barriers, EnclosureConstants.RoomClearance)) { continue; }
                    if (parent != null)
                    {
                        int z = lo;
                        ulong ap = parent(c.X * 22 + r.X0, c.Y * 22 + r.Y0, z), bp = parent(other.X * 22 + rr.X0, other.Y * 22 + rr.Y0, z);
                        if (ap == ulong.MaxValue || bp == ulong.MaxValue || ap != bp) { continue; }
                    }
                    if (!nodes[ai].Links.Contains(bi)) { nodes[ai].Links.Add(bi); nodes[bi].Links.Add(ai); }
                    if(CanStep(a,b)&&!nodes[bi].AccessFrom.Contains(ai)) { nodes[bi].AccessFrom.Add(ai); }
                    if(CanStep(b,a)&&!nodes[ai].AccessFrom.Contains(bi)) { nodes[ai].AccessFrom.Add(bi); }
                }
            }
        }
        private static bool CanStep(AirSpan from,AirSpan to)
        { return from.Supported && to.Supported && (long)to.Floor-from.Floor<=EnclosureConstants.ExteriorStepUp; }
        // Glazed openings remain local light portals, not room ownership corridors.
        public static bool RoomAir(CellRegion region, AirSpan span)
        {
            if (span.Floor == EnclosureConstants.Below || span.Cap-span.Floor < EnclosureConstants.RoomClearance) { return false; }
            foreach (var p in region.Intervals)
            { if (p.Kind == IntervalKind.Opening && !p.Passable && p.Bottom <= span.Floor && p.Top >= span.Cap) { return false; } }
            return true;
        }
        private static bool OpeningAt(CellRegion r, int lo, int hi)
        {
            foreach (var p in r.Intervals) { if (p.Kind == IntervalKind.Opening && p.Top > lo && p.Bottom < hi) { return true; } }
            return false;
        }
        public static bool EdgeOpen(int x, int y, bool vertical, int lo, int hi, IList<EdgeBarrier> barriers, int clearance = EnclosureConstants.LinkOverlap)
        {
            var blocked = new List<ColumnInterval>();
            foreach (var b in barriers)
            {
                int along = vertical ? y : x;
                if ((b.Kind == IntervalKind.Solid || b.Kind == IntervalKind.LowWall) && b.Vertical == vertical && (vertical ? b.X == x : b.Y == y) && along >= b.Along0 && along < b.Along1 && b.Top > lo && b.Bottom < hi)
                { blocked.Add(new ColumnInterval(Math.Max(lo, b.Bottom), Math.Min(hi, b.Top), IntervalKind.Solid)); }
            }
            blocked.Sort((a, b) => a.Bottom.CompareTo(b.Bottom));
            int z = lo;
            foreach (var b in blocked)
            { if (b.Bottom - z >= clearance) { return true; } z = Math.Max(z, b.Top); }
            return hi - z >= clearance;
        }
        public static ulong Identity(int map, int x, int y, int z, int salt)
        {
            ulong h = 14695981039346656037UL;
            foreach (int n in new[] { map, x, y, z, salt })
            { for (int s = 0; s < 32; s += 8) { h = unchecked((h ^ (byte)(n >> s)) * 1099511628211UL); } }
            return h == 0 ? 1UL : h;
        }
        private static void Normals(IList<EnclosureColumn> columns, Dictionary<long, EnclosureColumn> lookup)
        {
            foreach (var c in columns)
            {
                foreach (var roof in c.Roofs)
                {
                    int n = RoofDelta(c, roof, 0, -1, lookup), s = RoofDelta(c, roof, 0, 1, lookup);
                    int e = RoofDelta(c, roof, 1, 0, lookup), w = RoofDelta(c, roof, -1, 0, lookup);
                    roof.Normal = n < 0 && s < 0 || e < 0 && w < 0 ? RoofNormal.GableRidge
                        : n > 0 && s > 0 || e > 0 && w > 0 ? RoofNormal.Valley
                        : Math.Abs(n - s) >= Math.Abs(e - w) && n != s ? (n < s ? RoofNormal.TiltN : RoofNormal.TiltS)
                        : e != w ? (e < w ? RoofNormal.TiltE : RoofNormal.TiltW) : RoofNormal.Flat;
                }
            }
        }
        private static int RoofDelta(EnclosureColumn c, RoofSurface roof, int dx, int dy, Dictionary<long, EnclosureColumn> lookup)
        {
            EnclosureColumn b; int delta = int.MaxValue;
            if (lookup.TryGetValue(Key(c.X + dx, c.Y + dy), out b))
            { foreach (var r in b.Roofs) { if (Math.Abs(r.Top - roof.Top) < Math.Abs((long)delta)) { delta = r.Top - roof.Top; } } }
            return delta == int.MaxValue ? 0 : delta;
        }
    }
}
