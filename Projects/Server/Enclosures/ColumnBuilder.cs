using System;
using System.Collections.Generic;

namespace Uohd.Enclosures
{
    public static class ColumnBuilder
    {
        private const int N = EnclosureConstants.Cells;
        public static EnclosureColumn Build(ColumnInput input)
        {
            bool uniform = !input.Land.HasValue || input.Land.Value.NorthWest == input.Land.Value.NorthEast && input.Land.Value.NorthWest == input.Land.Value.SouthEast && input.Land.Value.NorthWest == input.Land.Value.SouthWest;
            foreach (var p in input.Pieces)
            {
                if (p.SubX != 0 || p.SubY != 0 || p.Shape != null && (p.Shape.Apertures.Length != 0 || p.Shape.Geometry != null&&!UniformSurface(p.Shape))) { uniform = false; break; }
                if (p.Shape != null && p.Shape.Footprint != null) { foreach (uint row in p.Shape.Footprint) { if (row != 0x3FFFFF) { uniform = false; break; } } }
            }
            var scratch = new Scratch();
            if (uniform)
            {
                var pieces = scratch.Pieces;
                if (input.Land.HasValue) { int top=input.Land.Value.NorthWest; pieces.Add(new ColumnInterval(GroundBottom(input,top),top,IntervalKind.Solid,false,true)); }
                var roofList = new List<RoofSurface>();
                var slabList = new List<RoofSurface>();
                foreach (var p in input.Pieces)
                {
                    Add(pieces,p,0,0,scratch.Spans);
                    var surface=new RoofSurface {Z=p.Z,Top=p.Top,Graphic=p.Graphic};
                    bool roof=p.Roof||p.Shape!=null&&p.Shape.Class==PieceClass.Roof;
                    if(roof) { roofList.Add(surface); }
                    if(roof||p.Surface||p.Shape!=null&&p.Shape.Class==PieceClass.Floor) { slabList.Add(surface); }
                }
                Profile(scratch);
                var region = Region(scratch.Intervals.ToArray(), scratch.Air.ToArray()); region.X1=N; region.Y1=N;
                return new EnclosureColumn { X=input.X,Y=input.Y,Land=input.Land,Regions=new[] { region },Roofs=roofList.ToArray(),Slabs=slabList.ToArray(),Walls=WallsOf(input) };
            }
            // Most of a tile's 22 x 22 cells share a few profiles (a wall's thickness, the floor
            // beside it), so each cell records which distinct profile it has, and only the
            // rectangles' first cells get a region of their own, as before.
            var cells = new int[N * N];
            var roofs = new List<RoofSurface>();
            var slabs = new List<RoofSurface>();
            foreach (var p in input.Pieces)
            {
                bool roof=p.Roof||p.Shape!=null&&p.Shape.Class==PieceClass.Roof;
                var surface=new RoofSurface {Z=p.Z,Top=p.Top,Graphic=p.Graphic};
                if(roof) { roofs.Add(surface); }
                if(roof||p.Surface||p.Shape!=null&&p.Shape.Class==PieceClass.Floor) { slabs.Add(surface); }
            }
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    var pieces = scratch.Pieces; pieces.Clear();
                    if (input.Land.HasValue)
                    { int top=input.Land.Value.HeightAt(x + 0.5, y + 0.5); pieces.Add(new ColumnInterval(GroundBottom(input,top), top, IntervalKind.Solid,false,true)); }
                    foreach (var p in input.Pieces) { Add(pieces, p, x, y, scratch.Spans); }
                    Profile(scratch);
                    cells[y * N + x] = scratch.Distinct();
                }
            }
            // Rectangles preserve every footprint cell while keeping ordinary floors one node.
            var used = new bool[N * N];
            var regions = new List<CellRegion>();
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    if (used[y * N + x]) { continue; }
                    int r = cells[y * N + x];
                    int x1 = x + 1, y1 = y + 1;
                    while (x1 < N && !used[y * N + x1] && r == cells[y * N + x1]) { x1++; }
                    bool extend = true;
                    while (y1 < N && extend)
                    {
                        for (int xx = x; xx < x1; xx++)
                        { if (used[y1 * N + xx] || r != cells[y1 * N + xx]) { extend = false; break; } }
                        if (extend) { y1++; }
                    }
                    var region = Region(scratch.IntervalsOf[r], scratch.AirOf[r]);
                    region.X0 = x; region.Y0 = y; region.X1 = x1; region.Y1 = y1;
                    for (int yy = y; yy < y1; yy++) { for (int xx = x; xx < x1; xx++) { used[yy * N + xx] = true; } }
                    regions.Add(region);
                }
            }
            return new EnclosureColumn { X = input.X, Y = input.Y, Land = input.Land, Regions = regions.ToArray(), Roofs = roofs.ToArray(),Slabs=slabs.ToArray(),Walls=WallsOf(input) };
        }

        // Wall, opening and door pieces standing in this tile (finite offsets ignored): the
        // doorway detection in VolumeBuilder reads their facing.
        private static WallPiece[] WallsOf(ColumnInput input)
        {
            var list = new List<WallPiece>();
            foreach (var p in input.Pieces)
            {
                var s = p.Shape;
                if (s == null || p.SubX != 0 || p.SubY != 0) { continue; }
                if (s.Class != PieceClass.Wall && s.Class != PieceClass.Opening && s.Class != PieceClass.Door && s.Class != PieceClass.LowWall) { continue; }
                list.Add(new WallPiece { Facing = s.Facing, Class = s.Class, Bottom = p.Z, Top = p.Top });
            }
            return list.ToArray();
        }

        // Land is solid ground down to the world's bottom, except over a cellar: a supporting floor
        // at least a room's height below the land surface in the same tile (the tavern at
        // 1607-1631,1575-1591 has its cellar at -20 under a land floor at 0). There the land is the
        // cellar's ceiling slab and the air under it is the cellar.
        private const int LandSlab = 1;
        private static int GroundBottom(ColumnInput input, int landTop)
        {
            foreach (var p in input.Pieces)
            {
                bool floor = p.Surface || p.Shape != null && (p.Shape.Class == PieceClass.Floor || p.Shape.GameplaySurface);
                if (floor && p.Shape?.Class != PieceClass.Roof && p.Top <= landTop - EnclosureConstants.RoomClearance - LandSlab && p.Top >= landTop - 64)
                { return landTop - LandSlab; }
            }
            return EnclosureConstants.Below;
        }

        private static bool UniformSurface(StructuralShape shape)
        {
            if(!shape.GameplaySurface) { return false; }
            foreach(var part in shape.Geometry.Parts)
                if(part.Kind==Uohd.World.ShapeIntervalKind.Solid&&part.Cells==null&&part.Prism==null&&part.Polygon==null
                    &&part.X0<=0&&part.Y0<=0&&part.X1>=N&&part.Y1>=N) { return true; }
            return false;
        }

        private static void Add(List<ColumnInterval> list, StructuralPiece p, int x, int y, List<Uohd.World.ShapeColumnSpan> spans)
        {
            var s = p.Shape;
            if (p.Open && (p.Door || s != null && s.Class == PieceClass.Door)) { return; }
            if (s != null && (s.Class == PieceClass.None || s.Class == PieceClass.Light)) { return; }
            if (s == null && !p.Surface && !p.Wall && !p.Roof && !p.Door) { return; }
            x -= p.SubX; y -= p.SubY;
            if(s!=null && s.Geometry!=null)
            {
                spans.Clear();
                s.Geometry.AppendColumn(x,y,spans);
                foreach(var span in spans)
                {
                    if(s.GameplaySurface)
                    {
                        if(span.Kind==Uohd.World.ShapeIntervalKind.Solid)
                        { list.Add(new ColumnInterval(p.Z,p.Top,IntervalKind.Solid,false,true));break; }
                        continue;
                    }
                    IntervalKind k;
                    switch(span.Kind)
                    {
                        case Uohd.World.ShapeIntervalKind.Solid:k=IntervalKind.Solid;break;
                        case Uohd.World.ShapeIntervalKind.Opening:k=IntervalKind.Opening;break;
                        case Uohd.World.ShapeIntervalKind.LowWall:k=IntervalKind.LowWall;break;
                        case Uohd.World.ShapeIntervalKind.SeeThrough:k=IntervalKind.SeeThrough;break;
                        default:continue;
                    }
                    const int unit=Uohd.World.ShapeGeometry.Unit;
                    int lo=span.Bottom/unit;if(span.Bottom<0&&span.Bottom%unit!=0) { lo--; }
                    int hi=span.Top/unit;if(span.Top>0&&span.Top%unit!=0) { hi++; }
                    list.Add(new ColumnInterval(p.Z+lo,p.Z+hi,k,span.Passable,span.Support));
                }
                return;
            }
            if (x < 0 || x >= N || y < 0 || y >= N || s != null && s.Footprint != null && (s.Footprint[y] & (1u << x)) == 0) { return; }
            int top = p.Top;
            if (top < p.Z) { throw new ArgumentException("Piece top is below its base."); }
            var kind = s != null && s.Class == PieceClass.LowWall ? IntervalKind.LowWall
                : s != null && s.Class == PieceClass.SeeThrough ? IntervalKind.SeeThrough : IntervalKind.Solid;
            if (s != null && s.Class == PieceClass.Opening)
            {
                var holes = new List<ColumnInterval>();
                foreach (var a in s.Apertures)
                {
                    int along = s.Facing == Facing.North || s.Facing == Facing.South ? x : y;
                    if (along >= a.Start && along < a.End)
                    { holes.Add(new ColumnInterval(Math.Max(p.Z, p.Z + a.Sill), Math.Min(top, p.Z + a.Lintel), IntervalKind.Opening, a.Passable)); }
                }
                holes.Sort((a, b) => a.Bottom.CompareTo(b.Bottom));
                int z = p.Z;
                foreach (var h in holes)
                {
                    if (h.Top <= h.Bottom || h.Top <= z) { continue; }
                    if (h.Bottom > z) { list.Add(new ColumnInterval(z, h.Bottom, IntervalKind.Solid)); }
                    list.Add(new ColumnInterval(Math.Max(z, h.Bottom), h.Top, IntervalKind.Opening, h.Passable)); z = h.Top;
                }
                if (z < top) { list.Add(new ColumnInterval(z, top, IntervalKind.Solid)); }
                return;
            }
            list.Add(new ColumnInterval(p.Z, top, kind,false,p.Surface||p.Roof||s!=null&&(s.Class==PieceClass.Floor||s.Class==PieceClass.Roof)));
        }

        // Source adapters supply owner-column inputs. Translate every finite
        // neighboring instance whose bounds actually reach this target column.
        public static ColumnInput Gather(int x,int y,Func<int,int,ColumnInput> read)
        {
            var own=read(x,y);
            if(own==null) { return null; }
            var result=new ColumnInput {X=x,Y=y,Land=own.Land};
            result.Pieces.AddRange(own.Pieces);
            int reach=Uohd.World.Shapes.GeometryTileReach;
            for(int dy=-reach;dy<=reach;dy++) for(int dx=-reach;dx<=reach;dx++)
            {
                if(dx==0&&dy==0) { continue; }
                var column=read(x+dx,y+dy);if(column==null) { continue; }
                foreach(var piece in column.Pieces)
                {
                    int sx=piece.SubX+dx*N,sy=piece.SubY+dy*N;
                    if(!Touches(piece,sx,sy)) { continue; }
                    result.Pieces.Add(new StructuralPiece {Graphic=piece.Graphic,X=piece.X,Y=piece.Y,Z=piece.Z,Height=piece.Height,
                        Bridge=piece.Bridge,Roof=piece.Roof,Surface=piece.Surface,Wall=piece.Wall,Door=piece.Door,Open=piece.Open,
                        SubX=sx,SubY=sy,Shape=piece.Shape});
                }
            }
            return result;
        }

        private static bool Touches(StructuralPiece piece,int sx,int sy)
        {
            var geometry=piece.Shape==null?null:piece.Shape.Geometry;
            if(geometry==null) { return sx<N&&sx+N>0&&sy<N&&sy+N>0; }
            foreach(var part in geometry.Parts)
            { if(part.Kind!=Uohd.World.ShapeIntervalKind.None&&part.X0+sx<N&&part.X1+sx>0&&part.Y0+sy<N&&part.Y1+sy>0) { return true; } }
            return false;
        }

        public static EnclosureColumn[] BuildRegion(IList<ColumnInput> owners)
        {
            var source=new Dictionary<Tuple<int,int>,ColumnInput>();var targets=new HashSet<Tuple<int,int>>();
            foreach(var column in owners)
            { var key=Tuple.Create(column.X,column.Y);source.Add(key,column);targets.Add(key); }
            int reach=Uohd.World.Shapes.GeometryTileReach;
            foreach(var column in owners) foreach(var piece in column.Pieces)
                for(int dy=-reach;dy<=reach;dy++) for(int dx=-reach;dx<=reach;dx++)
                    if(Touches(piece,piece.SubX-dx*N,piece.SubY-dy*N)) targets.Add(Tuple.Create(column.X+dx,column.Y+dy));
            var ordered=new List<Tuple<int,int>>(targets);ordered.Sort((a,b)=>a.Item1!=b.Item1?a.Item1.CompareTo(b.Item1):a.Item2.CompareTo(b.Item2));
            var result=new List<EnclosureColumn>();
            foreach(var target in ordered)
            {
                ColumnInput own;
                var empty=source.TryGetValue(target,out own)?own:new ColumnInput {X=target.Item1,Y=target.Item2};
                result.Add(Build(Gather(target.Item1,target.Item2,(x,y)=>
                {
                    ColumnInput found;
                    return source.TryGetValue(Tuple.Create(x,y),out found)?found:x==target.Item1&&y==target.Item2?empty:null;
                })));
            }
            return result.ToArray();
        }

        private struct AirShape { public int Floor, Cap; public bool Supported; }

        // One Build's working lists, reused for each of its cells (the baker builds columns on
        // several threads, so they are not static), and the distinct cell profiles seen so far.
        private sealed class Scratch
        {
            public readonly List<ColumnInterval> Pieces = new List<ColumnInterval>(), Intervals = new List<ColumnInterval>();
            public readonly List<Uohd.World.ShapeColumnSpan> Spans = new List<Uohd.World.ShapeColumnSpan>();
            public readonly List<int> Cuts = new List<int>();
            public readonly List<AirShape> Air = new List<AirShape>();
            public readonly List<ColumnInterval[]> IntervalsOf = new List<ColumnInterval[]>();
            public readonly List<AirShape[]> AirOf = new List<AirShape[]>();
            // Profile hash -> the latest distinct profile with it; NextSameHash chains the earlier ones.
            private readonly Dictionary<ulong, int> _byHash = new Dictionary<ulong, int>();
            private readonly List<int> _nextSameHash = new List<int>();

            // The index of the profile just computed among the distinct ones, adding it if new.
            // Equal intervals and air are what the region merge compares. (On sloped land nearly
            // every cell differs, so this is a hash lookup, not a scan.)
            public int Distinct()
            {
                ulong hash = Hash();
                int head;
                bool known = _byHash.TryGetValue(hash, out head);
                for (int i = known ? head : -1; i >= 0; i = _nextSameHash[i])
                {
                    if (SameProfile(IntervalsOf[i], AirOf[i])) { return i; }
                }
                IntervalsOf.Add(Intervals.ToArray()); AirOf.Add(Air.ToArray());
                _nextSameHash.Add(known ? head : -1);
                _byHash[hash] = IntervalsOf.Count - 1;
                return IntervalsOf.Count - 1;
            }

            private ulong Hash()
            {
                unchecked
                {
                    ulong hash = 14695981039346656037UL;
                    foreach (var a in Intervals)
                    {
                        hash = (hash ^ (uint)a.Bottom) * 1099511628211UL; hash = (hash ^ (uint)a.Top) * 1099511628211UL;
                        hash = (hash ^ (uint)((int)a.Kind << 2 | (a.Passable ? 2 : 0) | (a.Support ? 1 : 0))) * 1099511628211UL;
                    }
                    foreach (var a in Air)
                    {
                        hash = (hash ^ (uint)a.Floor) * 1099511628211UL; hash = (hash ^ (uint)a.Cap) * 1099511628211UL;
                        hash = (hash ^ (a.Supported ? 1UL : 0UL)) * 1099511628211UL;
                    }
                    return hash;
                }
            }

            private bool SameProfile(ColumnInterval[] intervals, AirShape[] air)
            {
                if (intervals.Length != Intervals.Count || air.Length != Air.Count) { return false; }
                for (int i = 0; i < air.Length; i++)
                {
                    var a = air[i]; var b = Air[i];
                    if (a.Floor != b.Floor || a.Cap != b.Cap || a.Supported != b.Supported) { return false; }
                }
                for (int i = 0; i < intervals.Length; i++)
                {
                    var a = intervals[i]; var b = Intervals[i];
                    if (a.Bottom != b.Bottom || a.Top != b.Top || a.Kind != b.Kind || a.Passable != b.Passable || a.Support != b.Support) { return false; }
                }
                return true;
            }
        }

        // A region of its own: callers fill in each air span's volume, so regions never share them.
        private static CellRegion Region(ColumnInterval[] intervals, AirShape[] air)
        {
            var region = new CellRegion { Intervals = (ColumnInterval[])intervals.Clone(), Air = new AirSpan[air.Length] };
            for (int i = 0; i < air.Length; i++) { region.Air[i] = new AirSpan { Floor = air[i].Floor, Cap = air[i].Cap, Supported = air[i].Supported }; }
            return region;
        }

        // The vertical profile of scratch.Pieces into scratch.Intervals and scratch.Air.
        private static void Profile(Scratch scratch)
        {
            var pieces = scratch.Pieces;
            var zs = scratch.Cuts; zs.Clear();
            zs.Add(EnclosureConstants.Below); zs.Add(EnclosureConstants.Sky);
            foreach (var p in pieces) { zs.Add(p.Bottom); zs.Add(p.Top); }
            zs.Sort();
            int distinct = 0;
            for (int i = 0; i < zs.Count; i++) { if (i == 0 || zs[i] != zs[distinct - 1]) { zs[distinct++] = zs[i]; } }
            zs.RemoveRange(distinct, zs.Count - distinct);
            var intervals = scratch.Intervals; intervals.Clear();
            for (int i = 0; i < zs.Count - 1; i++)
            {
                int lo = zs[i], hi = zs[i + 1];
                IntervalKind kind = IntervalKind.Air;
                bool passable = true;
                foreach (var p in pieces)
                {
                    if (p.Bottom <= lo && p.Top >= hi && Rank(p.Kind) > Rank(kind)) { kind = p.Kind; }
                    if (p.Bottom <= lo && p.Top >= hi && p.Kind == IntervalKind.Opening && !p.Passable) { passable = false; }
                }
                passable = kind == IntervalKind.Opening && passable;
                bool sheet = false;
                foreach (var p in pieces)
                { if (p.Kind == IntervalKind.Solid && p.Bottom == lo && p.Top == lo) { sheet = true; break; } }
                if (sheet && (kind == IntervalKind.Solid || intervals.Count > 0 && intervals[intervals.Count - 1].Kind == IntervalKind.Solid && intervals[intervals.Count - 1].Top == lo)) { sheet = false; }
                if (sheet) { intervals.Add(new ColumnInterval(lo, lo, IntervalKind.Solid)); }
                if (!sheet && intervals.Count > 0 && intervals[intervals.Count - 1].Kind == kind && intervals[intervals.Count - 1].Passable == passable && intervals[intervals.Count - 1].Top == lo)
                { var last = intervals[intervals.Count - 1]; last.Top = hi; intervals[intervals.Count - 1] = last; }
                else { intervals.Add(new ColumnInterval(lo, hi, kind, passable)); }
            }
            var air = scratch.Air; air.Clear();
            int start = EnclosureConstants.Below;
            bool open = false;
            foreach (var p in intervals)
            {
                if (p.Kind != IntervalKind.Solid && p.Kind != IntervalKind.LowWall)
                { if (!open) { start = p.Bottom; open = true; } }
                else if (open) { air.Add(new AirShape { Floor = start, Cap = p.Bottom, Supported = Supported(pieces, start) }); open = false; }
            }
            if (open) { air.Add(new AirShape { Floor = start, Cap = EnclosureConstants.Sky, Supported = Supported(pieces, start) }); }
        }

        private static bool Supported(List<ColumnInterval> pieces, int height)
        { foreach (var piece in pieces) { if (piece.Support && piece.Top == height) { return true; } } return false; }
        private static int Rank(IntervalKind k) { return k == IntervalKind.Solid ? 4 : k == IntervalKind.LowWall ? 3 : k == IntervalKind.SeeThrough ? 2 : k == IntervalKind.Opening ? 1 : 0; }
    }
}
