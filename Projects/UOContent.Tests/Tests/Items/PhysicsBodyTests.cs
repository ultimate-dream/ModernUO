using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Server;
using Server.Gumps;
using Server.Items;
using Server.Mobiles;
using Server.Network;
using Server.Physics;
using Server.Tests;
using Server.Tests.Network;
using Uohd.Physics;
using Xunit;
using static Server.Tests.TimerWheelScope;
using MovementSettings = Server.Movement.Movement;

namespace UOContent.Tests.Items;

// Moving items against live Trammel terrain, driven by the real packet handlers and timer wheel.
[Collection("Sequential Pathfinding Tests")]
public class PhysicsBodyTests : IDisposable
{
    private const uint Ground = 0xFFFFFFFF;
    private static readonly Map _map = Map.Maps[1];

    private readonly TimerWheelScope _clock = new();
    private readonly MobileTestHarness _world = new();
    private readonly Expansion _expansion = Core.Expansion;
    private readonly bool _flight = MovementSettings.FlightEnabled;

    public PhysicsBodyTests()
    {
        PhysicsBodies.Initialize();
        Core.Expansion = Expansion.AOS; // it refuses drops onto a mobile, which the flyer is
        ServerConfiguration.SetSetting("movement.flightEnabled", true);
        MovementSettings.Configure();
    }

    public void Dispose()
    {
        CoalOnTheGround(); // tracks the rocks a failed test left, so that they go too
        _world.Dispose();
        RunFor(200);
        var left = PhysicsBodies.ActiveCount;
        Core.Expansion = _expansion;
        ServerConfiguration.SetSetting("movement.flightEnabled", _flight);
        MovementSettings.Configure();
        _clock.Dispose();
        Assert.Equal(0, left);
    }

    private sealed class RefusingItem : Item
    {
        public RefusingItem() : base(0xF51)
        {
        }

        public int Asked { get; private set; }

        public override bool OnDroppedToWorld(Mobile from, Point3D p)
        {
            Asked++;
            Assert.Equal(from.Location, p); // never the requested tile
            return false;
        }
    }

    private static Point3D At(int x, int y) => new(x, y, _map.GetAverageZ(x, y));

    private PlayerMobile Player(NetState state, int x, int y)
    {
        var player = _world.NewPlayer();
        player.Player = true;
        player.Body = 400;
        player.Str = player.Dex = player.Int = 100;
        player.Hits = player.Stam = 100;
        player.AddItem(new Backpack());

        if (state != null)
        {
            state.Account = new MockAccount();
            state.Mobile = player;
            player.NetState = state;
        }

        player.MoveToWorld(At(x, y), _map);
        player.Direction = Direction.East;
        return player;
    }

    private PlayerMobile Flyer(NetState state)
    {
        var player = Player(state, 1500, 1600);
        player.BodyMod = PolymorphEntry.Dragon.BodyID;
        Command(state, FlightWire.Takeoff);
        RunFor(1200);
        Command(state, FlightWire.Control(FlightKeys.Flap | FlightKeys.Down));
        RunFor(600);
        Assert.True(player.InCreatureFlight, $"it should fly (at {player.Location})");
        Assert.True(player.TryGetFlightDrop(out var body));
        Assert.True(body.VX > 0);
        Assert.True(player.Z > At(player.X, player.Y).Z + 5, $"at {player.Location} over {At(player.X, player.Y)}");
        return player;
    }

    private static void Command(NetState state, string command)
    {
        var payload = new byte[command.Length + 2];
        payload[0] = 0xC7;
        Encoding.ASCII.GetBytes(command, 0, command.Length, payload, 1);
        IncomingPlayerPackets.TextCommand(state, new SpanReader(payload));
    }

    private T Hold<T>(PlayerMobile player, T item) where T : Item
    {
        _world.TrackItem(item);
        player.Backpack.DropItem(item);
        player.NextActionTime = Core.TickCount;
        var payload = new byte[6];
        BinaryPrimitives.WriteUInt32BigEndian(payload, (uint)item.Serial);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), (ushort)item.Amount);
        IncomingItemPackets.LiftReq(player.NetState, new SpanReader(payload));
        Assert.Same(item, player.Holding);
        return item;
    }

    private static void Drop(NetState state, Item item, int x, int y, int z, uint target)
    {
        var grid = state.ContainerGridLines;
        var payload = new byte[grid ? 16 : 13];
        BinaryPrimitives.WriteUInt32BigEndian(payload, (uint)item.Serial);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), (ushort)x);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6), (ushort)y);
        payload[8] = (byte)(sbyte)z;
        BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(grid ? 10 : 9), target);

        if (grid)
        {
            payload[14] = 5; // the sub-tile position under the mouse
            payload[15] = unchecked((byte)-7);
        }

        IncomingItemPackets.DropReq(state, new SpanReader(payload));
    }

    // The offsets in the state's send buffer of the item's world packets and body snapshots.
    private static (int world, List<(int at, BodyState body)> bodies) Sent(NetState state, Item item)
    {
        var bytes = state.SendBuffer.GetReadSpan().ToArray();
        var bodies = new List<(int, BodyState)>();
        var world = -1;

        for (var i = 0; i + 9 < bytes.Length; i++)
        {
            if (bytes[i] == 0xFE && i + BodyWire.Length <= bytes.Length &&
                BodyWire.TryDecode(bytes[i..(i + BodyWire.Length)], out var serial, out var body) &&
                serial == (uint)item.Serial)
            {
                bodies.Add((i, body));
            }
            else if (world < 0 && (bytes[i] == 0xF3 &&
                         BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i + 4)) == (uint)item.Serial ||
                         bytes[i] == 0x1A &&
                         (BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i + 3)) & 0x7FFFFFFF) == (uint)item.Serial))
            {
                world = i;
            }
        }

        return (world, bodies);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BlockedFlightCanClimbAway(bool wall)
    {
        var original = TileData.ItemTable[0xE3D];
        try
        {
            TileData.ItemTable[0xE3D] = new ItemData("obstacle", TileFlag.Impassable, 255, 0, 0, 0, 0, 8);
            if (wall)
            {
                FlyAgainstWall();
            }
            else
            {
                LandOnObstruction();
            }
        }
        finally
        {
            TileData.ItemTable[0xE3D] = original;
        }
    }

    private void LandOnObstruction()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Flyer(state);
        var ground = At(player.X, player.Y);
        for (int x = 0; x < 4; x++)
        {
            _world.TrackItem(new Item(0xE3D)).MoveToWorld(new Point3D(ground.X + x, ground.Y, ground.Z + 3), _map);
        }
        for (int i = 0; i < 4; i++)
        {
            Command(state, FlightWire.Control(FlightKeys.Land));
            RunFor(500);
        }
        Assert.True(player.InCreatureFlight);
        int stopped = player.Z;
        Assert.InRange(stopped - ground.Z, 11, 14);
        Command(state, FlightWire.Control(FlightKeys.Down | FlightKeys.Flap));
        RunFor(600);
        Assert.True(player.InCreatureFlight && player.Z > stopped);
    }

    private void FlyAgainstWall()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Player(state, 1500, 1600);
        int floor = player.Z;
        player.BodyMod = PolymorphEntry.Dragon.BodyID;
        var wall = new Item(0xE3D) { Movable = false };
        _world.TrackItem(wall);
        wall.MoveToWorld(new Point3D(player.X + 2, player.Y, floor + 18), _map);
        Command(state, FlightWire.Takeoff);
        RunFor(500);
        Command(state, FlightWire.Control(FlightKeys.Flap));
        RunFor(650);
        Assert.True(player.TryGetFlightDrop(out var stopped));
        Assert.Equal(0, stopped.VX);
        Assert.True(player.X < wall.X);
        Assert.Equal(floor + CreatureFlight.LiftHeight, player.Z);
        for (int i = 0; i < 4; i++)
        {
            Command(state, FlightWire.Control(FlightKeys.Down | FlightKeys.Flap));
            RunFor(500);
        }
        Assert.True(player.InCreatureFlight);
        Assert.True(player.X > wall.X);
        Assert.True(player.Z > floor + CreatureFlight.LiftHeight);
    }

    [Fact]
    public void GiftDroppedAtFlightCeilingStartsAboveSignedWorldHeightAndLands()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Player(state, 1500, 1600);
        player.BodyMod = PolymorphEntry.Dragon.BodyID;
        Command(state, FlightWire.Takeoff);
        for (int i = 0; i < 48; i++)
        {
            Command(state, FlightWire.Control(FlightKeys.Flap | FlightKeys.Down | FlightKeys.Right));
            RunFor(500);
        }
        var gift = Hold(player, new PhysicsGiftCube());
        state.SendBuffer.CommitRead(state.SendBuffer.GetReadSpan().Length);
        Drop(state, gift, player.X, player.Y, 0, Ground);
        Assert.True(PhysicsBodies.TryGetState(gift, out var released));
        Assert.Equal(SpherePhysics.ZToQ(FlightWire.Ceiling), released.Z);
        Assert.Equal(released.Z, Sent(state, gift).bodies[0].body.Z);
        RunFor(500);
        Assert.True(PhysicsBodies.TryGetState(gift, out var falling));
        Assert.InRange(falling.Z, SpherePhysics.ZToQ(128), released.Z - 1);
        Assert.True(RunUntil(() => PhysicsBodies.ActiveCount == 0, 65000));
        Assert.Equal(At(gift.X, gift.Y).Z, gift.Z);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(true, 3)]
    [InlineData(true, 4)]
    public void GroundDropInFlight_LeavesTheFlyerWithItsVelocityThenLands(bool far, int kind)
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Flyer(state);
        Item item = kind switch
        {
            1 => new PhysicsGiftCube(),
            2 => new PhysicsGiftLong(),
            3 => new PhysicsGiftTall(),
            4 => new Item(0xE3D), // a large crate: solid, but not to the flyer
            _ => new Dagger()
        };
        Hold(player, item);
        Assert.True(player.TryGetFlightDrop(out var flight));
        var from = player.Location;
        state.SendBuffer.CommitRead(state.SendBuffer.GetReadSpan().Length);

        var target = far ? At(1000, 1000) : At(player.X + 1, player.Y);
        Drop(state, item, target.X, target.Y, target.Z, Ground);

        Assert.Null(player.Holding);
        Assert.Null(item.Parent);
        Assert.Equal(_map, item.Map);
        Assert.Equal(from, item.Location);
        Assert.Equal((player.SubX, player.SubY), (item.SubX, item.SubY));
        Assert.True(PhysicsBodies.TryGetState(item, out var body));
        Assert.Equal((flight.X, flight.Y, flight.Z), (body.X, body.Y, body.Z));
        Assert.Equal((flight.VX, flight.VY, flight.VZ), (body.VX, body.VY, body.VZ));
        Assert.Equal(kind is 0 or 4 ? BodyShape.Sphere : (BodyShape)(6 + kind), body.Shape);

        var (world, bodies) = Sent(state, item);
        Assert.True(world >= 0, "the client must get the item itself");
        Assert.NotEmpty(bodies);
        Assert.True(world < bodies[0].at, "the item must come before its motion");
        Assert.Equal(body.VX, bodies[0].body.VX);

        var top = item.Z;
        // A steep climb can carry the item upward for more than half a second.
        // Check both halves of the arc and bound the return by its release velocity.
        Assert.True(body.VZ > 0);
        RunFor(200);
        Assert.True(item.Z > top, "it should continue climbing after release");
        int returnTicks = (int)(2 * body.VZ / SpherePhysics.Gravity) + 3;
        RunFor(returnTicks * SpherePhysics.TickMs - 200);
        Assert.True(item.Z < top, "it should fall");
        Assert.True(player.InCreatureFlight, "the flyer should fly on");
        Assert.True(player.X > from.X + 1, $"the flyer should fly on (at {player.Location}, from {from})");
        Assert.True(RunUntil(() => PhysicsBodies.ActiveCount == 0, 65000), "it should come to rest");
        Assert.True(item.X > from.X, $"it should keep moving east (at {item.Location}, from {from})");
        Assert.Equal(At(item.X, item.Y).Z, item.Z); // the test map is flat
        var rest = (item.Location, item.SubX, item.SubY);
        RunFor(1000);
        Assert.Equal(rest, (item.Location, item.SubX, item.SubY));
    }

    [Fact]
    public void RefusedGroundDropInFlight_ReturnsTheItem()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Flyer(state);
        var item = Hold(player, new RefusingItem());

        Drop(state, item, player.X, player.Y, player.Z, Ground);

        Assert.Equal(1, item.Asked);
        Assert.Same(player.Backpack, item.Parent);
        Assert.Equal(0, PhysicsBodies.ActiveCount);
        Assert.False(player.IsReleasingInFlight);
    }

    [Fact]
    public void ContainerDropInFlight_StaysAContainerDrop()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Flyer(state);
        var item = Hold(player, new Dagger());

        Drop(state, item, 50, 60, 0, (uint)player.Backpack.Serial);

        Assert.Same(player.Backpack, item.Parent);
        Assert.Equal(0, PhysicsBodies.ActiveCount);

        // A container out of reach refuses the item, which is not let go of instead.
        var chest = _world.TrackItem(new WoodenBox());
        chest.MoveToWorld(At(1480, 1600), _map);
        item = Hold(player, new Dagger());
        Drop(state, item, 50, 60, 0, (uint)chest.Serial);
        Assert.Same(player.Backpack, item.Parent);
        Assert.Equal(0, PhysicsBodies.ActiveCount);
    }

    [Fact]
    public void GroundDropOnFoot_IsUnchanged()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Player(state, 1500, 1600);
        var item = Hold(player, new Dagger());
        Drop(state, item, 1000, 1000, 0, Ground);
        Assert.Same(player.Backpack, item.Parent);

        item = Hold(player, new Dagger());
        var target = At(1501, 1600);
        Drop(state, item, target.X, target.Y, target.Z, Ground);
        Assert.Equal((1501, 1600), (item.X, item.Y));
        Assert.Equal(state.ContainerGridLines ? (5, -7) : (0, 0), (item.SubX, item.SubY));
        Assert.Equal(0, PhysicsBodies.ActiveCount);
        Assert.Empty(Sent(state, item).bodies);
    }

    [Fact]
    public void MovingItem_StopsBeingABodyWhenTakenPlacedOrDeleted()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Flyer(state);

        Dagger Release()
        {
            Command(state, FlightWire.Control(FlightKeys.Down)); // climbs; silence would land the flyer
            RunFor(200);
            Assert.True(player.InCreatureFlight, $"it should still fly (at {player.Location})");
            var item = Hold(player, new Dagger());
            Drop(state, item, player.X, player.Y, player.Z, Ground);
            Assert.True(PhysicsBodies.TryGetState(item, out _), $"{item.Parent} {item.Location} {player.Location}");
            RunFor(100);
            return item;
        }

        var taken = Release();
        player.Backpack.DropItem(taken);
        RunFor(200);
        Assert.Same(player.Backpack, taken.Parent);
        Assert.Equal(0, PhysicsBodies.ActiveCount);

        var placed = Release();
        placed.MoveToWorld(placed.Location, _map);
        var where = placed.Location;
        Assert.Equal(0, PhysicsBodies.ActiveCount);
        RunFor(200);
        Assert.Equal(where, placed.Location);

        Release().Delete();
        RunFor(200);
        Assert.Equal(0, PhysicsBodies.ActiveCount);
    }

    [Fact]
    public void WorldSave_PutsMovingItemsOnTheGround()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Flyer(state);
        var item = Hold(player, new Dagger());
        Drop(state, item, player.X, player.Y, player.Z, Ground);
        var air = item.Location;

        PhysicsBodies.SettleAll(); // World.Snapshot calls it before it serializes

        Assert.Equal((air.X, air.Y), (item.X, item.Y));
        Assert.True(item.Z < air.Z - 5);
        Assert.Equal(0, PhysicsBodies.ActiveCount);
        Assert.True(Sent(state, item).bodies[^1].body.Asleep);
    }

    private static void WalkEast(Mobile m, int tiles, bool running)
    {
        m.Direction = Direction.East;
        var step = Mobile.FineStepDefault;

        for (var i = 0; i < (tiles * Mobile.FineUnitsPerTile + step - 1) / step; i++)
        {
            m.MoveFine(Direction.East | (running ? Direction.Running : 0), 4, step);
            RunFor(running ? 60 : 110);
        }
    }

    [Theory]
    [InlineData(typeof(PhysicsGiftCube), 0x46A2, 0x21)]
    [InlineData(typeof(PhysicsGiftLong), 0x46A5, 0x48F)]
    [InlineData(typeof(PhysicsGiftTall), 0x46A6, 0x53)]
    public void WalkingIntoAGift_KicksIt(Type type, int graphic, int hue)
    {
        var subTile = MovementSettings.SubTileEnabled;
        ServerConfiguration.SetSetting("movement.subTileEnabled", true);
        MovementSettings.Configure();

        try
        {
            var gift = _world.TrackItem((Item)Activator.CreateInstance(type));
            Assert.Equal((graphic, hue, true), (gift!.ItemID, gift.Hue, gift.Movable));
            gift.MoveToWorld(At(1500, 1600), _map);

            gift.Movable = false;
            var walker = Player(null, 1497, 1600);
            WalkEast(walker, 3, false);
            Assert.Equal((1500, 0), (gift.X, gift.SubX));

            gift.Movable = true;
            walker.MoveToWorld(At(1497, 1600), _map);
            WalkEast(walker, 3, true);
            RunFor(5000);
            Assert.True(gift.X > 1500 || gift.SubX > 0, $"it should move east (at {gift.Location})");
            Assert.Equal(0, PhysicsBodies.ActiveCount);
        }
        finally
        {
            ServerConfiguration.SetSetting("movement.subTileEnabled", subTile);
            MovementSettings.Configure();
        }
    }

    [Fact]
    public void ReleasedItem_KnocksARestingGift()
    {
        var gift = _world.TrackItem(new PhysicsGiftCube());
        gift.MoveToWorld(At(1503, 1600), _map);
        var ball = _world.TrackItem(new Dagger());
        var start = At(1500, 1600);

        PhysicsBodies.Release(ball, _map, new BodyState
        {
            X = SpherePhysics.FromTile(start.X, 0), Y = SpherePhysics.FromTile(start.Y, 0),
            Z = SpherePhysics.ZToQ(start.Z), VX = SpherePhysics.One / 4
        });
        Assert.True(RunUntil(() => PhysicsBodies.ActiveCount == 0, 65000));

        Assert.True(gift.X > 1503 || gift.SubX > 0, $"it should be knocked east (at {gift.Location})");
    }

    // Every piece of coal on the ground of the map, which holds no other.
    private List<Coal> CoalOnTheGround()
    {
        var found = new List<Coal>();

        foreach (var item in World.Items.Values)
        {
            if (item is Coal { Deleted: false, Parent: null } coal && coal.Map == _map)
            {
                found.Add(_world.TrackItem(coal));
            }
        }

        return found;
    }

    private static int Total(List<Coal> coal)
    {
        var total = 0;
        coal.ForEach(c => total += c.Amount);
        return total;
    }

    private void AssertBreaksInto(Coal clump, int count)
    {
        Assert.True(RunUntil(() =>
        {
            var coal = CoalOnTheGround();
            Assert.Equal(count, Total(coal));
            Assert.True(clump.Amount == 1 || coal.Count == 1, "it must break all at once");
            return clump.Amount == 1;
        }, 10000), $"it should break (at {clump.Location})");

        var pieces = CoalOnTheGround();
        Assert.Equal(count, pieces.Count);
        var motions = new HashSet<(long, long)>();

        foreach (var piece in pieces)
        {
            Assert.Equal((1, 0x19B9, 0x965, LootType.Blessed), (piece.Amount, piece.ItemID, piece.Hue, piece.LootType));
            Assert.True(PhysicsBodies.TryGetState(piece, out var body));
            Assert.Equal(BodyShape.Sphere, body.Shape);
            Assert.True(motions.Add((body.VX, body.VY)), "each rock should go its own way");
        }
    }

    private static BodyState Clump(int x, int y, int height) => new()
    {
        X = SpherePhysics.FromTile(x, 0), Y = SpherePhysics.FromTile(y, 0),
        Z = SpherePhysics.ZToQ(At(x, y).Z + height)
    };

    [Theory]
    [InlineData(true, 12)]
    [InlineData(false, 12)]
    [InlineData(false, 1)]
    [InlineData(false, Coal.MaxDrop)]
    public void DroppedCoal_FallsAsAClumpAndBreaksIntoRocks(bool flying, int count)
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = flying ? Flyer(state) : Player(state, 1500, 1600);
        var coal = Hold(player, new Coal(count));
        var target = At(1501, 1600);

        Drop(state, coal, target.X, target.Y, target.Z, Ground);

        Assert.Null(player.Holding);
        Assert.True(PhysicsBodies.TryGetState(coal, out _));
        Assert.Equal(count, coal.Amount);
        Assert.True(coal.Z > At(coal.X, coal.Y).Z, "it should start above the ground");
        Assert.Equal(flying ? player.Location : new Point3D(1501, 1600, coal.Z), coal.Location);

        if (count > 1)
        {
            AssertBreaksInto(coal, count);
        }

        Assert.True(RunUntil(() => PhysicsBodies.ActiveCount == 0, 20000), "the rocks should come to rest");
        var rocks = CoalOnTheGround();
        Assert.Equal((count, count), (rocks.Count, Total(rocks)));
        var places = new HashSet<(int, int, int, int)>();

        foreach (var rock in rocks)
        {
            Assert.Equal(At(rock.X, rock.Y).Z, rock.Z);
            Assert.True(places.Add((rock.X, rock.SubX, rock.Y, rock.SubY)), "no two rocks in one place");
            Assert.True(rock.InRange(rocks[0].Location, 25), $"{rock.Location} is too far from {rocks[0].Location}");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TooMuchCoal_StaysWithThePlayer(bool flying)
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = flying ? Flyer(state) : Player(state, 1500, 1600);
        var coal = Hold(player, new Coal(Coal.MaxDrop + 1));
        state.SendBuffer.CommitRead(state.SendBuffer.GetReadSpan().Length);

        Drop(state, coal, 1501, 1600, At(1501, 1600).Z, Ground);

        Assert.Same(player.Backpack, coal.Parent);
        Assert.Equal(Coal.MaxDrop + 1, coal.Amount);
        Assert.Equal(0, PhysicsBodies.ActiveCount);
        Assert.Empty(CoalOnTheGround());
        var sent = state.SendBuffer.GetReadSpan();
        Assert.True(sent.IndexOf(Encoding.ASCII.GetBytes("You can drop at most 100 coal")) >= 0 ||
                    sent.IndexOf(Encoding.BigEndianUnicode.GetBytes("You can drop at most 100 coal")) >= 0);

        // A pile that large put down some other way lies still, and nothing moves it.
        coal.MoveToWorld(At(1503, 1600), _map);
        var ball = _world.TrackItem(new Dagger());
        PhysicsBodies.Release(ball, _map, Clump(1500, 1600, 0) with { VX = SpherePhysics.One / 4 });
        Assert.True(RunUntil(() => PhysicsBodies.ActiveCount == 0, 65000));
        Assert.Equal((At(1503, 1600), 0, Coal.MaxDrop + 1), (coal.Location, coal.SubX, coal.Amount));
    }

    [Fact]
    public void Coal_BreaksOnTheFloorOnly()
    {
        // The test world has no tile data.
        var crate = TileData.ItemTable[0xE3D];
        TileData.ItemTable[0xE3D] = new ItemData("crate", TileFlag.Impassable, 1, 0, 0, 0, 0, 3);

        try
        {
            BreakBehindAWall();
        }
        finally
        {
            TileData.ItemTable[0xE3D] = crate;
        }
    }

    private void BreakBehindAWall()
    {
        // A wall of solid crates to the east; the clump rises, turns over and hits it on the way.
        for (var y = 1598; y <= 1602; y++)
        {
            for (var z = 0; z < 60; z += 3)
            {
                var ground = At(1503, y);
                _world.TrackItem(new Item(0xE3D)).MoveToWorld(new Point3D(ground.X, y, ground.Z + z), _map);
            }
        }

        var coal = _world.TrackItem(new Coal(8));
        PhysicsBodies.Release(coal, _map, Clump(1500, 1600, 20) with
        {
            VX = SpherePhysics.One / 4, VZ = SpherePhysics.Gravity * 6
        });
        var (rose, fell, bounced) = (false, false, false);

        Assert.True(RunUntil(() =>
        {
            Assert.True(PhysicsBodies.TryGetState(coal, out var body));

            if (coal.Amount == 1)
            {
                return true;
            }

            rose |= body.VZ > 0;
            fell |= body.VZ < 0;
            bounced |= body.VX < 0;
            return false;
        }, 10000));

        Assert.True(rose && fell && bounced, $"{rose} {fell} {bounced}");
        Assert.Equal(At(coal.X, coal.Y).Z, coal.Z);
        Assert.Equal((8, 8), (CoalOnTheGround().Count, Total(CoalOnTheGround())));
    }

    [Fact]
    public void FallingCoal_CanBeTakenSplitSavedOrDeleted()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = Player(state, 1500, 1600);

        Coal Falling()
        {
            var coal = _world.TrackItem(new Coal(10));
            PhysicsBodies.Release(coal, _map, Clump(1501, 1600, 15));
            RunFor(50);
            return coal;
        }

        void Lift(Item item, int amount)
        {
            player.NextActionTime = Core.TickCount;
            player.Lift(item, amount, out var rejected, out var reason);
            Assert.False(rejected, reason.ToString());
        }

        // Taken whole: nothing is left behind.
        var taken = Falling();
        Lift(taken, 10);
        RunFor(1000);
        Assert.Equal(10, taken.Amount);
        Assert.Empty(CoalOnTheGround());
        Assert.Equal(0, PhysicsBodies.ActiveCount);
        Drop(state, taken, 50, 60, 0, (uint)player.Backpack.Serial);
        Assert.Same(player.Backpack, taken.Parent);

        // Taken in part: the rest falls on and breaks.
        var split = Falling();
        Lift(split, 4);
        Assert.Equal(4, split.Amount);
        var rest = Assert.Single(CoalOnTheGround());
        Assert.Equal(6, rest.Amount);
        Assert.True(PhysicsBodies.TryGetState(rest, out _));
        AssertBreaksInto(rest, 6);
        Drop(state, split, 0, 0, 0, (uint)taken.Serial); // onto the pile in the backpack
        Assert.True(split.Deleted);
        Assert.Equal(14, taken.Amount);
        CoalOnTheGround().ForEach(c => c.Delete());

        // Saved: the pile is whole on the ground.
        var saved = Falling();
        PhysicsBodies.SettleAll();
        Assert.Equal((10, At(1501, 1600)), (saved.Amount, saved.Location));
        Assert.Single(CoalOnTheGround());
        saved.Delete();

        Falling().Delete();
        RunFor(1000);
        Assert.Empty(CoalOnTheGround());
        Assert.Equal(0, PhysicsBodies.ActiveCount);
    }

    [Fact]
    public void ManyClumps_StayWholePastTheLimitOfMovingBodies()
    {
        for (var i = 0; i < 4; i++)
        {
            PhysicsBodies.Release(_world.TrackItem(new Coal(Coal.MaxDrop)), _map, Clump(1500 + i * 20, 1600, 8));
        }

        Assert.True(RunUntil(() =>
        {
            Assert.InRange(PhysicsBodies.ActiveCount, 0, 256);
            return PhysicsBodies.ActiveCount == 0;
        }, 65000));

        // The first two broke; the others came to rest whole.
        var coal = CoalOnTheGround();
        Assert.Equal((2 * Coal.MaxDrop + 2, 4 * Coal.MaxDrop), (coal.Count, Total(coal)));
        Assert.All(coal, c => Assert.Equal(At(c.X, c.Y).Z, c.Z));
        coal.ForEach(c => c.Delete());

        // Two in one place are the most crowded they can be.
        PhysicsBodies.Release(_world.TrackItem(new Coal(Coal.MaxDrop)), _map, Clump(1500, 1600, 8));
        PhysicsBodies.Release(_world.TrackItem(new Coal(Coal.MaxDrop)), _map, Clump(1500, 1600, 12));
        Assert.True(RunUntil(() => PhysicsBodies.ActiveCount == 0, 65000));
        coal = CoalOnTheGround();
        Assert.Equal((2 * Coal.MaxDrop, 2 * Coal.MaxDrop), (coal.Count, Total(coal)));

        // More rocks lying about than may move: knocking them all sets no more than that off.
        coal.ForEach(c => c.Delete());

        for (var i = 0; i < 300; i++)
        {
            _world.TrackItem(new Coal()).MoveToWorld(At(1500 + i % 10, 1600), _map);
        }

        PhysicsBodies.Release(_world.TrackItem(new Dagger()), _map,
            Clump(1498, 1600, 0) with { VX = SpherePhysics.One / 4 });
        var most = 0;

        for (var i = 0; i < 40; i++)
        {
            RunFor(50);
            most = Math.Max(most, PhysicsBodies.ActiveCount);
        }

        Assert.InRange(most, 10, 256);
        Assert.Equal(300, Total(CoalOnTheGround()));
    }

    [Fact]
    public void Coal_LoadsFromBeforeItCouldStack()
    {
        var old = _world.TrackItem(new Coal { Stackable = false });
        var buffer = new byte[1024];
        var writer = new BufferWriter(buffer, true);
        old.Serialize(writer);
        var loaded = _world.TrackItem(new Coal((Serial)0x7FFF0001));
        loaded.Deserialize(new BufferReader(buffer));
        RunFor(50); // [AfterDeserialization] may wait for the end of the load

        Assert.True(loaded.Stackable);
        Assert.Equal((1, 0x965, 0x19B9), (loaded.Amount, loaded.Hue, loaded.ItemID));
        Assert.True(loaded.StackWith(null, _world.TrackItem(new Coal(5))));
        Assert.Equal(6, loaded.Amount);
    }
}
