using System;
using Uohd.Physics;

namespace Server.Physics;

/// <summary>
///     Projectile and jump queries include multis and ground items in addition to map terrain.
/// </summary>
public sealed class MapSphereTerrain : IJumpTerrain
{
    private readonly Map _map;
    private readonly Func<Item, bool> _isBody;

    /// <param name="isBody">
    ///     Given for moving items: tells which items are bodies, and so no obstacle here. They come to
    ///     rest on anything a projectile hits (floors of houses, decks, tables).
    /// </param>
    public MapSphereTerrain(Map map, Func<Item, bool> isBody = null)
    {
        _map = map;
        _isBody = isBody;
        // The first sweep needs the model overhang before it asks for nearby tiles.
        Server.Movement.Movement.EnsureFootprints();
    }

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

    public int GetStatics(int x, int y, SphereStatic[] buffer) =>
        _isBody == null ? ReadStatics(x, y, buffer, false) : GetProjectileStatics(x, y, buffer);

    public bool TryGetJumpLandZ(int x, int y, out int z)
    {
        z = 0;
        if (!InBounds(x, y))
            return false;
        var land = _map.Tiles.GetLandTile(x, y);
        if (land.Ignored || (TileData.LandTable[land.ID & TileData.MaxLandValue].Flags &
                (TileFlag.Impassable | TileFlag.Wet)) != 0)
            return false;
        z = _map.GetAverageZ(x, y);
        return true;
    }

    private int ReadStatics(int x, int y, SphereStatic[] buffer, bool multis)
    {
        if (!InBounds(x, y))
        {
            return 0;
        }

        var count = 0;

        foreach (var tile in (multis ? _map.Tiles.GetStaticAndMultiTiles(x, y) : _map.Tiles.GetStaticTiles(x, y)))
        {
            if (count == buffer.Length)
            {
                break;
            }

            var flags = TileData.ItemTable[tile.ID & TileData.MaxItemValue].Flags;

            buffer[count++] = new SphereStatic
            {
                Graphic = tile.ID,
                Roof = (flags & TileFlag.Roof) != 0,
                Z = tile.Z,
                Height = tile.Height,
                Impassable = (flags & TileFlag.Impassable) != 0,
                Surface = (flags & TileFlag.Surface) != 0,
                Bridge = (flags & TileFlag.Bridge) != 0,
                Wet = (flags & TileFlag.Wet) != 0,
                Wall = (flags & TileFlag.Wall) != 0
            };
        }

        return count;
    }

    public int GetProjectileStatics(int x, int y, SphereStatic[] buffer)
    {
        Server.Movement.Movement.EnsureFootprints();
        var count = ReadStatics(x, y, buffer, true);
        if (_map == null || x < 0 || y < 0 || x >= _map.Width || y >= _map.Height)
        {
            return count;
        }
        var items = _map.GetItemsInRange<Item>(new Point3D(x, y, 0), 0);
        foreach (Item item in items)
        {
            if (count == buffer.Length)
            {
                break;
            }
            if (PhysicsBodies.IsMoving(item) || _isBody?.Invoke(item) == true)
            {
                continue;
            }
            var data = TileData.ItemTable[item.ItemID & TileData.MaxItemValue];
            buffer[count++] = new SphereStatic { Graphic = item.ItemID, Z = item.Z, Height = data.Height,
                SubX = (sbyte)item.SubX, SubY = (sbyte)item.SubY,
                Impassable = (data.Flags & TileFlag.Impassable) != 0, Surface = (data.Flags & TileFlag.Surface) != 0,
                Bridge = (data.Flags & TileFlag.Bridge) != 0, Roof = (data.Flags & TileFlag.Roof) != 0,
                Wet = (data.Flags & TileFlag.Wet) != 0, Wall = (data.Flags & TileFlag.Wall) != 0 };
        }

        return count;
    }
}
