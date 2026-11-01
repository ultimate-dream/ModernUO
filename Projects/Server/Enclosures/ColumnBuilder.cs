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
                if (p.SubX != 0 || p.SubY != 0 || p.Shape != null && (p.Shape.Apertures.Length != 0 || p.Shape.Geometry != null)) { uniform = false; break; }
                if (p.Shape != null && p.Shape.Footprint != null) { foreach (uint row in p.Shape.Footprint) { if (row != 0x3FFFFF) { uniform = false; break; } } }
            }
            if (uniform)
            {
                var pieces = new List<ColumnInterval>();
                if (input.Land.HasValue) { pieces.Add(new ColumnInterval(EnclosureConstants.Below,input.Land.Value.NorthWest,IntervalKind.Solid)); }
                var roofList = new List<RoofSurface>();
                foreach (var p in input.Pieces) { Add(pieces,p,0,0); if (p.Roof || p.Shape != null && p.Shape.Class == PieceClass.Roof) { roofList.Add(new RoofSurface { Z=p.Z,Top=p.Top,Graphic=p.Graphic }); } }
                var region = Profile(pieces); region.X1=N; region.Y1=N;
                return new EnclosureColumn { X=input.X,Y=input.Y,Land=input.Land,Regions=new[] { region },Roofs=roofList.ToArray() };
            }
            var cells = new CellRegion[N * N];
            var roofs = new List<RoofSurface>();
            foreach (var p in input.Pieces)
            {
                if (p.Roof || p.Shape != null && p.Shape.Class == PieceClass.Roof)
                { roofs.Add(new RoofSurface { Z = p.Z, Top = p.Top, Graphic = p.Graphic }); }
            }
            for (int y = 0; y < N; y++)
            {
                for (int x = 0; x < N; x++)
                {
                    var pieces = new List<ColumnInterval>();
                    if (input.Land.HasValue)
                    { pieces.Add(new ColumnInterval(EnclosureConstants.Below, input.Land.Value.HeightAt(x + 0.5, y + 0.5), IntervalKind.Solid)); }
                    foreach (var p in input.Pieces) { Add(pieces, p, x, y); }
                    cells[y * N + x] = Profile(pieces);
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
                    var r = cells[y * N + x];
                    int x1 = x + 1, y1 = y + 1;
                    while (x1 < N && !used[y * N + x1] && Same(r, cells[y * N + x1])) { x1++; }
                    bool extend = true;
                    while (y1 < N && extend)
                    {
                        for (int xx = x; xx < x1; xx++)
                        { if (used[y1 * N + xx] || !Same(r, cells[y1 * N + xx])) { extend = false; break; } }
                        if (extend) { y1++; }
                    }
                    r.X0 = x; r.Y0 = y; r.X1 = x1; r.Y1 = y1;
                    for (int yy = y; yy < y1; yy++) { for (int xx = x; xx < x1; xx++) { used[yy * N + xx] = true; } }
                    regions.Add(r);
                }
            }
            return new EnclosureColumn { X = input.X, Y = input.Y, Land = input.Land, Regions = regions.ToArray(), Roofs = roofs.ToArray() };
        }

        private static void Add(List<ColumnInterval> list, StructuralPiece p, int x, int y)
        {
            var s = p.Shape;
            if (p.Open && (p.Door || s != null && s.Class == PieceClass.Door)) { return; }
            if (s != null && (s.Class == PieceClass.None || s.Class == PieceClass.Light)) { return; }
            if (s == null && !p.Surface && !p.Wall && !p.Roof && !p.Door) { return; }
            x -= p.SubX; y -= p.SubY;
            if (x < 0 || x >= N || y < 0 || y >= N || s != null && s.Footprint != null && (s.Footprint[y] & (1u << x)) == 0) { return; }
            if(s!=null && s.Geometry!=null)
            {
                var spans=new List<Uohd.World.ShapeColumnSpan>();
                s.Geometry.AppendColumn(x,y,spans);
                foreach(var span in spans)
                {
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
                    list.Add(new ColumnInterval(p.Z+lo,p.Z+hi,k,span.Passable));
                }
                return;
            }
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
            list.Add(new ColumnInterval(p.Z, top, kind));
        }

        private static CellRegion Profile(List<ColumnInterval> pieces)
        {
            var cuts = new SortedSet<int> { EnclosureConstants.Below, EnclosureConstants.Sky };
            foreach (var p in pieces) { cuts.Add(p.Bottom); cuts.Add(p.Top); }
            var zs = new List<int>(cuts);
            var intervals = new List<ColumnInterval>();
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
            var air = new List<AirSpan>();
            int start = EnclosureConstants.Below;
            bool open = false;
            foreach (var p in intervals)
            {
                if (p.Kind != IntervalKind.Solid && p.Kind != IntervalKind.LowWall)
                { if (!open) { start = p.Bottom; open = true; } }
                else if (open) { air.Add(new AirSpan { Floor = start, Cap = p.Bottom }); open = false; }
            }
            if (open) { air.Add(new AirSpan { Floor = start, Cap = EnclosureConstants.Sky }); }
            return new CellRegion { Intervals = intervals.ToArray(), Air = air.ToArray() };
        }
        private static int Rank(IntervalKind k) { return k == IntervalKind.Solid ? 4 : k == IntervalKind.LowWall ? 3 : k == IntervalKind.SeeThrough ? 2 : k == IntervalKind.Opening ? 1 : 0; }
        private static bool Same(CellRegion a, CellRegion b)
        {
            if (a.Intervals.Length != b.Intervals.Length) { return false; }
            for (int i = 0; i < a.Intervals.Length; i++)
            {
                var x = a.Intervals[i]; var y = b.Intervals[i];
                if (x.Bottom != y.Bottom || x.Top != y.Top || x.Kind != y.Kind || x.Passable != y.Passable) { return false; }
            }
            return true;
        }
    }
}
