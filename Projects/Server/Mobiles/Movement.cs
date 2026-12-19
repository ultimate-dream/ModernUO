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

using System;
using System.IO;
using System.Runtime.CompilerServices;
using Server.Collections;
using Server.Items;
using Server.Logging;
using Uohd.World;
using Uohd.WorldModels;

namespace Server.Movement;

public static class Movement
{
    private static readonly ILogger _logger = LogFactory.GetLogger(typeof(Movement));

    // uohd: the tile a fine step lands on while Mobile.Move checks it. Impassable items there with a
    // footprint don't block the tile: Move has already swept the step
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

    public static bool TryGetWetSupportZ(Map map, int x, int y, int nearZ, out int wetZ)
    {
        wetZ = 0;
        if (map == null || map == Map.Internal || x < 0 || y < 0 || x >= map.Width || y >= map.Height)
        {
            return false;
        }

        var found = false;
        var bestDistance = int.MaxValue;
        var land = map.Tiles.GetLandTile(x, y);
        var landFlags = TileData.LandTable[land.ID & TileData.MaxLandValue].Flags;
        if (!land.Ignored && (landFlags & TileFlag.Wet) != 0)
        {
            var landZ = land.Z;
            if (!HasDrySupportAt(map, x, y, landZ))
            {
                wetZ = landZ;
                bestDistance = Math.Abs(landZ - nearZ);
                found = true;
            }
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var data = TileData.ItemTable[tile.ID & TileData.MaxItemValue];
            if (!data.Wet)
            {
                continue;
            }

            var supportZ = tile.Z + data.CalcHeight;
            if (HasDrySupportAt(map, x, y, supportZ))
            {
                continue;
            }

            var distance = Math.Abs(supportZ - nearZ);
            if (!found || distance < bestDistance)
            {
                wetZ = supportZ;
                bestDistance = distance;
                found = true;
            }
        }

        return found;
    }

    public static bool IsWetSupportAt(Map map, Point3D loc) =>
        TryGetWetSupportZ(map, loc.X, loc.Y, loc.Z, out var wetZ) && wetZ == loc.Z;

    public static bool CanFitWetLanding(Map map, int x, int y, int z, int height)
    {
        if (!TryGetWetSupportZ(map, x, y, z, out var wetZ) || wetZ != z)
        {
            return false;
        }

        var land = map.Tiles.GetLandTile(x, y);
        map.GetAverageZ(x, y, out var lowZ, out _, out _);
        if ((TileData.LandTable[land.ID & TileData.MaxLandValue].Flags & TileFlag.Impassable) != 0 && z < lowZ)
        {
            return false;
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var id = TileData.ItemTable[tile.ID & TileData.MaxItemValue];
            if ((id.Surface || id.Impassable) && tile.Z + id.CalcHeight > z && z + height > tile.Z)
            {
                return false;
            }
        }

        var sector = map.GetSector(x, y);
        foreach (var item in sector.Items)
        {
            if (item is BaseMulti || item.ItemID > TileData.MaxItemValue || !item.AtWorldPoint(x, y))
            {
                continue;
            }

            var id = item.ItemData;
            if ((id.Surface || id.Impassable || item.BlocksFit) && item.Z + id.CalcHeight > z && z + height > item.Z)
            {
                return false;
            }
        }

        foreach (var mobile in sector.Mobiles)
        {
            if (mobile.Location.m_X == x && mobile.Location.m_Y == y &&
                (mobile.AccessLevel == AccessLevel.Player || !mobile.Hidden) && mobile.Z + 16 > z && z + height > mobile.Z)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasDrySupportAt(Map map, int x, int y, int z)
    {
        var land = map.Tiles.GetLandTile(x, y);
        var landFlags = TileData.LandTable[land.ID & TileData.MaxLandValue].Flags;
        if (!land.Ignored && (landFlags & (TileFlag.Wet | TileFlag.Impassable)) == 0 && map.GetAverageZ(x, y) == z)
        {
            return true;
        }

        foreach (var tile in map.Tiles.GetStaticAndMultiTiles(x, y))
        {
            var data = TileData.ItemTable[tile.ID & TileData.MaxItemValue];
            if (data.Surface && !data.Impassable && !data.Wet && tile.Z + data.CalcHeight == z)
            {
                return true;
            }
        }

        foreach (var item in map.GetItemsAt(x, y))
        {
            var data = item.ItemData;
            if (item.Visible && item.Parent == null && item is not BaseMulti && item.ItemID <= TileData.MaxItemValue &&
                data.Surface && !data.Impassable && !data.Wet && item.Z + data.CalcHeight == z)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Whether impassable item <paramref name="itemId" /> on tile (x, y) blocks the step being
    ///     checked: it does unless the step lands on that tile and the item has a footprint (which the
    ///     sweep checks).
    /// </summary>
    public static bool ItemBlocks(int itemId, int x, int y)
    {
        if (!_hasFineTarget || x != _fineX || y != _fineY)
        {
            return true;
        }

        EnsureFootprints();
        ItemData data = TileData.ItemTable[itemId & TileData.MaxItemValue];
        return !SubTileCollision.HasFineFootprint(itemId, data.CalcHeight, data.Wet);
    }

    public static void EnsureFootprints()
    {
        if (!Shapes.Loaded)
        {
            Shapes.Load(Path.Combine(Core.BaseDirectory, "Data", "shapes.jsonl"));
        }

        EnsureWorldModels();
    }

    // Empty means the default data search was attempted. Null leaves it pending until startup completes.
    private static string _attemptedModelDirectory;

    private static void EnsureWorldModels()
    {
        var directory = Environment.GetEnvironmentVariable("UOHD_WORLD_MODELS_DIRECTORY");
        if (string.IsNullOrEmpty(directory))
        {
            directory = ServerConfiguration.HasDataDirectories ? string.Empty : null;
        }

        if (directory == _attemptedModelDirectory)
        {
            return;
        }

        _attemptedModelDirectory = directory;
        string path = "world_models/models.bin";
        try
        {
            if (directory == null)
            {
                WorldModelCollision.Clear();
                return;
            }

            path = directory.Length > 0 ? Path.Combine(directory, "models.bin") : Core.FindDataFile(path, false);
            if (path == null || !File.Exists(path))
            {
                if (WorldModelCollision.LoadedPath != null)
                {
                    WorldModelCollision.Clear();
                }

                return;
            }

            path = Path.GetFullPath(path);
            if (path != WorldModelCollision.LoadedPath && WorldModelCollision.Load(path))
            {
                _logger.Information("Loaded {Count} world collision models from {Path}", WorldModelCollision.Count, path);
            }
        }
        catch (Exception ex)
        {
            WorldModelCollision.Clear();
            _logger.Warning(ex, "Could not load world collision models from {Path}", path);
        }
    }

    private readonly struct OverlapState
    {
        public readonly Map Map;
        public readonly int Z;
        public readonly int Radius;
        public readonly bool Swimming;

        public OverlapState(Map map, int z, int radius, bool swimming)
        {
            Map = map;
            Z = z;
            Radius = radius;
            Swimming = swimming;
        }
    }

    private static readonly Func<OverlapState, int, int, int, int, bool, int> _tileOverlapCallback = TileOverlapCallback;

    private static int TileOverlapCallback(OverlapState state, int tx, int ty, int sx, int sy, bool own) =>
        TileOverlap(state.Map, tx, ty, state.Z, sx, sy, state.Radius, own, state.Swimming);

    /// <summary>
    ///     How deep a body of <paramref name="radius" /> cells at height z, standing at fine
    ///     sub-position (subX, subY) of tile (x, y), is in the impassable items that overlap it
    ///     vertically, on that tile and the neighbours it reaches (SubTileCollision.SumOverReach; 0 = clear).
    /// </summary>
    public static int FootprintOverlap(Map map, int x, int y, int z, int subX, int subY, int radius, bool swimming = false)
    {
        if (map == null || map == Map.Internal)
        {
            return 0;
        }

        EnsureFootprints();

        return SubTileCollision.SumOverReach(x, y, subX, subY, radius, new OverlapState(map, z, radius, swimming), _tileOverlapCallback);
    }

    private static int TileOverlap(Map map, int x, int y, int z, int subX, int subY, int radius, bool ownTile, bool swimming)
    {
        var overlap = 0;
        var floorZ = int.MinValue;
        var reach = Shapes.FloorReach(z);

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

            if (data.Impassable && (!swimming || !data.Wet))
            {
                overlap += SubTileCollision.ItemWalkOverlap(
                    id, tile.Z, data.CalcHeight, 0, 0, z, floorZ, subX, subY, radius, ownTile
                );
            }
        }

        foreach (var item in map.GetItemsAt(x, y))
        {
            var id = item.ItemID & TileData.MaxItemValue;
            var data = TileData.ItemTable[id];

            if (item.Visible && data.Impassable && (!swimming || !data.Wet))
            {
                overlap += SubTileCollision.ItemWalkOverlap(
                    id, item.Z, data.CalcHeight, (sbyte)item.SubX, (sbyte)item.SubY, z, floorZ, subX, subY, radius, ownTile
                );
            }
        }

        return overlap;
    }

    private static int Floor(ItemData data, int z, int reach, int floorZ) =>
        SubTileCollision.Floor(data.Surface, data.Impassable, z, data.Height, reach, floorZ);

    /// <summary>
    ///     Whether a fine step of (dx, dy) units from <paramref name="loc" /> at (subX, subY) is
    ///     allowed for a body of <paramref name="radius" /> cells at every point it passes
    ///     (Shapes.CanSweep): it can't skip over a thin wall, leave a tile through one or press up
    ///     against one, and a body already too close may only move away.
    /// </summary>
    public static bool CanSweepFine(Map map, Point3D loc, int subX, int subY, int dx, int dy, int radius, bool swimming = false)
    {
        if (map == null || map == Map.Internal)
        {
            return true;
        }

        var z = loc.Z;

        return Shapes.CanSweep(
            loc.X,
            loc.Y,
            subX,
            subY,
            dx,
            dy,
            (tx, ty, sx, sy) => FootprintOverlap(map, tx, ty, z, sx, sy, radius, swimming)
        );
    }

    // Movement implementation algorithm
    public static IMovementImpl Impl { get; set; }
    public static int WalkFootDelay { get; set; }
    public static int RunFootDelay { get; set; }
    public static int WalkMountDelay { get; set; }
    public static int RunMountDelay { get; set; }
    public static int TurnDelay { get; set; }
    public static bool SubTileEnabled { get; private set; }

    public static void Configure()
    {
        SubTileEnabled = ServerConfiguration.GetOrUpdateSetting("movement.subTileEnabled", false);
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
