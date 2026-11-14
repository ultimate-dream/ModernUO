using System;
using System.Collections.Generic;

namespace Uohd.Enclosures
{
    /// <summary>Calculation-only queries. No renderer, lighting engine, movement or physics calls these.</summary>
    public static class EnclosureQueries
    {
        public static SpatialStamp Locate(EnclosureColumn column, int subX, int subY, int z)
        {
            if (column == null) { return new SpatialStamp(); }
            var r = column.At(subX + 11, subY + 11);
            if (r == null) { return new SpatialStamp(); }
            foreach (var a in r.Air)
            {
                if (z >= a.Floor && z < a.Cap)
                {
                    bool onRoof = false;
                    foreach (var roof in column.Roofs) { if (roof.Top <= z && roof.Top >= a.Floor) { onRoof = true; } }
                    return new SpatialStamp { Known = !a.Boundary && a.Floor != EnclosureConstants.Below && a.Cap - a.Floor >= EnclosureConstants.CapClearance, VolumeId = a.VolumeId, WingId = a.WingId, Floor = a.Floor,
                        Cap = onRoof ? EnclosureConstants.Sky : a.Cap,
                        OnRoofTop = onRoof, Type = a.Type };
                }
            }
            return new SpatialStamp();
        }

        // Architectural membership is a feet-point query. Occupant eligibility additionally
        // needs room for the whole body; a valid room label alone does not prove clearance.
        public static bool CanOccupy(EnclosureColumn column, int subX, int subY, int z, int bodyHeight)
        {
            if (bodyHeight <= 0) { throw new ArgumentOutOfRangeException("bodyHeight"); }
            var region = column == null ? null : column.At(subX + 11, subY + 11);
            if (region == null) { return false; }
            foreach (var interval in region.Intervals)
                if (interval.Kind == IntervalKind.Opening && !interval.Passable &&
                    interval.Top > z && interval.Bottom < (long)z + bodyHeight) { return false; }
            foreach (var air in region.Air)
                if (z >= air.Floor && (long)z + bodyHeight <= air.Cap) { return true; }
            return false;
        }

        public static bool BlocksLight(ColumnInterval interval, int z)
        { return interval.Kind == IntervalKind.Solid && interval.Top > z + EnclosureConstants.BlockBelow && interval.Bottom <= z + EnclosureConstants.BlockAbove; }

        public static bool IsWallStack(ColumnInterval interval, int landZ)
        { return interval.Kind == IntervalKind.Solid && interval.Top - Math.Max(interval.Bottom, landZ) >= EnclosureConstants.SolidStack && interval.Bottom <= landZ + EnclosureConstants.StackFoot; }

        // Exact fine-cell ray traversal; intermediate floor slabs cannot be skipped by a long ray.
        public static bool ClearRay(Func<int, int, EnclosureColumn> column, int x0, int y0, double z0, int x1, int y1, double z1, IList<EdgeBarrier> barriers = null)
        {
            double dx = x1 - x0, dy = y1 - y0;
            var cuts = new SortedSet<double> { 0, 1 };
            if (dx != 0) { for (int x = Math.Min(x0, x1) + 1; x <= Math.Max(x0, x1); x++) { cuts.Add((x - x0 - 0.5) / dx); } }
            if (dy != 0) { for (int y = Math.Min(y0, y1) + 1; y <= Math.Max(y0, y1); y++) { cuts.Add((y - y0 - 0.5) / dy); } }
            var times = new List<double>(cuts);
            for (int i = 0; i < times.Count - 1; i++)
            {
                if (i > 0 && barriers != null)
                {
                    double ex = x0 + 0.5 + dx * times[i], ey = y0 + 0.5 + dy * times[i], ez = z0 + (z1 - z0) * times[i];
                    foreach (var b in barriers)
                    {
                        double axis = b.Vertical ? ex : ey, along = b.Vertical ? ey : ex;
                        if ((b.Kind == IntervalKind.Solid || b.Kind == IntervalKind.LowWall) && Math.Abs(axis - (b.Vertical ? b.X : b.Y)) < 1e-8 && along >= b.Along0 && along < b.Along1 && ez >= b.Bottom && ez < b.Top) { return false; }
                    }
                }
                double t = (times[i] + times[i + 1]) / 2;
                int x = (int)Math.Floor(x0 + 0.5 + dx * t), y = (int)Math.Floor(y0 + 0.5 + dy * t);
                int tx = FloorTile(x), ty = FloorTile(y); var c = column(tx, ty);
                if (c == null) { return false; }
                var r = c.At(x - tx * 22, y - ty * 22); if (r == null) { return false; }
                double za = z0 + (z1 - z0) * times[i], zb = z0 + (z1 - z0) * times[i + 1];
                double lo = Math.Min(za, zb), hi = Math.Max(za, zb);
                foreach (var p in r.Intervals)
                {
                    if ((p.Kind == IntervalKind.Solid || p.Kind == IntervalKind.LowWall) && (p.Bottom < hi && p.Top > lo || lo == hi && p.Bottom <= lo && p.Top > lo || p.Bottom == p.Top && p.Bottom > lo && p.Bottom < hi)) { return false; }
                }
            }
            return true;
        }
        private static int FloorTile(int fine) { return fine >= 0 ? fine / 22 : (fine + 1) / 22 - 1; }

        public static bool ProjectPointAperture(double lightX, double lightY, double lightZ, double holeX, double holeY, double holeZ,
            double floorZ, out double x, out double y)
        {
            double dz = holeZ - lightZ;
            double t = Math.Abs(dz) < 1e-9 ? -1 : (floorZ - lightZ) / dz;
            x = lightX + t * (holeX - lightX); y = lightY + t * (holeY - lightY);
            return t >= 1;
        }
        public static bool ProjectDirectionalAperture(double holeX, double holeY, double holeZ, double dx, double dy, double dz,
            double floorZ, out double x, out double y)
        {
            double t = Math.Abs(dz) < 1e-9 ? -1 : (floorZ - holeZ) / dz;
            x = holeX + t * dx; y = holeY + t * dy; return t >= 0;
        }
    }

    public sealed class PeelCandidate
    {
        public ulong WingId;
        public int X, Y, Base, Cap, LowestCeiling;
        public bool OverlapsPlayerOnScreen;
    }
    public sealed class PeelResult
    {
        public readonly HashSet<ulong> Wings = new HashSet<ulong>();
        public readonly List<PeelCandidate> CutawayCaps = new List<PeelCandidate>();
        public readonly List<PeelCandidate> Removed = new List<PeelCandidate>();
    }
    public static class PeelCalculator
    {
        public static PeelResult Calculate(SpatialStamp player, int x, int y, int z, IEnumerable<PeelCandidate> candidates)
        {
            var result = new PeelResult();
            if (!player.Known) { return result; }
            foreach (var c in candidates)
            {
                if (!player.OnRoofTop && player.Cap != EnclosureConstants.Sky)
                {
                    bool local = player.Type == VolumeType.Underpass || player.Type == VolumeType.ArcadeOrPorch;
                    if (c.WingId == player.WingId && c.Base >= player.Cap && (!local || (c.X - x) * (c.X - x) + (c.Y - y) * (c.Y - y) <= 49))
                    { result.Wings.Add(c.WingId); result.Removed.Add(c); }
                }
                else if ((c.X != x || c.Y != y) && c.X + c.Y > x + y && c.OverlapsPlayerOnScreen && c.Cap > z + EnclosureConstants.CutawayClearance && c.Base >= c.LowestCeiling)
                { result.Removed.Add(c); result.CutawayCaps.Add(c); }
            }
            return result;
        }
    }

    public static class EnclosureOverlay
    {
        /// <summary>Inputs contain base structure plus known items. Existing server volume boundaries are immutable fences.</summary>
        public static EnclosureColumn[] Refine(int map, IList<EnclosureColumn> authoritative, IList<ColumnInput> inputs, IList<EdgeBarrier> barriers)
        {
            var lookup = new Dictionary<long, EnclosureColumn>();
            foreach (var c in authoritative) { lookup[((long)c.X << 32) | (uint)c.Y] = c; }
            Func<int, int, int, ulong> parent = (x, y, z) =>
            {
                int tx = x >= 0 ? x / 22 : (x + 1) / 22 - 1, ty = y >= 0 ? y / 22 : (y + 1) / 22 - 1;
                EnclosureColumn c;
                if (!lookup.TryGetValue(((long)tx << 32) | (uint)ty, out c)) { return ulong.MaxValue; }
                var r = c.At(x - tx * 22, y - ty * 22);
                if (r != null) { foreach (var a in r.Air) { if (z >= a.Floor && z < a.Cap) { return a.VolumeId; } } }
                return ulong.MaxValue;
            };
            var result = new List<EnclosureColumn>();
            foreach (var input in inputs)
            {
                EnclosureColumn baseColumn;
                if (!lookup.TryGetValue(((long)input.X << 32) | (uint)input.Y, out baseColumn)) { continue; }
                // Seed each fine cell's server solids so an omitted local item cannot remove structure.
                var merged = new ColumnInput { X = input.X, Y = input.Y, Land = baseColumn.Land };
                foreach (var r in baseColumn.Regions)
                {
                    uint[] cells = new uint[22];
                    for (int yy = r.Y0; yy < r.Y1; yy++) { for (int xx = r.X0; xx < r.X1; xx++) { cells[yy] |= 1u << xx; } }
                    foreach (var p in r.Intervals)
                    {
                        if (p.Kind == IntervalKind.Air) { continue; }
                        var kind = p.Kind == IntervalKind.LowWall ? PieceClass.LowWall : p.Kind == IntervalKind.SeeThrough ? PieceClass.SeeThrough : p.Kind == IntervalKind.Opening ? PieceClass.Opening : PieceClass.Block;
                        merged.Pieces.Add(new StructuralPiece { Z = p.Bottom, Shape = new StructuralShape { Class = kind, Top = p.Top - p.Bottom, Footprint = cells,
                            Facing = Facing.East, Apertures = kind == PieceClass.Opening ? new[] { new Aperture { Start = 0, End = 22, Sill = 0, Lintel = p.Top - p.Bottom, Passable = p.Passable } } : new Aperture[0] } });
                    }
                }
                merged.Pieces.AddRange(input.Pieces); var refined = ColumnBuilder.Build(merged); refined.Roofs = baseColumn.Roofs; refined.Slabs = baseColumn.Slabs; result.Add(refined);
            }
            VolumeBuilder.Calculate(map, result, barriers, parent);
            return result.ToArray();
        }

    }
}
