using Uohd.Physics;

namespace Server.Physics;

/// <summary>
///     Feeds the shared sphere physics land and static tiles from a map's files (no dynamic items or
///     multis), the same inputs the uohd client reads, so both simulations see the same terrain.
/// </summary>
public sealed class MapSphereTerrain : ISphereTerrain
{
    private readonly Map _map;

    public MapSphereTerrain(Map map) => _map = map;

    private bool InBounds(int x, int y) =>
        _map != null && _map != Map.Internal && x >= 0 && y >= 0 && x < _map.Width && y < _map.Height;

    public bool GetLand(int x, int y, out int z, out bool impassable)
    {
        z = 0;
        impassable = false;

        if (!InBounds(x, y))
        {
            return false;
        }

        var land = _map.Tiles.GetLandTile(x, y);

        z = land.Z;
        impassable = (TileData.LandTable[land.ID & TileData.MaxLandValue].Flags & TileFlag.Impassable) != 0;

        return true;
    }

    public int GetStatics(int x, int y, SphereStatic[] buffer)
    {
        if (!InBounds(x, y))
        {
            return 0;
        }

        var count = 0;

        foreach (var tile in _map.Tiles.GetStaticTiles(x, y))
        {
            if (count == buffer.Length)
            {
                break;
            }

            var flags = TileData.ItemTable[tile.ID & TileData.MaxItemValue].Flags;

            buffer[count++] = new SphereStatic
            {
                Z = tile.Z,
                Height = tile.Height,
                Impassable = (flags & TileFlag.Impassable) != 0,
                Surface = (flags & TileFlag.Surface) != 0,
                Bridge = (flags & TileFlag.Bridge) != 0
            };
        }

        return count;
    }
}
