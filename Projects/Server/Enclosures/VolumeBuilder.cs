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
            // StoreyCut: walkable from an open side, but more than a porch's steps above or below it
            // (ExteriorReach); Part: its connected covered air out of every porch's reach, up to a threshold.
            public bool StoreyCut;
            public int PorchFloor, Part = -1;
        }
        private static long Key(int x, int y) { return ((long)x << 32) | (uint)y; }

        // How far exterior access climbs or descends from its open side: a porch's own steps, not a storey.
        private const int ExteriorReach = EnclosureConstants.RoomClearance - 4;

        // Whether two touching air nodes are one volume. Air of one kind joins (porch, sheltered, or
        // cut off a storey from a porch); a threshold separates kinds. Without a threshold, covered
        // air joins the porch it touches when its lowest storey is the porch's own, or opens up past
        // the porch's floor (a gallery open to the sky over a closed orchestra is one atrium); with a
        // ceiling of its own a storey off the porch it is a room (Luna's hall under its upper floor's
        // open loggia, whose stair comes up beside it).
        private static bool Joins(Node a, Node b, int[] partFloor, int[] partCap, bool[] partCut)
        {
            if (a.ReachesExterior == b.ReachesExterior && a.StoreyCut == b.StoreyCut) { return true; }
            if (a.Threshold || b.Threshold) { return false; }
            if (a.ReachesExterior == b.ReachesExterior) { return true; } // sheltered and cut: no porch between
            var porch = a.ReachesExterior ? a : b; var other = a.ReachesExterior ? b : a;
            // Air no porch walks into joins whatever porch it touches (a hall seen through an arch).
            if (other.Part < 0 || !partCut[other.Part]) { return true; }
            return Math.Abs((long)partFloor[other.Part] - porch.PorchFloor) <= ExteriorReach
                || partCap[other.Part] > porch.PorchFloor + ExteriorReach;
        }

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
                        n.OpenSide=true;n.ReachesExterior=true;n.PorchFloor=n.Span.Floor;queue.Enqueue(i);break;
                    }
                }
            }
            // Exterior access is directed: walking down from a porch is possible,
            // but an overlapping air band above a high wall is not a step up.
            // Capped ownership links remain unchanged for galleries and atriums.
            // A threshold (a doorway or archway: a passable opening in a wall) ends the porch: the
            // room behind a doorless entrance is still a room, with the porch outside it.
            // Exterior access stays within ExteriorReach of its open side: the colonnade's stair up
            // to Luna's upper floor, and that floor's stair down into the hall, made all three one
            // porch. Air walkable from a porch but a storey off it is StoreyCut.
            while(queue.Count>0)
            {
                yield return 1;var n=nodes[queue.Dequeue()];
                if(n.Pinched||n.Threshold) { continue; }
                foreach(int j in n.AccessFrom)
                {
                    var b=nodes[j];
                    if(b.Span.Cap!=EnclosureConstants.Sky&&!b.ReachesExterior&&Math.Abs((long)b.Span.Floor-n.PorchFloor)<=ExteriorReach)
                    { b.ReachesExterior=true;b.PorchFloor=n.PorchFloor;queue.Enqueue(j); }
                }
            }
            for(int i=0;i<nodes.Count;i++) { if(nodes[i].ReachesExterior) { queue.Enqueue(i); } }
            while(queue.Count>0)
            {
                yield return 1;var n=nodes[queue.Dequeue()];
                if(n.Pinched||n.Threshold) { continue; }
                foreach(int j in n.AccessFrom)
                {
                    var b=nodes[j];
                    if(b.Span.Cap!=EnclosureConstants.Sky&&!b.ReachesExterior&&!b.StoreyCut) { b.StoreyCut=true;queue.Enqueue(j); }
                }
            }
            // Parts: connected covered air out of every porch's reach (sheltered or cut, up to a threshold), with its lowest walkable floor and the ceiling over most of
            // that lowest storey (a stairwell's rising air beside a hall is not the hall's ceiling).
            var partFloors=new List<int>(); var partCaps=new List<int>(); var partCuts=new List<bool>(); var cutMembers=new List<int>();
            for(int i=0;i<nodes.Count;i++)
            {
                if(nodes[i].ReachesExterior||nodes[i].Part>=0||nodes[i].Span.Cap==EnclosureConstants.Sky) { continue; }
                int part=partFloors.Count,low=int.MaxValue; bool cut=false; cutMembers.Clear();
                nodes[i].Part=part; queue.Enqueue(i);
                while(queue.Count>0)
                {
                    yield return 1;int at=queue.Dequeue();var n=nodes[at];cutMembers.Add(at);cut|=n.StoreyCut;
                    if(n.Pinched||n.Threshold) { continue; }
                    if(n.Span.Supported) { low=Math.Min(low,n.Span.Floor); }
                    foreach(int k in n.Links)
                    { var b=nodes[k]; if(!b.ReachesExterior&&b.Part<0&&b.Span.Cap!=EnclosureConstants.Sky) { b.Part=part;queue.Enqueue(k); } }
                }
                var area=new Dictionary<int,int>();
                foreach(int j in cutMembers)
                {
                    var q=nodes[j];
                    if(q.Pinched||!q.Span.Supported||q.Span.Floor>low+EnclosureConstants.ExteriorStepUp) { continue; }
                    area.TryGetValue(q.Span.Cap,out int had); area[q.Span.Cap]=had+(q.Region.X1-q.Region.X0)*(q.Region.Y1-q.Region.Y0);
                }
                int cap=int.MinValue,most=-1;
                foreach(var e in area) { if(e.Value>most||e.Value==most&&e.Key>cap) { cap=e.Key;most=e.Value; } }
                partFloors.Add(low); partCaps.Add(cap); partCuts.Add(cut);
            }
            var partFloor=partFloors.ToArray(); var partCap=partCaps.ToArray(); var partCut=partCuts.ToArray();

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
                        if (!seen[k] && nodes[k].Span.Cap != EnclosureConstants.Sky && Joins(n, nodes[k], partFloor, partCap, partCut))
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
                // A body stands only on a tile no wall holds: air whose every tile is a wall's, the
                // gap inside a double wall, is a void in the wall, no room (Zento's long north wall
                // fenced its house's veranda off as a foreign room's eave).
                if (parentVolume == null && !Standable(component, nodes)) { continue; }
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
        // between two walls of one wall line (or door/arch frames), at most three tiles apart, or
        // five where solid wall runs on at both sides: a house's wide entrance (Zento's open
        // fronts), not the gap between two pillars of a colonnade.
        private const int DoorwayTiles = 3, WideDoorwayTiles = 5, WallRunTiles = 3;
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
        // Walls on both sides along (dx,dy) within DoorwayTiles in all, or WideDoorwayTiles between
        // runs of wall WallRunTiles long that open onto the sky: a house's wide entrance from the
        // street (Zento), not a passage under one roof (Castle Britain's upper corridor, whose
        // five-tile ends between its rooms are open plan).
        private static bool Flanked(EnclosureColumn c, int floor, int dx, int dy, Facing run, Dictionary<long, EnclosureColumn> lookup)
        {
            int before = Reach(c, floor, -dx, -dy, run, lookup, WideDoorwayTiles);
            if (before == 0) { return false; }
            int after = Reach(c, floor, dx, dy, run, lookup, WideDoorwayTiles - before + 1);
            if (after == 0) { return false; }
            if (before + after - 1 <= DoorwayTiles) { return true; }
            return Run(c, floor, -dx, -dy, before, run, lookup) >= WallRunTiles && Run(c, floor, dx, dy, after, run, lookup) >= WallRunTiles
                && SkyAcross(c, floor, dy, dx, lookup);
        }
        // How far across a wide opening the sky may be and still make it an entrance, in tiles.
        private const int EntranceSkyTiles = 2;
        // Whether air at FLOOR opens to the sky in C or within EntranceSkyTiles of it either way
        // along (px,py), across the wall's line; a tile outside the build counts as open.
        private static bool SkyAcross(EnclosureColumn c, int floor, int px, int py, Dictionary<long, EnclosureColumn> lookup)
        {
            for (int k = -EntranceSkyTiles; k <= EntranceSkyTiles; k++)
            {
                EnclosureColumn o;
                if (!lookup.TryGetValue(Key(c.X + px * k, c.Y + py * k), out o)) { return true; }
                foreach (var r in o.Regions)
                {
                    foreach (var a in r.Air)
                    {
                        if (a.Cap == EnclosureConstants.Sky && a.Floor <= floor + EnclosureConstants.ExteriorStepUp && a.Floor >= floor - EnclosureConstants.RoomClearance) { return true; }
                    }
                }
            }
            return false;
        }
        // Tiles along (dx,dy) to the first wall of the run, 0 when another wall or the edge comes first.
        private static int Reach(EnclosureColumn c, int floor, int dx, int dy, Facing run, Dictionary<long, EnclosureColumn> lookup, int most)
        {
            for (int k = 1; k <= most; k++)
            {
                EnclosureColumn o;
                if (!lookup.TryGetValue(Key(c.X + dx * k, c.Y + dy * k), out o)) { return 0; }
                if (InLine(c, floor, dx, dy, k, run, lookup)) { return k; }
                if (Walled(o, floor, Facing.None)) { return 0; }
            }
            return 0;
        }
        // How many tiles of the run's wall follow on from FROM along (dx,dy), up to WallRunTiles.
        private static int Run(EnclosureColumn c, int floor, int dx, int dy, int from, Facing run, Dictionary<long, EnclosureColumn> lookup)
        {
            int length = 0;
            for (int k = from; length < WallRunTiles; k++, length++)
            {
                EnclosureColumn o;
                if (!InLine(c, floor, dx, dy, k, run, lookup)) { break; }
            }
            return length;
        }
        // Whether the tile K steps along (dx,dy) holds the run's wall: a wall piece of the run, or one
        // of any facing that the next tile along carries on, beside an arch under its lintel (Ter Mur's
        // walls are drawn facing across the line they stand in; a crossing wall stops after one tile).
        private static bool InLine(EnclosureColumn c, int floor, int dx, int dy, int k, Facing run, Dictionary<long, EnclosureColumn> lookup)
        {
            EnclosureColumn o, next;
            if (!lookup.TryGetValue(Key(c.X + dx * k, c.Y + dy * k), out o)) { return false; }
            if (Walled(o, floor, run)) { return true; }
            return Lintel(c, floor) && Walled(o, floor, Facing.None) && lookup.TryGetValue(Key(c.X + dx * (k + 1), c.Y + dy * (k + 1)), out next)
                && Walled(next, floor, Facing.None);
        }
        // Wall over the head in the tile: an arch cut through a wall, under its lintel.
        private static bool Lintel(EnclosureColumn c, int floor)
        {
            foreach (var w in c.Walls)
            {
                if (w.Class == PieceClass.Wall && w.Bottom >= floor + 14 && w.Bottom <= floor + EnclosureConstants.RoomClearance + 8) { return true; }
            }
            return false;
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
        // Whether some walkable floor of the component lies on a tile with no wall piece standing
        // a body's height over it (doors and openings are passed through).
        private static bool Standable(List<int> component, List<Node> nodes)
        {
            foreach (int j in component)
            {
                var n = nodes[j];
                if (n.Pinched || !n.Span.Supported) { continue; }
                bool blocked = false;
                foreach (var w in n.Column.Walls)
                {
                    if (w.Class == PieceClass.Opening || w.Class == PieceClass.Door) { continue; }
                    if (w.Bottom <= n.Span.Floor + 4 && w.Top >= n.Span.Floor + 14) { blocked = true; break; }
                }
                if (!blocked) { return true; }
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
