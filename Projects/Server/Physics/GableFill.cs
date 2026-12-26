// Gable and eave fill: exact solids closing the gap between the crown of a building's outer wall
// and the roof prisms over it. Classic gables are stepped courses (or nothing at all) under a
// roof whose finite skin sits several Z above the course tops; light and projectiles passed
// through that gap, and the 3D views showed it. One deterministic integer construction serves
// every consumer: client drawing and 3D lighting, and physics on the client and both servers.
// C# 7.3 (ServUO's language version), no dependencies beyond Shapes.
using System;
using System.Collections.Generic;

namespace Uohd.World
{
    /// <summary>A placed static for the fill's neighbourhood reads.</summary>
    public struct FillPiece
    {
        /// <summary>Graphic of the land surface; its Z is the land's average height.</summary>
        public const int Land = -1;
        public int Graphic, X, Y, Z;
        public FillPiece(int graphic, int x, int y, int z) { Graphic = graphic; X = x; Y = y; Z = z; }
    }

    /// <summary>One wall's fill, local to the wall's tile corner and Z (fixed-point, ShapeGeometry.Unit).</summary>
    public sealed class GableFillResult
    {
        public readonly ShapeGeometry Geometry;
        /// <summary>The roofs the fill closes under, relative to the wall: X, Y in tiles, Z in UO Z.</summary>
        public readonly FillPiece[] Roofs;
        /// <summary>Geometry.Parts[i] closes under Roofs[PartRoof[i]].</summary>
        public readonly int[] PartRoof;
        /// <summary>The wall runs north-south (along Y); otherwise west-east.</summary>
        public readonly bool AlongY;
        /// <summary>The wall's band across its run, in fine units from the tile corner.</summary>
        public readonly int Thickness0, Thickness1;
        /// <summary>The wall's crown above its own Z (its structural top): the fill starts there.</summary>
        public readonly int Crown;
        internal GableFillResult(ShapeGeometry geometry, FillPiece[] roofs, int[] partRoof, bool alongY, int t0, int t1, int crown)
        { Geometry = geometry; Roofs = roofs; PartRoof = partRoof; AlongY = alongY; Thickness0 = t0; Thickness1 = t1; Crown = crown; }
    }

    public sealed class GableFill
    {
        /// <summary>A roof further above a wall's crown than this belongs to another storey. A gable
        /// reaches its ridge: half a hall's width at three Z a tile (the Trinsic hall's is 27 Z).</summary>
        public const int Reach = 48;
        /// <summary>Fill solids sink this far (fixed-point) into the wall, so rounding leaves no seam.</summary>
        public const int Overlap = ShapeGeometry.Unit / 8;
        private const int U = ShapeGeometry.Unit;

        // Which pieces get a fill, by structure alone (orientation and band): cached per graphic.
        private struct Band { public bool Valid, AlongY; public int T0, T1, R0, R1; }
        private readonly Dictionary<int, Band> _bands = new Dictionary<int, Band>();
        private readonly Dictionary<Key, GableFillResult> _cache = new Dictionary<Key, GableFillResult>();
        private readonly List<FillPiece> _read = new List<FillPiece>();
        private readonly List<FillPiece> _walls = new List<FillPiece>();
        private readonly List<FillPiece> _roofs = new List<FillPiece>();
        private int[] _scratch = new int[64];

        public void Clear() { _cache.Clear(); _bands.Clear(); }

        /// <summary>
        /// The fill on top of `wall`, or null. `read(x, y, output)` appends the statics at a tile
        /// (and optionally a FillPiece.Land entry). A wall is filled when it is the top wall piece of
        /// its column (a short course only when it stands on another wall), carries no floor at its
        /// crown, stands at the outside of the roof canopy across its run (no roof two tiles out on
        /// one side: gable ends and eaves, never interior partitions), and has detailed roof prisms
        /// within Reach above its crown that come within the wall's thickness of it.
        /// </summary>
        public GableFillResult Get(FillPiece wall, Action<int, int, List<FillPiece>> read)
        {
            var structure = Shapes.GetStructure(wall.Graphic);
            if (!Fillable(structure)) { return null; }
            if (structure.Class == "roof") { return RoofEnd(wall, read); }
            var band = BandOf(wall.Graphic, structure);
            if (!band.Valid) { return null; }
            int crown = wall.Z + structure.Top;
            // The column: the wall must be its top piece, and no floor may rest on its crown.
            _read.Clear(); read(wall.X, wall.Y, _read);
            bool stacked = false;
            foreach (var p in _read)
            {
                if (p.Graphic == FillPiece.Land) { if (p.Z >= crown - 2) { return null; } continue; }
                if (p.Graphic == wall.Graphic && p.Z == wall.Z) { continue; }
                var other = Shapes.GetStructure(p.Graphic);
                if (other == null) { continue; }
                if (WallLike(other) || other.Class == "door")
                {
                    if (p.Z > wall.Z && p.Z <= crown + Reach) { return null; }
                    if (p.Z < wall.Z && p.Z + other.Top >= wall.Z - 1) { stacked = true; }
                }
                else if (other.Class == "floor" && p.Z >= crown - 2 && p.Z <= crown + Reach) { return null; }
            }
            if (structure.Class == "lowWall" && !stacked) { return null; }
            if (!AtCanopyEdge(wall, band.AlongY, crown, read)) { return null; }
            // The roofs that may close it.
            _roofs.Clear();
            int reach = Shapes.RoofTileReach + 1;
            for (int dy = -reach; dy <= reach; dy++)
                for (int dx = -reach; dx <= reach; dx++)
                {
                    _read.Clear(); read(wall.X + dx, wall.Y + dy, _read);
                    foreach (var p in _read)
                        if (p.Graphic != FillPiece.Land && p.Z > wall.Z && p.Z <= crown + Reach && RoofGeometry(p.Graphic) != null)
                            _roofs.Add(p);
                }
            if (_roofs.Count == 0) { return null; }
            _roofs.Sort(RoofOrder.Instance);
            return Cached(wall, band, structure.Top);
        }

        /// <summary>
        /// The open end of a roof over a lower one (a wing whose ridge runs in over the main roof, a
        /// T): nothing stands there on the map, since no wall is seen from the classic view. The end
        /// is closed from the lower roof's surface up to this one's underside. Across its run the
        /// roof ends where the next tile has no roof reaching it, only a lower one; where a wall
        /// stands or closes up there, it is that wall's gable.
        /// </summary>
        private GableFillResult RoofEnd(FillPiece roof, Action<int, int, List<FillPiece>> read)
        {
            var geometry = RoofGeometry(roof.Graphic);
            if (geometry == null) { return null; }
            bool alongX = false, alongY = false;
            foreach (var part in geometry.Parts)
                if (part.Prism != null) { alongX |= part.Prism.Lower[0] != 0; alongY |= part.Prism.Lower[1] != 0; }
            if (alongX == alongY) { return null; } // level, or a hip or valley: no end
            // A lower roof that carries on beneath this one covers its own storey: between them is
            // the open air over that roof, not the inside of a building.
            _read.Clear(); read(roof.X, roof.Y, _read);
            foreach (var p in _read)
                if (p.Graphic != FillPiece.Land && p.Z < roof.Z && p.Z >= roof.Z - Reach && RoofGeometry(p.Graphic) != null) { return null; }
            for (int side = -1; side <= 1; side += 2)
            {
                int dx = alongY ? side : 0, dy = alongY ? 0 : side;
                _read.Clear(); read(roof.X + dx, roof.Y + dy, _read);
                int gap = 0, lower = int.MaxValue;
                for (int run = 0; run <= Shapes.Cells; run += Shapes.Cells / 2)
                {
                    int x = alongY ? 11 + 11 * dx : run, y = alongY ? run : 11 + 11 * dy, next = int.MinValue;
                    foreach (var p in _read)
                    {
                        var other = p.Graphic == FillPiece.Land ? null : RoofGeometry(p.Graphic);
                        if (other != null) { next = Math.Max(next, At(other, x - 22 * dx, y - 22 * dy, p.Z, true)); }
                    }
                    int under = At(geometry, x, y, roof.Z, false);
                    if (next == int.MinValue || under == int.MaxValue) { continue; }
                    gap = Math.Max(gap, under - next); lower = Math.Min(lower, next);
                }
                if (gap <= 0 || gap > Reach * U || Walled(roof, dx, dy, lower, read)) { continue; }
                _roofs.Clear(); _roofs.Add(roof);
                int edge = side < 0 ? 0 : Shapes.Cells - EndThickness;
                return Cached(roof, new Band { Valid = true, AlongY = alongY, T0 = edge, T1 = edge + EndThickness, R0 = 0, R1 = Shapes.Cells },
                    (int)ShapeGeometry.FloorDiv(lower, U) - roof.Z);
            }
            return null;
        }

        // How thick a wall-less end is closed, in fine units: as a gable course.
        private const int EndThickness = 2;

        // A roof's underside (or top) at a point of its tile (in fine units), fixed-point.
        private static int At(ShapeGeometry roof, int x, int y, int z, bool top)
        {
            int best = top ? int.MinValue : int.MaxValue;
            foreach (var part in roof.Parts)
            {
                var prism = part.Prism;
                if (prism == null || !prism.ContainsXY(x * U, y * U)) { continue; }
                best = top ? Math.Max(best, z * U + prism.TopAt(x * U, y * U)) : Math.Min(best, z * U + prism.BottomAt(x * U, y * U));
            }
            return best;
        }

        // Whether a wall stands above the lower roof at the end (the tile itself and the ones on
        // either side of it), or one below closes up to the roof.
        private bool Walled(FillPiece roof, int dx, int dy, int lower, Action<int, int, List<FillPiece>> read)
        {
            for (int step = -1; step <= 1; step++)
            {
                _walls.Clear(); read(roof.X + step * dx, roof.Y + step * dy, _walls);
                foreach (var p in _walls)
                {
                    var s = p.Graphic == FillPiece.Land || p.Z > roof.Z + 3 ? null : Shapes.GetStructure(p.Graphic);
                    if (s != null && WallLike(s) && ((p.Z + s.Top) * U > lower || Fillable(s) && Get(p, read) != null)) { return true; }
                }
            }
            return false;
        }

        private GableFillResult Cached(FillPiece wall, Band band, int crown)
        {
            // Look the inputs up without allocating (physics queries this every step).
            int length = 3 + _roofs.Count * 4;
            if (_scratch.Length < length) { _scratch = new int[Math.Max(length, _scratch.Length * 2)]; }
            _scratch[0] = wall.Graphic; _scratch[1] = band.T0; _scratch[2] = crown;
            for (int i = 0; i < _roofs.Count; i++)
            {
                _scratch[3 + i * 4] = _roofs[i].Graphic; _scratch[4 + i * 4] = _roofs[i].X - wall.X;
                _scratch[5 + i * 4] = _roofs[i].Y - wall.Y; _scratch[6 + i * 4] = _roofs[i].Z - wall.Z;
            }
            var key = new Key(_scratch, length);
            GableFillResult result;
            if (_cache.TryGetValue(key, out result)) { return result; }
            result = Build(wall, band, crown, _roofs.ToArray());
            if (_cache.Count >= 4096) { _cache.Clear(); }
            _cache.Add(key.Copy(), result);
            return result;
        }

        /// <summary>Walls, windows and short courses, and roofs (for their ends); doors, see-through
        /// screens and posts are never filled.</summary>
        public static bool Fillable(Shapes.Structure structure)
        {
            return structure != null && structure.Top > 0
                && (structure.Class == "wall" || structure.Class == "opening" || structure.Class == "lowWall" || structure.Class == "roof");
        }

        private static bool WallLike(Shapes.Structure s)
        { return s.Class == "wall" || s.Class == "opening" || s.Class == "lowWall" || s.Class == "seeThrough"; }

        private static ShapeGeometry RoofGeometry(int graphic)
        {
            var s = Shapes.GetStructure(graphic);
            if (s == null || s.Class != "roof") { return null; }
            var g = Shapes.GetGeometry(graphic);
            return g != null && g.Detailed && g.RoofPitch >= 0 && g.Parts.Length > 0 ? g : null;
        }

        // Two tiles out across the run, on at least one side, no roof of this storey: the wall is at
        // the outside of its canopy. A partition has the same roof over both sides.
        private bool AtCanopyEdge(FillPiece wall, bool alongY, int crown, Action<int, int, List<FillPiece>> read)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                int x = wall.X + (alongY ? 2 * side : 0), y = wall.Y + (alongY ? 0 : 2 * side);
                _read.Clear(); read(x, y, _read);
                bool roof = false;
                foreach (var p in _read)
                    if (p.Graphic != FillPiece.Land && p.Z > wall.Z && p.Z <= crown + 2 * Reach && RoofGeometry(p.Graphic) != null) { roof = true; break; }
                if (!roof) { return true; }
            }
            return false;
        }

        // The wall's band from its structural cells: the most common row (or column) is its section,
        // the extent of its non-empty rows (or columns) its run. Squarish pieces are posts.
        private Band BandOf(int graphic, Shapes.Structure s)
        {
            Band band;
            if (_bands.TryGetValue(graphic, out band)) { return band; }
            band = ComputeBand(s.Cells);
            _bands[graphic] = band;
            return band;
        }

        internal static bool TryBand(uint[] cells, out bool alongY, out int t0, out int t1, out int r0, out int r1)
        {
            var band = ComputeBand(cells);
            alongY = band.AlongY; t0 = band.T0; t1 = band.T1; r0 = band.R0; r1 = band.R1;
            return band.Valid;
        }

        private static Band ComputeBand(uint[] cells)
        {
            var band = new Band();
            if (cells == null || cells.Length != Shapes.Cells) { return band; }
            var columns = new uint[Shapes.Cells];
            for (int y = 0; y < Shapes.Cells; y++)
                for (int x = 0; x < Shapes.Cells; x++)
                    if ((cells[y] & (1u << x)) != 0) { columns[x] |= 1u << y; }
            uint row = Mode(cells), column = Mode(columns);
            if (row == 0 || column == 0) { return band; }
            int rowLo, rowHi, colLo, colHi;
            Extent(row, out rowLo, out rowHi); Extent(column, out colLo, out colHi);
            int width = rowHi - rowLo, height = colHi - colLo;
            int runLo, runHi;
            if (width * 3 <= height * 2)
            {
                // North-south: the section is the common row, the run the extent of non-empty rows.
                Span(cells, out runLo, out runHi);
                band.AlongY = true; band.T0 = rowLo; band.T1 = rowHi;
            }
            else if (height * 3 <= width * 2)
            {
                Span(columns, out runLo, out runHi);
                band.AlongY = false; band.T0 = colLo; band.T1 = colHi;
            }
            else { return band; }
            band.R0 = runLo; band.R1 = runHi; band.Valid = runHi > runLo && band.T1 > band.T0;
            return band;
        }

        private static uint Mode(uint[] masks)
        {
            uint best = 0; int most = 0;
            for (int i = 0; i < masks.Length; i++)
            {
                if (masks[i] == 0) { continue; }
                int count = 0;
                for (int j = 0; j < masks.Length; j++) { if (masks[j] == masks[i]) { count++; } }
                if (count > most || count == most && masks[i] < best) { best = masks[i]; most = count; }
            }
            return best;
        }

        private static void Extent(uint mask, out int lo, out int hi)
        {
            lo = 0; while (lo < 32 && (mask & (1u << lo)) == 0) { lo++; }
            hi = 31; while (hi >= 0 && (mask & (1u << hi)) == 0) { hi--; }
            hi++;
        }

        private static void Span(uint[] masks, out int lo, out int hi)
        {
            lo = masks.Length; hi = 0;
            for (int i = 0; i < masks.Length; i++) { if (masks[i] != 0) { lo = Math.Min(lo, i); hi = Math.Max(hi, i + 1); } }
        }

        private struct Prism { public int Roof; public long[] Plane; public long Run0, Run1; }

        // Each roof prism that reaches the band closes the band's run under it, at its lower plane
        // extended across the wall (the plane continues a roof that stops at the wall face). Where
        // two roofs cover the same run, each keeps only where its plane is the lower one, so the
        // fill never rises through a roof skin. The fill starts Overlap below the crown.
        private static GableFillResult Build(FillPiece wall, Band band, int crown, FillPiece[] roofs)
        {
            long t0 = (long)band.T0 * U, t1 = (long)band.T1 * U;
            long contact = Math.Max(2, band.T1 - band.T0) * (long)U;
            long crownF = (long)crown * U;
            var prisms = new List<Prism>();
            for (int r = 0; r < roofs.Length; r++)
            {
                var geometry = RoofGeometry(roofs[r].Graphic);
                long ox = (long)(roofs[r].X - wall.X) * 22 * U, oy = (long)(roofs[r].Y - wall.Y) * 22 * U, oz = (long)(roofs[r].Z - wall.Z) * U;
                foreach (var part in geometry.Parts)
                {
                    var prism = part.Prism;
                    var material = geometry.Materials[part.MaterialIndex];
                    if (prism == null || !material.Collides || !material.Transmission.Dark
                        || part.Kind != ShapeIntervalKind.Solid && part.Kind != ShapeIntervalKind.LowWall) { continue; }
                    var polygon = new List<P>();
                    foreach (var v in prism.Footprint) { polygon.Add(new P(v[0] + ox, v[1] + oy)); }
                    // The part of the roof within the wall's thickness (plus contact) across the run.
                    polygon = Clip(polygon, band.AlongY ? -1 : 0, band.AlongY ? 0 : -1, -(t0 - contact));
                    polygon = Clip(polygon, band.AlongY ? 1 : 0, band.AlongY ? 0 : 1, t1 + contact);
                    if (polygon.Count < 3) { continue; }
                    long lo = long.MaxValue, hi = long.MinValue;
                    foreach (var p in polygon) { long u = band.AlongY ? p.Y : p.X; lo = Math.Min(lo, u); hi = Math.Max(hi, u); }
                    lo = Math.Max(lo, (long)band.R0 * U); hi = Math.Min(hi, (long)band.R1 * U);
                    if (hi <= lo) { continue; }
                    var lower = prism.Lower;
                    // Translate the plane: z' = (a x' + b y' + d - a ox - b oy + c oz) / c.
                    long d = lower[3] - (long)lower[0] * ox - (long)lower[1] * oy + (long)lower[2] * oz;
                    prisms.Add(new Prism { Roof = r, Plane = new long[] { lower[0], lower[1], lower[2], d }, Run0 = lo, Run1 = hi });
                }
            }
            var parts = new List<ShapePart>();
            var partRoof = new List<int>();
            for (int i = 0; i < prisms.Count; i++)
            {
                var a = prisms[i];
                var start = new List<P>
                {
                    Point(band.AlongY, t0, a.Run0), Point(band.AlongY, t1, a.Run0),
                    Point(band.AlongY, t1, a.Run1), Point(band.AlongY, t0, a.Run1)
                };
                // Only where the roof is above the crown: -a x - b y <= d - c crown.
                start = Clip(start, -a.Plane[0], -a.Plane[1], a.Plane[3] - a.Plane[2] * crownF);
                var pieces = new List<List<P>>();
                if (start.Count >= 3) { pieces.Add(start); }
                for (int j = 0; j < prisms.Count && pieces.Count != 0; j++)
                {
                    if (j == i) { continue; }
                    var b = prisms[j];
                    if (b.Run1 <= a.Run0 || b.Run0 >= a.Run1) { continue; }
                    // Where b covers the run, a keeps only the part below b's plane:
                    // (a0 cb - b0 ca) x + (a1 cb - b1 ca) y <= db ca - da cb.
                    long px = a.Plane[0] * b.Plane[2] - b.Plane[0] * a.Plane[2];
                    long py = a.Plane[1] * b.Plane[2] - b.Plane[1] * a.Plane[2];
                    long pc = b.Plane[3] * a.Plane[2] - a.Plane[3] * b.Plane[2];
                    bool same = px == 0 && py == 0 && pc == 0;
                    var next = new List<List<P>>();
                    foreach (var piece in pieces)
                    {
                        // Before b's run, after it, and (unless the planes coincide and b comes first) under it.
                        var before = Clip(piece, band.AlongY ? 0 : 1, band.AlongY ? 1 : 0, b.Run0);
                        var after = Clip(piece, band.AlongY ? 0 : -1, band.AlongY ? -1 : 0, -b.Run1);
                        if (Area(before) > 0) { next.Add(before); }
                        if (Area(after) > 0) { next.Add(after); }
                        if (same && j < i) { continue; }
                        var within = Clip(Clip(piece, band.AlongY ? 0 : -1, band.AlongY ? -1 : 0, -b.Run0),
                            band.AlongY ? 0 : 1, band.AlongY ? 1 : 0, b.Run1);
                        if (!same) { within = Clip(within, px, py, pc); }
                        if (Area(within) > 0) { next.Add(within); }
                    }
                    pieces = next;
                }
                foreach (var piece in pieces) { Emit(parts, partRoof, piece, a, crownF, a.Roof); }
            }
            if (parts.Count == 0) { return null; }
            var relative = new FillPiece[roofs.Length];
            for (int r = 0; r < roofs.Length; r++) { relative[r] = new FillPiece(roofs[r].Graphic, roofs[r].X - wall.X, roofs[r].Y - wall.Y, roofs[r].Z - wall.Z); }
            var geometryResult = new ShapeGeometry("gable-fill", "inferred", null, "none",
                new[] { new ShapeMaterial("gable-fill", true, false, new ShapeTransmission(0, 0, 0)) }, parts.ToArray());
            return new GableFillResult(geometryResult, relative, partRoof.ToArray(), band.AlongY, band.T0, band.T1, crown);
        }

        private static P Point(bool alongY, long across, long run) { return alongY ? new P(across, run) : new P(run, across); }

        private static void Emit(List<ShapePart> parts, List<int> partRoof, List<P> polygon, Prism roof, long crownF, int roofIndex)
        {
            int[][] footprint = Hull(polygon);
            if (footprint.Length < 3) { return; }
            long bottom = crownF - Overlap;
            var lower = new[] { 0, 0, 1, (int)bottom };
            if (roof.Plane[3] < int.MinValue || roof.Plane[3] > int.MaxValue) { return; }
            var upper = new[] { (int)roof.Plane[0], (int)roof.Plane[1], (int)roof.Plane[2], (int)roof.Plane[3] };
            // Rounding onto the lattice must not put a corner's roof below the fill's bottom.
            foreach (var p in footprint)
            {
                long top = (long)upper[0] * p[0] + (long)upper[1] * p[1] + upper[3];
                if (top < (long)upper[2] * bottom) { return; }
            }
            if (footprint.Length <= 8) { Add(parts, partRoof, footprint, lower, upper, roofIndex); }
            else for (int i = 1; i + 1 < footprint.Length; i++) { Add(parts, partRoof, new[] { footprint[0], footprint[i], footprint[i + 1] }, lower, upper, roofIndex); }
        }

        private static void Add(List<ShapePart> parts, List<int> partRoof, int[][] footprint, int[] lower, int[] upper, int roofIndex)
        {
            if (parts.Count >= ShapeGeometry.MaxParts) { return; }
            ShapePrism solid;
            try { solid = new ShapePrism(footprint, lower, upper); }
            catch (FormatException) { return; } // a sliver the lattice cannot hold
            parts.Add(new ShapePart(parts.Count + 1, 0, RoofJointCache.Bounds(solid), ShapeIntervalKind.Solid, false, false,
                "gable-fill", prism: solid, opticalGroup: 1));
            partRoof.Add(roofIndex);
        }

        private struct P { public long X, Y; public P(long x, long y) { X = x; Y = y; } }

        // Keeps a*x + b*y <= c; intersections round once onto the lattice.
        private static List<P> Clip(List<P> polygon, long a, long b, long c)
        {
            var output = new List<P>();
            for (int i = 0; i < polygon.Count; i++)
            {
                var s = polygon[i]; var e = polygon[(i + 1) % polygon.Count];
                long ds = a * s.X + b * s.Y - c, de = a * e.X + b * e.Y - c;
                if (ds <= 0) { output.Add(s); }
                if (ds < 0 && de > 0 || ds > 0 && de < 0)
                {
                    long denominator = ds - de;
                    output.Add(new P(s.X + RoundRatio((e.X - s.X) * ds, denominator), s.Y + RoundRatio((e.Y - s.Y) * ds, denominator)));
                }
            }
            return output;
        }

        private static long Area(List<P> polygon)
        {
            if (polygon.Count < 3) { return 0; }
            long area = 0;
            for (int i = 0; i < polygon.Count; i++)
            { var p = polygon[i]; var q = polygon[(i + 1) % polygon.Count]; area += p.X * q.Y - p.Y * q.X; }
            return Math.Abs(area);
        }

        private static long RoundRatio(long numerator, long denominator)
        {
            if (denominator < 0) { numerator = -numerator; denominator = -denominator; }
            long value = numerator / denominator, remainder = numerator % denominator;
            if (Math.Abs(remainder) * 2 >= denominator) { value += numerator < 0 ? -1 : 1; }
            return value;
        }

        private static int[][] Hull(List<P> points)
        {
            var ordered = new List<int[]>();
            foreach (var p in points)
            {
                if (p.X < int.MinValue || p.X > int.MaxValue || p.Y < int.MinValue || p.Y > int.MaxValue) { return new int[0][]; }
                ordered.Add(new[] { (int)p.X, (int)p.Y });
            }
            ordered.Sort((a, b) => a[0] != b[0] ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]));
            var unique = new List<int[]>();
            foreach (var p in ordered) { if (unique.Count == 0 || p[0] != unique[unique.Count - 1][0] || p[1] != unique[unique.Count - 1][1]) { unique.Add(p); } }
            if (unique.Count < 3) { return new int[0][]; }
            var hull = new List<int[]>();
            for (int phase = 0; phase < 2; phase++)
            {
                int start = hull.Count;
                for (int j = 0; j < unique.Count; j++)
                {
                    var p = unique[phase == 0 ? j : unique.Count - 1 - j];
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) { hull.RemoveAt(hull.Count - 1); }
                    hull.Add(p);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull.Count < 3 ? new int[0][] : hull.ToArray();
        }

        private static long Cross(int[] a, int[] b, int[] c) { return (long)(b[0] - a[0]) * (c[1] - a[1]) - (long)(b[1] - a[1]) * (c[0] - a[0]); }

        private sealed class RoofOrder : IComparer<FillPiece>
        {
            public static readonly RoofOrder Instance = new RoofOrder();
            public int Compare(FillPiece a, FillPiece b)
            { return a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X != b.X ? a.X.CompareTo(b.X) : a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Graphic.CompareTo(b.Graphic); }
        }

        // The inputs a fill is built from: the piece's graphic, band and crown, and the roofs relative to it. A lookup
        // key may view the shared scratch buffer; stored keys own a copy.
        private struct Key : IEquatable<Key>
        {
            private readonly int[] _values;
            private readonly int _length, _hash;
            public Key(int[] values, int length)
            {
                _values = values; _length = length;
                unchecked
                {
                    int h = (int)2166136261;
                    for (int i = 0; i < length; i++) { h = (h ^ values[i]) * 16777619; }
                    _hash = h;
                }
            }
            public Key Copy()
            {
                var values = new int[_length];
                Array.Copy(_values, values, _length);
                return new Key(values, _length);
            }
            public bool Equals(Key other)
            {
                if (_hash != other._hash || _length != other._length) { return false; }
                for (int i = 0; i < _length; i++) { if (_values[i] != other._values[i]) { return false; } }
                return true;
            }
            public override bool Equals(object obj) { return obj is Key && Equals((Key)obj); }
            public override int GetHashCode() { return _hash; }
        }
    }
}
