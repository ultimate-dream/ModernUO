using System;
using Uohd.World;

namespace Uohd.Enclosures
{
    public static class ShapeAdapter
    {
        // Get and GetDetailed are asked for the same few hundred graphics over and over (room
        // peeling, column builds, wall fills), so each graphic's shape is built once. A cached
        // shape stays valid while Shapes still holds the same structure and geometry objects for
        // that graphic; Shapes.Load replaces them, so a reload builds it again. The returned
        // shape is shared: treat it as read-only (GetLegacy still returns a fresh copy).
        private sealed class Cached
        {
            public readonly Shapes.Structure Source;
            public readonly ShapeGeometry Geometry;
            public readonly StructuralShape Shape;
            public Cached(Shapes.Structure source, ShapeGeometry geometry, StructuralShape shape) { Source = source; Geometry = geometry; Shape = shape; }
        }
        private const int CachedGraphics = 0x10000;
        private static readonly Cached[] _primary = new Cached[CachedGraphics], _detailed = new Cached[CachedGraphics];

        public static StructuralShape GetDetailed(int graphic) { return Lookup(_detailed, graphic, false); }

        public static StructuralShape Get(int graphic) { return Lookup(_primary, graphic, true); }

        private static StructuralShape Lookup(Cached[] cache, int graphic, bool primary)
        {
            var source = Shapes.GetStructure(graphic);
            if (source == null) { return null; }
            var geometry = Shapes.GetGeometry(graphic);
            bool cacheable = graphic >= 0 && graphic < CachedGraphics;
            if (cacheable)
            {
                var hit = cache[graphic];
                if (hit != null && ReferenceEquals(hit.Source, source) && ReferenceEquals(hit.Geometry, geometry)) { return hit.Shape; }
            }
            var shape = GetLegacy(graphic);
            shape.Geometry = geometry;
            if (primary) { shape.GameplaySurface = shape.Class == PieceClass.Floor || shape.Class == PieceClass.Roof; }
            // Racing threads build equal shapes; whichever reference lands is kept.
            if (cacheable) { cache[graphic] = new Cached(source, geometry, shape); }
            return shape;
        }

        // Explicit comparison/compatibility path; primary consumers use Get.
        public static StructuralShape GetLegacy(int graphic)
        {
            var source = Shapes.GetStructure(graphic);
            if (source == null) { return null; }
            PieceClass kind; Facing facing;
            if (!Enum.TryParse(source.Class, true, out kind) || !Enum.IsDefined(typeof(PieceClass), kind) ||
                !Enum.TryParse(source.Facing, true, out facing) || !Enum.IsDefined(typeof(Facing), facing))
            { throw new FormatException("Unknown structural shape class or facing for " + graphic); }
            var shape = new StructuralShape { Class = kind, Top = source.Top, ArtTop = source.ArtTop, Facing = facing, Footprint = source.Cells };
            shape.Apertures = new Aperture[source.Apertures.Count];
            for (int i = 0; i < shape.Apertures.Length; i++)
            {
                var a = source.Apertures[i];
                shape.Apertures[i] = new Aperture { Start = a.Start, End = a.End, Sill = a.Sill, Lintel = a.Lintel, Passable = a.Passable };
            }
            return shape;
        }
    }
}
