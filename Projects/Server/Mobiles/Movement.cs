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
    // uohd: the tile and fine cell a step lands on while Mobile.Move checks it, so impassable items
    // whose footprint (Uohd.World.Footprints) leaves that cell free don't block it.
    private static bool _hasFineTarget;
    private static int _fineX, _fineY, _fineSubX, _fineSubY;

    public static void SetFineTarget(int x, int y, int subX, int subY)
    {
        EnsureFootprints();
        _hasFineTarget = true;
        _fineX = x;
        _fineY = y;
        _fineSubX = subX;
        _fineSubY = subY;
    }

    public static void ClearFineTarget() => _hasFineTarget = false;

    /// <summary>
    ///     Whether impassable item <paramref name="itemId" /> on tile (x, y) blocks the step being
    ///     checked: it does unless the step lands on that tile at a fine cell its footprint leaves free.
    /// </summary>
    public static bool ItemBlocks(int itemId, int x, int y) =>
        !_hasFineTarget || x != _fineX || y != _fineY || Footprints.Blocks(itemId, _fineSubX, _fineSubY);

    public static void EnsureFootprints()
    {
        if (!Footprints.Loaded)
        {
            Footprints.Load(Path.Combine(Core.BaseDirectory, "Data", "footprints.txt"));
        }
    }

    /// <summary>
    ///     Whether a body at <paramref name="loc" /> may move to fine cell (subX, subY) of the same
    ///     tile: no impassable item there whose footprint covers the cell and overlaps it vertically.
    ///     Items that fill their whole tile don't count (the tile was entered past them already).
    /// </summary>
    public static bool CanStandFine(Map map, Point3D loc, int subX, int subY)
    {
        if (map == null || map == Map.Internal)
        {
            return true;
        }

        EnsureFootprints();
        var top = loc.Z + 16;

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(loc.X, loc.Y))
        {
            var id = tile.ID & TileData.MaxItemValue;
            var data = TileData.ItemTable[id];

            if (data.Impassable && Footprints.HasFootprint(id) && tile.Z + data.CalcHeight > loc.Z && top > tile.Z &&
                Footprints.Blocks(id, subX, subY))
            {
                return false;
            }
        }

        foreach (var item in map.GetItemsAt(loc))
        {
            var id = item.ItemID & TileData.MaxItemValue;
            var data = TileData.ItemTable[id];

            if (data.Impassable && Footprints.HasFootprint(id) &&
                item.Z + data.CalcHeight > loc.Z && top > item.Z && Footprints.Blocks(id, subX, subY))
            {
                return false;
            }
        }

        return true;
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
