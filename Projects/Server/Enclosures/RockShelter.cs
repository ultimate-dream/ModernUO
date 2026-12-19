using System;

namespace Uohd.Enclosures
{
    // A rock shelter (Ilshenar's mini caverns) has no structural art: its cap is rocks piled on a
    // ring of boulders, none of them flagged Roof or Wall. Rocks raised a body's height over the
    // land are its roof, and on a tile under such a cap the tall boulders are its walls. The same
    // graphics on the ground (tens of thousands of them) stay scenery, so this depends on
    // placement and cannot be a per-graphic shape. The baker and every live reader apply it alike.
    public static class RockShelter
    {
        public static bool Ring(int graphic) { return graphic >= 0x134F && graphic <= 0x1354; }
        public static bool Cap(int graphic) { return graphic >= 0x1355 && graphic <= 0x1371; }

        // RAISED is the static's Z over the land at the tile.
        public static bool RaisedCap(int graphic, int raised) { return Cap(graphic) && raised >= EnclosureConstants.RoomClearance; }

        private static readonly StructuralShape[] _shapes = new StructuralShape[0x1372 - 0x134F];

        // The piece's shape on a tile that holds a raised cap rock (see RaisedCap): a whole-tile
        // roof for a raised cap rock, a whole-tile wall for a ring boulder, otherwise none.
        // HEIGHT is the graphic's tiledata height.
        public static StructuralShape Shape(int graphic, int raised, int height)
        {
            bool cap = RaisedCap(graphic, raised);
            if (!cap && !Ring(graphic)) { return null; }
            ref var known = ref _shapes[graphic - 0x134F];
            if (known != null) { return known; }
            int top = Math.Max(1, height);
            var cells = new uint[EnclosureConstants.Cells];
            uint full = (1u << EnclosureConstants.Cells) - 1;
            for (int i = 0; i < cells.Length; i++) { cells[i] = full; }
            return known = new StructuralShape { Class = cap ? PieceClass.Roof : PieceClass.Wall, Top = top, ArtTop = top, Facing = Facing.None, Footprint = cells, GameplaySurface = cap };
        }
    }
}
