using System;
using System.Collections.Generic;
using Server;
using Server.Mobiles;
using Server.Network;
using Server.Tests.Network;
using Uohd.World;
using Xunit;

namespace UOContent.Tests.Movement;

// uohd sub-tile footprints: a thin wall blocks only the strip of its tile it stands on.
[Collection("Sequential Pathfinding Tests")]
public class FootprintMovementTests : IDisposable
{
    // "wooden wall" standing on its tile's south edge (footprint: the last rows of the tile).
    private const int SouthEdgeWall = 0x0007;

    // An impassable item with no footprint: it fills its tile.
    private const int FullTileBlocker = 0x0001;

    private static readonly Map _map = Map.Maps[1];
    private readonly List<IEntity> _created = new();
    private readonly ItemData _originalWallData;
    private readonly ItemData _originalBlockerData;

    public FootprintMovementTests()
    {
        Server.Movement.Movement.EnsureFootprints();

        // The test data has no client tiledata: give the wall its real flags (impassable, 20 high).
        _originalWallData = TileData.ItemTable[SouthEdgeWall];
        TileData.ItemTable[SouthEdgeWall] = new ItemData("wooden wall", TileFlag.Impassable | TileFlag.Wall, 255, 0, 0, 0, 0, 20);
        _originalBlockerData = TileData.ItemTable[FullTileBlocker];
        TileData.ItemTable[FullTileBlocker] = new ItemData("crate", TileFlag.Impassable, 255, 0, 0, 0, 0, 20);
    }

    public void Dispose()
    {
        for (var i = _created.Count - 1; i >= 0; i--)
        {
            _created[i].Delete();
        }

        TileData.ItemTable[SouthEdgeWall] = _originalWallData;
        TileData.ItemTable[FullTileBlocker] = _originalBlockerData;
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

    // Fine steps (default 6 of 22 units); North is fine direction 0, South 8.
    private static void Walk(Mobile m, Direction d, int fineDir, int steps, int step = Server.Mobile.FineStepDefault)
    {
        m.Direction = d;

        for (var i = 0; i < steps; i++)
        {
            m.MoveFine(d, fineDir, step);
        }
    }

    [Fact]
    public void BackpedalPreservesFacingAndChecksTheWallBehind()
    {
        var walker = Walker(1500, 1598);
        walker.SetFineFacing(0);
        var backward = (Direction)Uohd.Movement.MovementPolicyWire.Backpedal;
        Assert.Equal(walker.GetMoveDelay(Direction.North, 0, 6), walker.GetMoveDelay(backward, 0, 6));
        Assert.True(walker.MoveFine(backward, 0, 6));
        Assert.Equal(6, walker.SubY);
        Assert.Equal(Direction.North, walker.Direction);
        Assert.Equal(0, walker.FineFacing);
        Assert.True(walker.MoveFine(Direction.North, 0, 6));
        Assert.Equal(0, walker.SubY);
        Wall(1500, 1598);
        Assert.False(walker.MoveFine(backward, 0, 6));
        Assert.Equal(0, walker.SubY);
        Assert.Equal(Direction.North, walker.Direction);
    }

    [Fact]
    public void FootprintsAreLoaded()
    {
        Assert.True(Shapes.HasFootprint(SouthEdgeWall));
        // Signed sub-positions: the wall's strip is the tile's last three rows (+8..+10).
        Assert.True(Shapes.Blocks(SouthEdgeWall, 0, 10, 1));
        Assert.False(Shapes.Blocks(SouthEdgeWall, 0, -6, 1));

        // A body reaches its radius beyond its centre: 6 cells from +2 touches row +8.
        Assert.True(Shapes.Blocks(SouthEdgeWall, 0, 2, Shapes.BodyRadius));
        Assert.False(Shapes.Blocks(SouthEdgeWall, 0, 1, Shapes.BodyRadius));
    }

    [Fact]
    public void BodyDisc_IsRoundAndReachesNeighbouringTiles()
    {
        Assert.Equal(9, Shapes.FilledOverlap(0, 0, 1)); // radius 1: a 3x3 square
        Assert.Equal(1, Shapes.FilledOverlap(0, 0, 0)); // the classic point body

        // A body 6 cells from the north edge just reaches the tile to the north; one at the centre doesn't.
        Shapes.Reach(-11 + Shapes.BodyRadius - 1, Shapes.BodyRadius, out var lo, out var hi);
        Assert.Equal((-1, 0), (lo, hi));
        Shapes.Reach(0, Shapes.BodyRadius, out lo, out hi);
        Assert.Equal((0, 0), (lo, hi));

        // Relative to the tile to the north, that body is at +16: one row of its disc is inside.
        Assert.True(Shapes.FilledOverlap(0, -11 + Shapes.BodyRadius - 1 + 22, Shapes.BodyRadius) > 0);
        Assert.Equal(0, Shapes.FilledOverlap(0, -11 + Shapes.BodyRadius + 22, Shapes.BodyRadius));
    }

    [Fact]
    public void FromBehind_AWalkerStepsOntoTheWallsTileUpToTheWall()
    {
        Wall(1500, 1600);
        var walker = Walker(1500, 1598);

        Walk(walker, Direction.South, 8, 16);

        // 6-unit steps reach -2 on the wall's tile; the next (to +4) would bring the body's disc
        // (radius 6) onto the strip at +7.
        Assert.Equal(1600, walker.Y);
        Assert.Equal(-2, walker.SubY);
    }

    [Fact]
    public void FromBehind_AWalkerCannotLeaveTheTileThroughTheWall()
    {
        // 8-unit steps from the tile centre land at -4 then +4 on the wall's tile, and the next one
        // would land in the tile beyond the wall: every point on the way is checked, so it stops.
        Wall(1500, 1600);
        var walker = Walker(1500, 1598);

        Walk(walker, Direction.South, 8, 12, 8);

        Assert.Equal(1600, walker.Y);
    }

    [Fact]
    public void Sweep_ChecksEveryPointNotJustTheLanding()
    {
        // A two-cell wall at absolute y 5..6 of tile 0 (overlap > 0 there), crossed by one step.
        int Overlap(int tx, int ty, int sx, int sy) => ty == 0 && sy is >= 5 and <= 6 ? 3 : 0;

        Assert.False(Shapes.CanSweep(0, 0, 0, 2, 0, 6, Overlap)); // lands at 8, beyond the wall
        Assert.True(Shapes.CanSweep(0, 0, 0, -6, 0, 6, Overlap)); // lands at 0, short of it
        Assert.True(Shapes.CanSweep(0, 0, 0, 2, 0, 0, Overlap));  // a turn
    }

    [Fact]
    public void Sweep_FromInsideAFootprint_OnlyLeads_Out()
    {
        // Depth falls off from the tile centre: 4 at the centre, 2 one cell away, 0 beyond.
        int Overlap(int tx, int ty, int sx, int sy) => Math.Max(0, 4 - 2 * Math.Max(Math.Abs(sx), Math.Abs(sy)));

        Assert.True(Shapes.CanSweep(0, 0, 0, 0, 2, 0, Overlap));   // centre -> out
        Assert.True(Shapes.CanSweep(0, 0, 1, 0, 2, 0, Overlap));   // shallower -> out
        Assert.False(Shapes.CanSweep(0, 0, 1, 0, -1, 0, Overlap)); // shallower -> deeper
        Assert.False(Shapes.CanSweep(0, 0, 1, 0, -2, 0, Overlap)); // through the deepest point
    }

    [Fact]
    public void Sweep_FromInsideAFootprint_MayMoveAlongItButNotIntoAnother()
    {
        // A door swung onto the body: depth 2 across the strip y -2..2, clear outside it; a second
        // obstacle at x 6..7.
        int Overlap(int tx, int ty, int sx, int sy) => sx is >= 6 and <= 7 ? 3 : Math.Abs(sy) <= 2 ? 2 : 0;

        Assert.True(Shapes.CanSweep(0, 0, 0, 0, 3, 0, Overlap));   // along the door at the same depth
        Assert.True(Shapes.CanSweep(0, 0, 0, 0, 0, 4, Overlap));   // straight out
        Assert.False(Shapes.CanSweep(0, 0, 0, 0, 7, 0, Overlap));  // along it into the other obstacle
        // Out of the door, then into the other obstacle within one step: blocked.
        int Corner(int tx, int ty, int sx, int sy) => sy <= 0 ? 2 : sy >= 3 ? 3 : 0;
        Assert.False(Shapes.CanSweep(0, 0, 0, 0, 0, 4, Corner));
        Assert.True(Shapes.CanSweep(0, 0, 0, 0, 0, 2, Corner));
    }

    // Britain's Sweet Dreams inn: a stone foundation (z 10..18) under the porch boards (z 20), with
    // the body climbing to it from a stair at z 15 or 17.
    [Theory]
    [InlineData(10, 18, 15, 20, false)]           // foundation under a floor in reach: part of the floor
    [InlineData(10, 18, 17, 20, false)]
    [InlineData(10, 18, 15, int.MinValue, true)]  // the same foundation with no floor over it
    [InlineData(20, 40, 20, 40, true)]            // a wall under the storey above: that floor is out of reach
    [InlineData(20, 40, 20, int.MinValue, true)]  // a wall at body height
    [InlineData(0, 10, 10, int.MinValue, false)]  // below the feet
    [InlineData(36, 56, 20, int.MinValue, false)] // above the head
    public void OverlapsBody_IgnoresWhatIsBuriedUnderAReachableFloor(int itemZ, int itemTop, int z, int floorZ, bool blocks)
    {
        var floor = floorZ <= Shapes.FloorReach(z) ? floorZ : int.MinValue;
        Assert.Equal(blocks, Shapes.OverlapsBody(itemZ, itemTop, z, floor));
    }

    [Theory]
    [InlineData(SouthEdgeWall, 0, 0, true)] // the wall stands between the body and the viewer
    [InlineData(0x0122, 0, 0, false)]       // a north-edge arch is behind a body at the centre
    [InlineData(0x0124, 0, 0, false)]       // so is a west-edge one
    [InlineData(0x241C, 0, -8, true)]       // north of a central urn: hidden by it
    [InlineData(0x241C, 0, 8, false)]       // south of it: in front
    [InlineData(0x241C, 10, -10, false)]    // far to the side: different screen columns
    public void IsBehind_ComparesScreenDepthWithinTheBodysColumns(int itemId, int subX, int subY, bool behind)
    {
        Assert.Equal(behind, Shapes.IsBehind(itemId, subX, subY));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(10, 0, 10)]
    [InlineData(11, 1, -11)]
    [InlineData(-11, 0, -11)]
    [InlineData(-12, -1, 10)]
    [InlineData(22 * 5 + 3, 5, 3)]
    public void Split_UsesCanonicalSubPositions(int abs, int tile, int sub)
    {
        Shapes.Split(abs, out var t, out var s);

        Assert.Equal((tile, sub), (t, s));
    }

    // The client checks the ack's sub-position against its prediction and resyncs on a mismatch; a
    // resync per step lets it send the next step at once, so a stale ack makes walking run fast.
    [Fact]
    public void MovementAck_CarriesTheSubPositionAfterTheStep()
    {
        var walker = Walker(1500, 1598);
        walker.Direction = Direction.South;

        using var ns = PacketTestUtilities.CreateTestNetState();
        walker.NetState = ns;
        ns.Mobile = walker;

        try
        {
            Assert.True(walker.MoveFine(Direction.South, 8, Server.Mobile.FineStepDefault));

            var sent = ns.SendBuffer.GetReadSpan();
            Assert.Equal(5, sent.Length);
            Assert.Equal(0x22, sent[0]);
            Assert.Equal(Server.Mobile.FineStepDefault, walker.SubY);
            Assert.Equal(walker.SubX, (sbyte)sent[3]);
            Assert.Equal(walker.SubY, (sbyte)sent[4]);
        }
        finally
        {
            walker.NetState = null;
        }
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

        // The wall's face is the seam between the tiles; the body keeps its radius from it, reaching
        // -2 (the next step, to -8, would put it 3 cells from the face).
        Assert.Equal(1601, walker.Y);
        Assert.Equal(-2, walker.SubY);
    }

    [Fact]
    public void ACreaturesTileMove_TreatsItsBodyAsAPoint()
    {
        // AI pathing moves by whole tiles under the classic rules, so it isn't held off walls (and
        // may still pass a wall corner diagonally where those rules allow).
        Wall(1500, 1600);
        var walker = Walker(1500, 1602);
        walker.Direction = Direction.North;

        for (var i = 0; i < 16; i++)
        {
            walker.MoveFine(Direction.North, 0, Server.Mobile.FineStepDefault, Shapes.TileMoveRadius);
        }

        Assert.Equal(1601, walker.Y);
        Assert.Equal(-8, walker.SubY);
    }

    [Fact]
    public void ABodyKeepsClearOfANeighbouringTileAnItemFills()
    {
        // The wall art with no footprint fills its tile: walking up to it from the south, the body
        // stops its radius short of the seam instead of pressing its centre against it.
        Assert.False(Shapes.HasFootprint(FullTileBlocker));
        var wall = new Item(FullTileBlocker) { Movable = false };
        wall.MoveToWorld(At(1500, 1600), _map);
        _created.Add(wall);
        var walker = Walker(1500, 1602);

        Walk(walker, Direction.North, 0, 16);

        Assert.Equal(1601, walker.Y);
        Assert.Equal(-2, walker.SubY);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void CrossingRestoresOuterTargetEvenOnFailure(int radius)
    {
        var m = Walker(1500, 1600);
        m.Direction = Direction.South;
        Wall(1500, 1601);
        Server.Movement.Movement.SetFineTarget(12, 34);
        try
        {
            bool moved = m.MoveFine(Direction.South, 8, 12, radius);
            Assert.Equal(radius > 0, moved);
            Assert.False(Server.Movement.Movement.ItemBlocks(SouthEdgeWall, 12, 34));
            Assert.True(Server.Movement.Movement.ItemBlocks(SouthEdgeWall, 1500, 1601));
        }
        finally
        {
            Server.Movement.Movement.ClearFineTarget();
        }
    }
}
