using System;
using System.Collections.Generic;
using Server;
using Server.Mobiles;
using Uohd.World;
using Xunit;

namespace UOContent.Tests.Movement;

// uohd sub-tile footprints: a thin wall blocks only the strip of its tile it stands on.
[Collection("Sequential Pathfinding Tests")]
public class FootprintMovementTests : IDisposable
{
    // "wooden wall" standing on its tile's south edge (footprint: the last rows of the tile).
    private const int SouthEdgeWall = 0x0007;

    private static readonly Map _map = Map.Maps[1];
    private readonly List<IEntity> _created = new();
    private readonly ItemData _originalWallData;

    public FootprintMovementTests()
    {
        Server.Movement.Movement.EnsureFootprints();

        // The test data has no client tiledata: give the wall its real flags (impassable, 20 high).
        _originalWallData = TileData.ItemTable[SouthEdgeWall];
        TileData.ItemTable[SouthEdgeWall] = new ItemData("wooden wall", TileFlag.Impassable | TileFlag.Wall, 255, 0, 0, 0, 0, 20);
    }

    public void Dispose()
    {
        for (var i = _created.Count - 1; i >= 0; i--)
        {
            _created[i].Delete();
        }

        TileData.ItemTable[SouthEdgeWall] = _originalWallData;
    }

    private static Point3D At(int x, int y)
    {
        _map.GetAverageZ(x, y, out _, out var z, out _);
        return new Point3D(x, y, (sbyte)z);
    }

    private PlayerMobile Walker(int x, int y)
    {
        var p = new PlayerMobile(World.NewMobile);
        p.DefaultMobileInit();
        p.Player = true;
        p.Body = 0x190;
        p.Str = p.Dex = p.Int = 100;
        p.MoveToWorld(At(x, y), _map);
        _created.Add(p);
        return p;
    }

    private void Wall(int x, int y)
    {
        var wall = new Item(SouthEdgeWall) { Movable = false };
        wall.MoveToWorld(At(x, y), _map);
        _created.Add(wall);
    }

    // Fine steps of a quarter tile; North is fine direction 0, South 8.
    private static void Walk(Mobile m, Direction d, int fineDir, int steps)
    {
        m.Direction = d;

        for (var i = 0; i < steps; i++)
        {
            m.MoveFine(d, fineDir, 4);
        }
    }

    [Fact]
    public void FootprintsAreLoaded()
    {
        Assert.True(Footprints.HasFootprint(SouthEdgeWall));
        Assert.True(Footprints.Blocks(SouthEdgeWall, 8, 15));
        Assert.False(Footprints.Blocks(SouthEdgeWall, 8, 4));
    }

    [Fact]
    public void FromBehind_AWalkerStepsOntoTheWallsTileUpToTheWall()
    {
        Wall(1500, 1600);
        var walker = Walker(1500, 1598);

        Walk(walker, Direction.South, 8, 16);

        Assert.Equal(1600, walker.Y);
        Assert.InRange(walker.SubY, 4, 11); // beside the wall, short of its strip
    }

    [Fact]
    public void WithoutFootprints_TheWholeTileBlocks()
    {
        // The same wall art with its footprint ignored: as before, its whole tile is out of reach.
        Wall(1500, 1600);
        var walker = Walker(1500, 1598);
        Server.Movement.Movement.ClearFineTarget();

        Assert.False(Server.Movement.Movement.CheckMovement(walker, _map, new Point3D(1500, 1599, walker.Z), Direction.South, out _));
    }

    [Fact]
    public void FromTheFront_TheWallStillBlocks()
    {
        Wall(1500, 1600);
        var walker = Walker(1500, 1602);

        Walk(walker, Direction.North, 0, 16);

        Assert.Equal(1601, walker.Y);
    }
}
