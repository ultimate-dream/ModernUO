using System;
using System.Collections.Generic;
using Server;
using Server.Items;
using Server.Mobiles;
using Server.Tests;
using Xunit;
using static Server.Tests.TimerWheelScope;

namespace UOContent.Tests.Items;

// uohd physics bodies against live Trammel terrain, driven by the real timer wheel.
[Collection("Sequential Pathfinding Tests")]
public class PhysicsItemTests : IDisposable
{
    private static readonly Map _map = Map.Maps[1];
    private readonly List<IEntity> _created = new();
    private readonly TimerWheelScope _clock = new();

    public void Dispose()
    {
        for (var i = _created.Count - 1; i >= 0; i--)
        {
            _created[i].Delete();
        }

        _clock.Dispose();
    }

    private static Point3D At(int x, int y)
    {
        _map.GetAverageZ(x, y, out _, out var z, out _);
        return new Point3D(x, y, (sbyte)z);
    }

    private T Place<T>(T item, int x, int y) where T : Item
    {
        item.MoveToWorld(At(x, y), _map);
        _created.Add(item);
        return item;
    }

    private Sphere PlaceSphere(int x, int y) => Place(new Sphere(), x, y);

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

    // Walks east in fine steps until the mobile has gone `tiles` tiles.
    private static void WalkEast(Mobile m, int tiles, bool running)
    {
        var dir = Direction.East | (running ? Direction.Running : 0);
        m.Direction = Direction.East;

        var step = Server.Mobile.FineStepDefault;

        for (var i = 0; i < (tiles * Server.Mobile.FineUnitsPerTile + step - 1) / step; i++)
        {
            m.MoveFine(dir, 4, step);
            RunFor(running ? 60 : 110);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WalkingIntoSphere_RollsItAwayThenItStops(bool running)
    {
        PhysicsItem.Initialize();

        var sphere = PlaceSphere(1500, 1600);
        var walker = Walker(1497, 1600);

        WalkEast(walker, 3, running);

        Assert.True(sphere.X > 1500, $"the sphere should roll east, away from the walker (at {sphere.Location})");
        Assert.Equal(1600, sphere.Y);

        // Friction brings it to rest: after a while its position (including sub-tile) stops changing.
        RunFor(15000);
        var rest = (sphere.Location, sphere.SubX, sphere.SubY);
        RunFor(2000);
        Assert.Equal(rest, (sphere.Location, sphere.SubX, sphere.SubY));
    }

    [Fact]
    public void RunningKicksFurtherThanWalking()
    {
        PhysicsItem.Initialize();

        var walked = PlaceSphere(1500, 1600);
        WalkEast(Walker(1497, 1600), 3, false);
        RunFor(15000);

        var ran = PlaceSphere(1500, 1610);
        WalkEast(Walker(1497, 1610), 3, true);
        RunFor(15000);

        Assert.True(ran.X - 1500 > walked.X - 1500, $"run kick {ran.X - 1500} tiles vs walk kick {walked.X - 1500}");
    }

    [Fact]
    public void WalkingPastSideways_DoesNotKick()
    {
        PhysicsItem.Initialize();

        // The walker's path passes a tile north of the sphere: close, but never stepping into it.
        var sphere = PlaceSphere(1500, 1601);
        WalkEast(Walker(1497, 1600), 5, true);
        RunFor(2000);

        Assert.Equal(new Point3D(1500, 1601, sphere.Z), sphere.Location);
        Assert.Equal((0, 0), (sphere.SubX, sphere.SubY)); // the tile centre
    }

    [Fact]
    public void Box_IsShovedAShortWay()
    {
        PhysicsItem.Initialize();

        var box = Place(new Cube(), 1500, 1600);
        WalkEast(Walker(1497, 1600), 3, false);
        RunFor(5000);

        Assert.InRange(box.X, 1500, 1502);
        Assert.True(box.X > 1500 || box.SubX > 0, $"the box should move east (at {box.Location})");
    }

    [Fact]
    public void Barrel_WalkedIntoStaysUpright_RunIntoKnocksOverAndRolls()
    {
        PhysicsItem.Initialize();

        var walked = Place(new PhysicsBarrel(), 1500, 1600);
        WalkEast(Walker(1497, 1600), 3, false);
        RunFor(5000);
        Assert.True(walked.PhysicsState.Upright);

        var ran = Place(new PhysicsBarrel(), 1500, 1610);
        WalkEast(Walker(1497, 1610), 3, true);
        RunFor(15000);

        Assert.False(ran.PhysicsState.Upright);
        Assert.True(ran.X - 1500 > walked.X - 1500 + 2, $"knocked-over barrel rolled to {ran.X}, shoved one to {walked.X}");
    }

    [Fact]
    public void PickedUpBarrel_IsDroppedUpright()
    {
        PhysicsItem.Initialize();

        var barrel = Place(new PhysicsBarrel(), 1500, 1600);
        WalkEast(Walker(1497, 1600), 3, true);
        RunFor(15000);
        Assert.False(barrel.PhysicsState.Upright);

        var bag = new Bag();
        _created.Add(bag);
        bag.DropItem(barrel);
        Assert.Equal(bag, barrel.Parent);

        barrel.MoveToWorld(At(1495, 1600), _map);
        Assert.True(barrel.PhysicsState.Upright);
        Assert.True(barrel.PhysicsState.Asleep);
    }

    [Fact]
    public void RollingSphere_KnocksAnotherBody()
    {
        PhysicsItem.Initialize();

        PlaceSphere(1500, 1600);
        var target = Place(new Cube(), 1503, 1600);
        WalkEast(Walker(1497, 1600), 3, true);
        RunFor(15000);

        Assert.True(target.X > 1503 || target.SubX > 0, $"the box should be knocked east (at {target.Location})");
    }
}
