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
using Uohd.Movement;
using Uohd.World;
using Uohd.WorldModels;

namespace Server.Movement;

public static class Movement
{
    public static FineTarget CurrentTarget { get; internal set; }

    public static void SetFineTarget(int x, int y)
    {
        EnsureFootprints();
        CurrentTarget = new FineTarget(x, y);
    }

    public static void ClearFineTarget() => CurrentTarget = FineTarget.None;

    public static bool TryGetWetSupportZ(Map map, int x, int y, int nearZ, out int wetZ)
    {
        var source = new ServerColumnSource(map);
        return WaterSupport.TryGetWetSupportZ(ref source, x, y, nearZ, out wetZ);
    }

    public static bool IsWetSupportAt(Map map, Point3D loc)
    {
        var source = new ServerColumnSource(map);
        return WaterSupport.IsWetSupportAt(ref source, loc.X, loc.Y, loc.Z);
    }

    public static SwimState Swimming(Mobile actor, Map map, Point3D loc)
    {
        var caps = new SwimCapabilities(actor.CanSwim, actor.Player, actor.Alive, actor.Body.IsHuman,
            actor.Mounted, actor.Flying);
        bool wet = caps.IsPlayer && caps.Alive && caps.IsHuman && !caps.Mounted && !caps.Flying &&
            IsWetSupportAt(map, loc);
        return WaterSupport.Resolve(caps, wet, !wet && actor.LandingJumpIsWet);
    }

    public static bool CanFitWetLanding(Map map, int x, int y, int z, int height)
    {
        var source = new ServerColumnSource(map);
        return WaterSupport.CanFitWetLanding(ref source, x, y, z, height);
    }

    public static bool ItemBlocks(int itemId, int x, int y)
    {
        if (!CurrentTarget.Valid || CurrentTarget.X != x || CurrentTarget.Y != y) { return true; }
        int id = itemId & TileData.MaxItemValue;
        var item = new TileItemSample(TileItemKind.Item, id, 0, TileData.ItemTable[id].Height, ServerColumnSource.Flags(id));
        var footprints = new ServerFootprintSource();
        return SubTileWalker.ItemBlocks(ref footprints, item, CurrentTarget, x, y);
    }

    public static void EnsureFootprints()
    {
        if (!Shapes.Loaded)
        {
            Shapes.Load(Path.Combine(Core.BaseDirectory, "Data", "shapes.jsonl"));
        }
        ServerFootprintSource.EnsureWorldModels();
    }

    public static int FootprintOverlap(Map map, int x, int y, int z, int subX, int subY, int radius, bool swimming = false)
    {
        if (map == null || map == Map.Internal) { return 0; }
        EnsureFootprints();
        var source = new ServerColumnSource(map);
        var footprints = new ServerFootprintSource();
        var body = new FineBody(x, y, z, (sbyte)subX, (sbyte)subY, radius, swimming);
        return SubTileWalker.FootprintOverlap(ref source, ref footprints, body);
    }

    public static bool CanSweepFine(Map map, Point3D loc, int subX, int subY, int dx, int dy, int radius, bool swimming = false)
    {
        if (map == null || map == Map.Internal) { return true; }
        EnsureFootprints();
        var source = new ServerColumnSource(map);
        var footprints = new ServerFootprintSource();
        var body = new FineBody(loc.X, loc.Y, loc.Z, (sbyte)subX, (sbyte)subY, radius, swimming);
        return SubTileWalker.CanSweepFine(ref source, ref footprints, body, dx, dy);
    }

    // Movement implementation algorithm
    public static IMovementImpl Impl { get; set; }
    public static int WalkFootDelay { get; set; }
    public static int RunFootDelay { get; set; }
    public static int WalkMountDelay { get; set; }
    public static int RunMountDelay { get; set; }
    public static int TurnDelay { get; set; }
    public static bool FlightEnabled { get; private set; }
    public static bool SubTileEnabled { get; private set; }

    public static void Configure()
    {
        FlightEnabled = ServerConfiguration.GetOrUpdateSetting("movement.flightEnabled", false);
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
        var delta = FineDirection.GetDelta(FineDirection.FromLegacy((int)d), count);
        x += delta.X;
        y += delta.Y;
    }
}

public interface IMovementImpl
{
    bool CheckMovement(Mobile m, Direction d, out int newZ);
    bool CheckMovement(Mobile m, Map map, Point3D loc, Direction d, out int newZ);
}
