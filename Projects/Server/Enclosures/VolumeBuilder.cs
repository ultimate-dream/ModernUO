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
            public bool OpenSide, Exterior, ReachesExterior, Pinched, Threshold;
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
            // A sliver of air between finite wall pieces, or between a wall and its tile's edge, can
            // touch two spaces. No one can pass through it, so it never joins them: a pinched node
            // may belong to a room but conducts neither ownership nor exterior access.
            foreach (var n in nodes) { yield return 1; n.Pinched = IsPinched(n, lookup); n.Threshold = IsThreshold(n, lookup); }
            var queue = new Queue<int>();
            // A missing roof tile inside walls is not an open side to the street. Find
            // exterior sky horizontally at floor level, without stepping over a storey wall.
            // Each step is one a walker could take (knee height): sky over a sloping eave or a
            // roof rises a little per cell, and a looser limit let "exterior" climb the roof,
            // run along wall tops and drop into a slit between a wall and its roof inside.
            for (int i=0;i<nodes.Count;i++)
            { var n=nodes[i]; if (n.Span.Cap==EnclosureConstants.Sky&&n.Span.Boundary) { n.Exterior=true; queue.Enqueue(i); } }
            while (queue.Count>0)
            {
                yield return 1; var n=nodes[queue.Dequeue()];
                if (n.Pinched) { continue; }
                foreach (int j in n.Links)
                { var b=nodes[j]; if (!b.Exterior&&b.Span.Cap==EnclosureConstants.Sky&&Math.Abs((long)b.Span.Floor-n.Span.Floor)<=EnclosureConstants.ExteriorStepUp) { b.Exterior=true; queue.Enqueue(j); } }
            }
            for(int i=0;i<nodes.Count;i++)
            {
                var n=nodes[i];
                if (n.Span.Cap==EnclosureConstants.Sky||n.Pinched) { continue; }
                foreach (int j in n.Links)
                {
                    var b=nodes[j]; int lo=Math.Max(n.Span.Floor,b.Span.Floor),hi=Math.Min(n.Span.Cap,b.Span.Cap);
                    if (b.Exterior&&!b.Pinched&&CanStep(n.Span,b.Span)&&!OpeningAt(n.Region,lo,hi)&&!OpeningAt(b.Region,lo,hi))
                    {
                        // A doorway (an arch or door frame, with or without its door) onto the street
                        // does not open the room: only a side with no wall does (a porch, an arcade).
                        if (n.Threshold) { break; }
                        n.OpenSide=true;n.ReachesExterior=true;queue.Enqueue(i);break;
                    }
                }
            }
            // Exterior access is directed: walking down from a porch is possible,
            // but an overlapping air band above a high wall is not a step up.
            // Capped ownership links remain unchanged for galleries and atriums.
            // A threshold (a doorway or archway: a passable opening in a wall) ends the porch: the
            // room behind a doorless entrance is still a room, with the porch outside it.
            while(queue.Count>0)
            {
                yield return 1;var n=nodes[queue.Dequeue()];
                if(n.Pinched||n.Threshold) { continue; }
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
            // Rooms start from walkable air only: a supported floor (land or a walking surface) that
            // is not a sliver. Other air (a sliver, air over a wall top or a block, under an eave
            // beam) joins the room whose air it touches; air that touches none belongs to no room.
            // A ledge outside a wall under the eaves is not a tiny room, and a slit inside a wall is
            // no one's: neither may fence the rooms on either side (peeling, lighting).
            for (int i = 0; i < nodes.Count; i++)
            {
                if (seen[i] || nodes[i].Pinched || !nodes[i].Span.Supported || !RoomAir(nodes[i].Region,nodes[i].Span) || nodes[i].Span.Cap == EnclosureConstants.Sky) { continue; }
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
                    // Storeys are walkable floors: a sliver at a railing's foot or a wall's edge, or air
                    // over a counter's base or a wall top, is not a storey of the room.
                    if (!n.Pinched && a.Supported)
                    {
                        minFloor = Math.Min(minFloor, a.Floor); maxFloor = Math.Max(maxFloor, a.Floor);
                        minCap = Math.Min(minCap, a.Cap); maxCap = Math.Max(maxCap, a.Cap);
                    }
                    boundary |= a.Boundary;
                    id = Math.Min(id, Identity(map, n.Column.X * 22 + n.Region.X0, n.Column.Y * 22 + n.Region.Y0, a.Floor, 0));
                    if (n.Pinched) { continue; }
                    foreach (int k in n.Links)
                    {
                        // Open sky is a boundary, not a corridor joining unrelated buildings; and porch
                        // air (reaching the exterior) and the sheltered room behind its threshold are
                        // separate volumes. (Without a threshold between them they stay one: a gallery
                        // open to the sky above a closed orchestra is one atrium.)
                        if (!seen[k] && nodes[k].Span.Cap != EnclosureConstants.Sky
                            && (nodes[k].ReachesExterior == n.ReachesExterior || !n.Threshold && !nodes[k].Threshold))
                        { seen[k] = true; queue.Enqueue(k); }
                    }
                }
                int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
                foreach (int j in component)
                {
                    var n=nodes[j];var c=n.Column;
                    minX = Math.Min(minX, c.X); maxX = Math.Max(maxX, c.X); minY = Math.Min(minY, c.Y); maxY = Math.Max(maxY, c.Y);
                    // A reachable opening from the occupied base storey establishes
                    // a porch. A high ledge in the same air volume does not.
                    if(n.Span.Floor<=minFloor+EnclosureConstants.ExteriorStepUp&&n.ReachesExterior&&!n.Pinched) { openSide=true; } // the base storey: floors a step apart (a railing's foot) are one
                }
                // No space for a body under a ceiling anywhere (an eave strip along a wall, a niche,
                // the street under a wall top's overhang): not a room; it stays outdoors (open) or
                // unlabeled covered air.
                // Nor is one with less walkable floor under a ceiling than MinRoomTiles: the street
                // under a wall-walk's overhang, a void inside a wall's base.
                // A refinement (parentVolume: the authoritative rooms) keeps exactly the air the
                // authority labelled: a door's state may split a room, never unmake it.
                if (parentVolume != null)
                {
                    var seed = nodes[component[0]];
                    ulong authority = parentVolume(seed.Column.X * EnclosureConstants.Cells + seed.Region.X0, seed.Column.Y * EnclosureConstants.Cells + seed.Region.Y0, seed.Span.Floor);
                    if (authority == 0 || authority == ulong.MaxValue) { continue; }
                }
                bool sheltered = parentVolume != null; int floorCells = parentVolume != null ? int.MaxValue : 0;
                Func<int, int, EnclosureColumn> read = (x, y) => { EnclosureColumn c; return lookup.TryGetValue(Key(x, y), out c) ? c : null; };
                foreach (int j in component)
                {
                    yield return 1;
                    if (parentVolume != null) { break; }
                    var n = nodes[j];
                    if (n.Pinched || !n.Span.Supported || !Ceilinged(n.Column, n.Span)) { continue; }
                    floorCells += (n.Region.X1 - n.Region.X0) * (n.Region.Y1 - n.Region.Y0);
                    if (!sheltered && IsSheltered(n.Column, n.Region, n.Span, read)) { sheltered = true; }
                    if (sheltered && floorCells >= MinRoomTiles * EnclosureConstants.Cells * EnclosureConstants.Cells) { break; }
                }
                if (!sheltered) { continue; }
                // A closet behind a door is a room however small.
                if (floorCells < MinRoomTiles * EnclosureConstants.Cells * EnclosureConstants.Cells && (openSide || !Doored(component, nodes, barriers))) { continue; }
                var type = openSide ? (Math.Max(maxX - minX, maxY - minY) >= 14 && Math.Min(maxX - minX, maxY - minY) <= 4 ? VolumeType.Underpass : VolumeType.ArcadeOrPorch)
                    : maxFloor - minFloor >= EnclosureConstants.AtriumFloorDelta && maxCap == minCap ? VolumeType.AtriumOrMezzanine : VolumeType.EnclosedRoom;
                // Ordinary buildings keep one canopy across storage borders; only mega-canopies use chunk cuts.
                bool mega = (maxX-minX+1)*(maxY-minY+1) > 1024 || maxX-minX+1 > 64 || maxY-minY+1 > 64;
                var wingSeen = new HashSet<int>();
                var members = new HashSet<int>(component);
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
                        if (n.Pinched && k != j) { continue; }
                        foreach (int next in n.Links)
                        {
                            var nn = nodes[next];
                            if (nn.Span.Cap != EnclosureConstants.Sky && members.Contains(next) && (!mega || EnclosureConstants.ChunkOf(nn.Column.X) == cx && EnclosureConstants.ChunkOf(nn.Column.Y) == cy) && wingSeen.Add(next))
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
        // Clearance a passage needs on each side of a cell, in fine cells: narrower air is a sliver.
        public const int PassageClearance = 3;

        // Whether no cell of this node has open air at its height PassageClearance cells around it
        // (in its own tile or the next ones). Regions at least that wide inside are never pinched.
        private static bool IsPinched(Node n, Dictionary<long, EnclosureColumn> lookup)
        {
            return IsSliver(n.Column, n.Region, n.Span, (x, y) => { EnclosureColumn c; return lookup.TryGetValue(Key(x, y), out c) ? c : null; });
        }
        /// <summary>Whether this air is a sliver: no cell of it has open air at its height
        /// PassageClearance cells around it. read returns null for a column outside the build (open).</summary>
        public static bool IsSliver(EnclosureColumn column, CellRegion r, AirSpan span, Func<int, int, EnclosureColumn> read)
        {
            return !HasSquare(column, r, span, read, PassageClearance, false);
        }
        // Half the side, in fine cells, of the covered square a body needs: a room has at least one
        // walkable cell with that much covered air around it. Less is an eave strip or a niche.
        public const int ShelterClearance = 4;
        // Walkable floor under a ceiling a room needs at least, in tiles. Settable only so the
        // self-tests can check other rules on one-tile buildings; never changed in a bake.
        public static int MinRoomTiles = 2;
        /// <summary>Whether this air has space for a body under a ceiling (see ShelterClearance and
        /// Ceilinged).</summary>
        public static bool IsSheltered(EnclosureColumn column, CellRegion r, AirSpan span, Func<int, int, EnclosureColumn> read)
        {
            return Ceilinged(column, span) && HasSquare(column, r, span, read, ShelterClearance, true);
        }
        // A ceiling is a floor or a roof over the air (a slab whose height range holds the cap), or
        // the land over a cellar or a cave. The top of a wall overhanging the street is none.
        public static bool Ceilinged(EnclosureColumn column, AirSpan span)
        {
            if (span.Cap == EnclosureConstants.Sky) { return false; }
            foreach (var slab in column.Slabs) { if (span.Cap >= slab.Z - 2 && span.Cap <= slab.Top + 2) { return true; } }
            if (column.Land.HasValue)
            {
                var l = column.Land.Value;
                int lo = Math.Min(Math.Min(l.NorthWest, l.NorthEast), Math.Min(l.SouthEast, l.SouthWest));
                int hi = Math.Max(Math.Max(l.NorthWest, l.NorthEast), Math.Max(l.SouthEast, l.SouthWest));
                if (span.Cap >= lo - 2 && span.Cap <= hi) { return true; }
            }
            return false;
        }
        // Whether some cell of r has a (2P+1)^2 square around it of air overlapping span (covered
        // air only, when covered), in its own tile or the next ones.
        private static bool HasSquare(EnclosureColumn column, CellRegion r, AirSpan span, Func<int, int, EnclosureColumn> read, int P, bool covered)
        {
            const int N = EnclosureConstants.Cells;
            if (r.X1 - r.X0 >= 2 * P + 1 && r.Y1 - r.Y0 >= 2 * P + 1) { return true; }
            int w = r.X1 - r.X0 + 2 * P, h = r.Y1 - r.Y0 + 2 * P;
            // Open cells of the grown rectangle, then whether any cell's (2P+1)^2 square is all open.
            var open = new int[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int fx = column.X * N + r.X0 - P + x, fy = column.Y * N + r.Y0 - P + y;
                    int tx = FloorDiv(fx, N), ty = FloorDiv(fy, N);
                    EnclosureColumn c = tx == column.X && ty == column.Y ? column : read(tx, ty);
                    bool ok;
                    if (c == null) { ok = !covered; }
                    else
                    {
                        var cr = c.At(fx - tx * N, fy - ty * N); ok = false;
                        if (cr != null)
                        {
                            foreach (var b in cr.Air)
                            { if ((!covered || b.Cap != EnclosureConstants.Sky) && Math.Min(b.Cap, span.Cap) - Math.Max(b.Floor, span.Floor) >= EnclosureConstants.LinkOverlap) { ok = true; break; } }
                        }
                    }
                    open[(y + 1) * (w + 1) + x + 1] = (ok ? 1 : 0) + open[y * (w + 1) + x + 1] + open[(y + 1) * (w + 1) + x] - open[y * (w + 1) + x];
                }
            }
            int side = 2 * P + 1;
            for (int y = 0; y + side <= h; y++)
            {
                for (int x = 0; x + side <= w; x++)
                {
                    int sum = open[(y + side) * (w + 1) + x + side] - open[y * (w + 1) + x + side] - open[(y + side) * (w + 1) + x] + open[y * (w + 1) + x];
                    if (sum == side * side) { return true; }
                }
            }
            return false;
        }
        // A doorway: air in an opening (an arch, a window), or a tile with no wall at walking height
        // between two walls of one wall line (or door/arch frames), at most three tiles apart.
        private const int DoorwayTiles = 3;
        private static bool IsThreshold(Node n, Dictionary<long, EnclosureColumn> lookup)
        {
            int floor = n.Span.Floor;
            if (OpeningAt(n.Region, floor, Math.Min(n.Span.Cap, floor + EnclosureConstants.RoomClearance))) { return true; }
            foreach (var w in n.Column.Walls)
            {
                // Any air in a door or arch frame's tile is in the doorway.
                if ((w.Class == PieceClass.Opening || w.Class == PieceClass.Door) && w.Bottom <= floor + 4 && w.Top >= floor + 14) { return true; }
            }
            if (Walled(n.Column, floor, Facing.None)) { return false; }
            return Flanked(n.Column, floor, 1, 0, Facing.South, lookup) || Flanked(n.Column, floor, 0, 1, Facing.East, lookup);
        }
        // Walls on both sides along (dx,dy) within DoorwayTiles in all.
        private static bool Flanked(EnclosureColumn c, int floor, int dx, int dy, Facing run, Dictionary<long, EnclosureColumn> lookup)
        {
            int before = 0, after = 0;
            for (int k = 1; k <= DoorwayTiles && before == 0; k++)
            {
                EnclosureColumn o;
                if (!lookup.TryGetValue(Key(c.X - dx * k, c.Y - dy * k), out o)) { break; }
                if (Walled(o, floor, run)) { before = k; } else if (Walled(o, floor, Facing.None)) { break; }
            }
            if (before == 0) { return false; }
            for (int k = 1; k <= DoorwayTiles - before + 1 && after == 0; k++)
            {
                EnclosureColumn o;
                if (!lookup.TryGetValue(Key(c.X + dx * k, c.Y + dy * k), out o)) { break; }
                if (Walled(o, floor, run)) { after = k; } else if (Walled(o, floor, Facing.None)) { break; }
            }
            return after != 0;
        }
        // A wall-class piece covering walking height above floor: of the given run (any when None;
        // door and arch frames count for either run).
        private static bool Walled(EnclosureColumn c, int floor, Facing run)
        {
            foreach (var w in c.Walls)
            {
                if (w.Bottom > floor + 4 || w.Top < floor + 14) { continue; }
                if (run == Facing.None || w.Class == PieceClass.Opening || w.Class == PieceClass.Door) { return true; }
                bool alongX = w.Facing == Facing.North || w.Facing == Facing.South;
                if (alongX == (run == Facing.South)) { return true; }
            }
            return false;
        }
        // Whether a door (a door piece in a member's tile, or a closed door's edge barrier on a
        // member's air) opens onto this space.
        private static bool Doored(List<int> component, List<Node> nodes, IList<EdgeBarrier> barriers)
        {
            const int N = EnclosureConstants.Cells;
            foreach (int j in component)
            {
                var n = nodes[j];
                foreach (var w in n.Column.Walls) { if (w.Class == PieceClass.Door) { return true; } }
                int x0 = n.Column.X * N + n.Region.X0, x1 = n.Column.X * N + n.Region.X1, y0 = n.Column.Y * N + n.Region.Y0, y1 = n.Column.Y * N + n.Region.Y1;
                foreach (var b in barriers)
                {
                    if (b.Top <= n.Span.Floor || b.Bottom >= n.Span.Cap) { continue; }
                    if (b.Vertical ? b.X >= x0 && b.X <= x1 && b.Along1 > y0 && b.Along0 < y1 : b.Y >= y0 && b.Y <= y1 && b.Along1 > x0 && b.Along0 < x1) { return true; }
                }
            }
            return false;
        }
        private static int FloorDiv(int a, int b) { return a >= 0 ? a / b : -((-a + b - 1) / b); }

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
