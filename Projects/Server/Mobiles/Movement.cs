/*************************************************************************
 * ModernUO                                                              *
 * Copyright 2019-2026 - ModernUO Development Team                       *
 * Email: hi@modernuo.com                                                *
 * File: Movement.cs                                                     *
 *                                                                       *
 * This program is free software: you can redistribute it and/or modify  *
 * it under the terms of the GNU General Public License as published by  *
 * the Free Software Foundation, either version 3 of the License, or     *
 * (at your option) any later version.                                   *
 *                                                                       *
 * You should have received a copy of the GNU General Public License     *
 * along with this program.  If not, see <http://www.gnu.org/licenses/>. *
 *************************************************************************/

using System.IO;
using System.Runtime.CompilerServices;
using Uohd.World;

namespace Server.Movement;

public static class Movement
{
    // uohd: the tile a fine step lands on while Mobile.Move checks it. Impassable items there with a
    // footprint (Uohd.World.Footprints) don't block the tile: Move has already swept the step
    // against their footprints, with the body's radius.
    private static bool _hasFineTarget;
    private static int _fineX, _fineY;

    public static void SetFineTarget(int x, int y)
    {
        EnsureFootprints();
        _hasFineTarget = true;
        _fineX = x;
        _fineY = y;
    }

    public static void ClearFineTarget() => _hasFineTarget = false;

    /// <summary>
    ///     Whether impassable item <paramref name="itemId" /> on tile (x, y) blocks the step being
    ///     checked: it does unless the step lands on that tile and the item has a footprint (which the
    ///     sweep checks).
    /// </summary>
    public static bool ItemBlocks(int itemId, int x, int y) =>
        !_hasFineTarget || x != _fineX || y != _fineY || !Footprints.HasFootprint(itemId);

    public static void EnsureFootprints()
    {
        if (!Footprints.Loaded)
        {
            Footprints.Load(Path.Combine(Core.BaseDirectory, "Data", "footprints.jsonl"));
        }
    }

    /// <summary>
    ///     How deep a body of <paramref name="radius" /> cells at height z, standing at fine
    ///     sub-position (subX, subY) of tile (x, y), is in the impassable items that overlap it
    ///     vertically, on that tile and the neighbours it reaches (Footprints.SumOverReach; 0 = clear).
    /// </summary>
    public static int FootprintOverlap(Map map, int x, int y, int z, int subX, int subY, int radius)
    {
        if (map == null || map == Map.Internal)
        {
            return 0;
        }

        EnsureFootprints();

        return Footprints.SumOverReach(x, y, subX, subY, radius, (tx, ty, sx, sy, own) => TileOverlap(map, tx, ty, z, sx, sy, radius, own));
    }

    private static int TileOverlap(Map map, int x, int y, int z, int subX, int subY, int radius, bool ownTile)
    {
        var overlap = 0;
        var floorZ = int.MinValue;
        var reach = Footprints.FloorReach(z);

        // The floor the body could stand on here: impassable items under it don't block.
        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            floorZ = Floor(TileData.ItemTable[tile.ID & TileData.MaxItemValue], tile.Z, reach, floorZ);
        }

        foreach (var item in map.GetItemsAt(x, y))
        {
            if (item.Visible)
            {
                floorZ = Floor(TileData.ItemTable[item.ItemID & TileData.MaxItemValue], item.Z, reach, floorZ);
            }
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var id = tile.ID & TileData.MaxItemValue;
            var data = TileData.ItemTable[id];

            if (data.Impassable && Footprints.OverlapsBody(tile.Z, tile.Z + data.CalcHeight, z, floorZ))
            {
                overlap += Footprints.ItemOverlap(id, subX, subY, radius, ownTile);
            }
        }

        foreach (var item in map.GetItemsAt(x, y))
        {
            var id = item.ItemID & TileData.MaxItemValue;
            var data = TileData.ItemTable[id];

            if (item.Visible && data.Impassable && Footprints.OverlapsBody(item.Z, item.Z + data.CalcHeight, z, floorZ))
            {
                overlap += Footprints.ItemOverlap(id, subX, subY, radius, ownTile);
            }
        }

        return overlap;
    }

    // The higher of floorZ and a walkable (non-impassable) surface's top, if within reach.
    private static int Floor(ItemData data, int z, int reach, int floorZ)
    {
        var top = z + data.Height;

        return data.Surface && !data.Impassable && top <= reach && top > floorZ ? top : floorZ;
    }

    /// <summary>
    ///     Whether a fine step of (dx, dy) units from <paramref name="loc" /> at (subX, subY) is
    ///     allowed for a body of <paramref name="radius" /> cells at every point it passes
    ///     (Footprints.CanSweep): it can't skip over a thin wall, leave a tile through one or press up
    ///     against one, and a body already too close may only move away.
    /// </summary>
    public static bool CanSweepFine(Map map, Point3D loc, int subX, int subY, int dx, int dy, int radius)
    {
        if (map == null || map == Map.Internal)
        {
            return true;
        }

        var z = loc.Z;

        return Footprints.CanSweep(
            loc.X,
            loc.Y,
            subX,
            subY,
            dx,
            dy,
            (tx, ty, sx, sy) => FootprintOverlap(map, tx, ty, z, sx, sy, radius)
        );
    }

    // Movement implementation algorithm
    public static IMovementImpl Impl { get; set; }
    public static int WalkFootDelay { get; set; }
    public static int RunFootDelay { get; set; }
    public static int WalkMountDelay { get; set; }
    public static int RunMountDelay { get; set; }
    public static int TurnDelay { get; set; }

    public static void Configure()
    {
        TurnDelay = ServerConfiguration.GetOrUpdateSetting("movement.delay.turn", 0);
        WalkFootDelay = ServerConfiguration.GetOrUpdateSetting("movement.delay.walkFoot", 400);
        RunFootDelay = ServerConfiguration.GetOrUpdateSetting("movement.delay.runFoot", 200);
        WalkMountDelay = ServerConfiguration.GetOrUpdateSetting("movement.delay.walkMount", 200);
        RunMountDelay = ServerConfiguration.GetOrUpdateSetting("movement.delay.runMount", 100);
    }

    public static bool CheckMovement(Mobile m, Direction d, out int newZ)
    {
        if (Impl != null)
        {
            return Impl.CheckMovement(m, d, out newZ);
        }

        newZ = m.Z;
        return false;
    }

    public static bool CheckMovement(Mobile m, Map map, Point3D loc, Direction d, out int newZ)
    {
        if (Impl != null)
        {
            return Impl.CheckMovement(m, map, loc, d, out newZ);
        }

        newZ = m.Z;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Offset(Direction d, ref Point3D p, int count = 1)
    {
        var x = p.m_X;
        var y = p.m_Y;
        Offset(d, ref x, ref y, count);
        p = new Point3D(x, y, p.m_Z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Offset(Direction d, ref int x, ref int y, int count = 1)
    {
        switch (d & Direction.Mask)
        {
            case Direction.North:
                {
                    y -= count;
                    break;
                }
            case Direction.South:
                {
                    y += count;
                    break;
                }
            case Direction.West:
                {
                    x -= count;
                    break;
                }
            case Direction.East:
                {
                    x += count;
                    break;
                }
            case Direction.Right:
                {
                    x += count;
                    y -= count;
                    break;
                }
            case Direction.Left:
                {
                    x -= count;
                    y += count;
                    break;
                }
            case Direction.Down:
                {
                    x += count;
                    y += count;

                    break;
                }
            case Direction.Up:
                {
                    x -= count;
                    y -= count;
                    break;
                }
        }
    }
}

public interface IMovementImpl
{
    bool CheckMovement(Mobile m, Direction d, out int newZ);
    bool CheckMovement(Mobile m, Map map, Point3D loc, Direction d, out int newZ);
}
