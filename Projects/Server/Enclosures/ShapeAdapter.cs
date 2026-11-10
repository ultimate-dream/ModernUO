using System;
using Uohd.World;

namespace Uohd.Enclosures
{
    public static class ShapeAdapter
    {
        public static StructuralShape GetDetailed(int graphic)
        {
            var shape=GetLegacy(graphic);
            if(shape!=null) { shape.Geometry=Shapes.GetGeometry(graphic); }
            return shape;
        }

        public static StructuralShape Get(int graphic)
        {
            var shape=GetDetailed(graphic);
            if(shape!=null) { shape.GameplaySurface=shape.Class==PieceClass.Floor||shape.Class==PieceClass.Roof; }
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
