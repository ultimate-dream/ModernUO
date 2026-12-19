using Server.Items;
using Uohd.Enclosures;

namespace Server.Enclosures
{
    public sealed class MapEnclosureSource : IEnclosureSource
    {
        private readonly Map _map;
        public MapEnclosureSource(Map map) { _map = map; }
        public int Width { get { return _map.Width; } }
        public int Height { get { return _map.Height; } }
        private int Land(int x, int y) { return _map.Tiles.GetLandTile(System.Math.Min(x, Width - 1), System.Math.Min(y, Height - 1)).Z; }
        public ColumnInput Read(int x, int y)
        { return ColumnBuilder.Gather(x,y,ReadOwned); }
        private ColumnInput ReadOwned(int x,int y)
        {
            if(x<0||y<0||x>=Width||y>=Height) { return null; }
            var c = new ColumnInput { X = x, Y = y, Land = new LandSurface { NorthWest = Land(x, y), NorthEast = Land(x + 1, y), SouthEast = Land(x + 1, y + 1), SouthWest = Land(x, y + 1) } };
            // A rock shelter's raised cap rocks and ring boulders, as the client and the baker read them.
            var statics = _map.Tiles.GetStaticTiles(x, y); int land = Land(x, y); bool capped = false;
            foreach (var t in statics) { if (RockShelter.RaisedCap(t.ID, t.Z - land)) { capped = true; break; } }
            foreach (var t in statics) { Add(c, t.ID, t.Z, capped ? RockShelter.Shape(t.ID, t.Z - land, TileData.ItemTable[t.ID & TileData.MaxItemValue].Height) : null); }
            foreach (BaseMulti m in _map.GetMultisInSector(x, y))
            {
                if (m.EnclosureMobile || m.Deleted) { continue; }
                var list = m.Components; int xx = x - m.X - list.Min.X, yy = y - m.Y - list.Min.Y;
                if (xx < 0 || yy < 0 || xx >= list.Width || yy >= list.Height) { continue; }
                foreach (var t in list.Tiles[xx][yy]) { Add(c, t.ID, m.Z + t.Z); }
            }
            if (EnclosureEvents.ReadDoors != null) { EnclosureEvents.ReadDoors(_map,x,y,c); }
            return c;
        }
        private static void Add(ColumnInput c, int graphic, int z, StructuralShape shelter = null)
        {
            var shape = ShapeAdapter.Get(graphic) ?? shelter;
            if (shape != null) { c.Pieces.Add(new StructuralPiece { Graphic = graphic, X = c.X, Y = c.Y, Z = z, Shape = shape, Roof = shape.Class == PieceClass.Roof }); }
        }
    }
}
