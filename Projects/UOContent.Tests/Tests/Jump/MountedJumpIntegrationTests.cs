using System;
using System.Buffers;
using System.Text;
using Server;
using Server.Mobiles;
using Server.Network;
using Server.Tests;
using Server.Tests.Network;
using Server.Tests.Terrain;
using Uohd.Physics;
using Xunit;

namespace UOContent.Tests.Jump;

[Collection("Sequential Pathfinding Tests")]
public sealed class MountedJumpIntegrationTests : IDisposable
{
    private const int StartX = 500;
    private const int StartY = 500;
    private readonly TimerWheelScope _clock = new();
    private readonly MobileTestHarness _world = new();
    private readonly NetState _riderState = PacketTestUtilities.CreateTestNetState();
    private readonly NetState _observerState = PacketTestUtilities.CreateTestNetState();
    private readonly Mobile _rider;

    public MountedJumpIntegrationTests()
    {
        _rider = CreatePlayer(_riderState, StartX, StartY);
        CreatePlayer(_observerState, StartX, StartY + 2);
    }

    private Mobile CreatePlayer(NetState state, int x, int y)
    {
        var player = _world.NewPlayer();
        player.Player = true;
        player.Body = 400;
        player.Str = player.Dex = player.Int = 100;
        player.Hits = player.Stam = 100;
        state.Account = new MockAccount();
        state.Mobile = player;
        player.NetState = state;

        var map = Map.Maps[1];
        map.GetAverageZ(x, y, out _, out var z, out _);
        player.MoveToWorld(new Point3D(x, y, z), map);
        return player;
    }

    [Fact]
    public void EnabledPolicyAcceptsOddFacingAndFractionalSteps()
    {
        _rider.Direction = Direction.East;
        IncomingMovementPackets.MovementReq(_riderState, new SpanReader([(byte)Direction.East, 0, 0, 0, 0, 0, 6, 5]));
        Assert.Equal(5, _rider.FineFacing);
        Assert.Equal(StartX, _rider.X);
        Assert.Equal(0, _rider.SubX);
        Assert.Equal(0x22, _riderState.SendBuffer.GetReadSpan()[^5]);

        IncomingMovementPackets.MovementReq(_riderState, new SpanReader([(byte)Direction.East, 1, 0, 0, 0, 0, 6, 5]));
        Assert.Equal(StartX, _rider.X);
        Assert.Equal(StartY, _rider.Y);
        Assert.Equal(6, _rider.SubX);
        Assert.Equal(3, _rider.SubY);
        Assert.Equal(0x22, _riderState.SendBuffer.GetReadSpan()[^5]);
    }

    [Fact]
    public void WholeTilePolicyRejectsFractionalStepsAndKeepsJumpLandingsCentered()
    {
        const string setting = "movement.subTileEnabled";
        bool previous = Server.Movement.Movement.SubTileEnabled;
        ServerConfiguration.SetSetting(setting, false);
        Server.Movement.Movement.Configure();
        try
        {
            _rider.Direction = Direction.East;
            IncomingMovementPackets.MovementReq(_riderState, new SpanReader([(byte)Direction.East, 0, 0, 0, 0, 0, 11, 4]));
            Assert.Equal(StartX, _rider.X);
            Assert.Equal(0x21, _riderState.SendBuffer.GetReadSpan()[^11]);

            IncomingMovementPackets.MovementReq(_riderState, new SpanReader([(byte)Direction.East, 0, 0, 0, 0, 0, 22, 5]));
            Assert.Equal(StartX, _rider.X);
            Assert.Equal(4, _rider.FineFacing);
            Assert.Equal(0x21, _riderState.SendBuffer.GetReadSpan()[^11]);

            IncomingMovementPackets.MovementReq(_riderState, new SpanReader([(byte)Direction.East, 0, 0, 0, 0, 0, 22, 4]));
            Assert.Equal(StartX + 1, _rider.X);
            Assert.Equal(0, _rider.SubX);
            Assert.Equal(0, _rider.SubY);

            Request(JumpWire.Request(true));
            var jump = ReadOwnerJump();
            Assert.True(jump.ValidPlayback);
            Assert.Equal(jump.Start.TileX + 1, jump.End.TileX);
            Assert.Equal(0, jump.End.SubX);
            Assert.Equal(0, jump.End.SubY);
        }
        finally
        {
            ServerConfiguration.SetSetting(setting, previous);
            Server.Movement.Movement.Configure();
        }
    }

    private void EquipMount(int body, int itemId)
    {
        BaseMount mount = itemId switch
        {
            0x3EA3 => new DesertOstard(),
            0x3EA4 => new FrenziedOstard(),
            0x3EA5 => new ForestOstard(),
            0x3EA6 => new RidableLlama(),
            0x3EBC => new Beetle(),
            _ => new Horse { Body = body, ItemID = itemId }
        };
        _world.Track(mount).Rider = _rider;
        Assert.True(_rider.Mounted);
        Assert.Equal(itemId, _rider.FindItemOnLayer(Layer.Mount).ItemID);
    }

    private void Request(string command)
    {
        // 0x12 packet body from ClassicUO Send_EmoteAction. Exercise the real
        // TextCommand dispatch and emote parser with this connection's rider.
        byte[] payload = new byte[command.Length + 2];
        payload[0] = 0xC7;
        Encoding.ASCII.GetBytes(command, payload.AsSpan(1));
        IncomingPlayerPackets.TextCommand(_riderState, new SpanReader(payload));
    }

    private CharacterJump ReadOwnerJump()
    {
        byte[] prefix = JumpWire.Play((uint)_rider.Serial, default);
        const int HeaderLength = 10; // packet header, subcommand, version and serial
        var queued = _riderState.SendBuffer.GetReadSpan();
        int offset = queued.IndexOf(prefix.AsSpan(0, HeaderLength));
        Assert.True(offset >= 0, "The server did not queue jump playback to its requester.");

        var reader = new SpanReader(queued.Slice(offset + HeaderLength, prefix.Length - HeaderLength));
        byte facing = reader.ReadByte();
        byte ticks = reader.ReadByte();
        ushort travelMs = reader.ReadUInt16();
        byte flags = reader.ReadByte();
        var start = new JumpPoint(reader.ReadInt32(), reader.ReadInt32(), reader.ReadSByte());
        var end = new JumpPoint(reader.ReadInt32(), reader.ReadInt32(), reader.ReadSByte());
        return new CharacterJump(start, end, facing, ticks, travelMs,
            (flags & JumpWire.MountedFlag) != 0, (flags & JumpWire.RunningFlag) != 0);
    }

    private bool ObserverReceived(CharacterJump jump) =>
        _observerState.SendBuffer.GetReadSpan().IndexOf(JumpWire.Play((uint)_rider.Serial, jump)) >= 0;

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(0, 0, true)]
    [InlineData(200, 0x3E9F, false)]
    [InlineData(200, 0x3E9F, true)]
    [InlineData(226, 0x3EA0, true)]
    [InlineData(228, 0x3EA1, true)]
    [InlineData(204, 0x3EA2, true)]
    [InlineData(210, 0x3EA3, false)]
    [InlineData(210, 0x3EA3, true)]
    [InlineData(218, 0x3EA4, true)]
    [InlineData(219, 0x3EA5, true)]
    [InlineData(220, 0x3EA6, false)]
    [InlineData(220, 0x3EA6, true)]
    [InlineData(0x317, 0x3EBC, true)]
    public void AcceptedJumpBroadcastsAndCompletesAuthoritativeLanding(int body, int mountTile, bool moving)
    {
        if (mountTile != 0)
        {
            EquipMount(body, mountTile);
        }

        var original = _rider.Location;
        Request(moving ? JumpWire.Request(StartX + 1, StartY) : JumpWire.Request(false));
        var jump = ReadOwnerJump();
        Assert.True(jump.Ticks > 0, "The server denied the jump.");
        Assert.Equal(moving, jump.Moving);
        Assert.Equal(mountTile != 0, jump.Mounted);
        Assert.True(ObserverReceived(jump), "The nearby observer did not receive the same playback.");
        Assert.Equal(original, _rider.Location);

        jump.Sample(jump.FlightMs / 2, out _, out _, out long apexZ);
        Assert.True(apexZ > SpherePhysics.ZToQ(original.Z));
        TimerWheelScope.RunFor(jump.PreparationMs + jump.FlightMs / 2);
        Assert.Equal(original, _rider.Location);

        TimerWheelScope.RunFor(jump.FlightMs / 2 + CharacterJump.RecoveryMs);
        Assert.Equal(new Point3D(moving ? StartX + 1 : StartX, StartY, jump.End.Z), _rider.Location);
        Assert.Equal(jump.End.SubX, _rider.SubX);
        Assert.Equal(jump.End.SubY, _rider.SubY);
        Assert.Equal(mountTile != 0, _rider.Mounted);
    }

    [Fact]
    public void BoatHelmGraphicSendsRejectionOnlyToRequester()
    {
        EquipMount(200, 0x3E96);
        Request(JumpWire.Request(false));

        var jump = ReadOwnerJump();
        Assert.Equal(0, jump.Ticks);
        Assert.False(ObserverReceived(jump));
    }

    [Theory]
    [InlineData(false, false, false, 33, 600)]
    [InlineData(false, true, false, 66, 600)]
    [InlineData(true, false, false, 55, 500)]
    [InlineData(true, true, false, 110, 500)]
    [InlineData(true, true, true, 44, 200)]
    public void ForwardJumpCommitsTheExactEndpointAtTheCurrentGait(bool mounted, bool running, bool nearbyHurdle,
        int distance, int flightMs)
    {
        if (mounted)
        {
            EquipMount(200, 0x3E9F);
        }
        _rider.Direction = Direction.East;
        var direction = Direction.East | (running ? Direction.Running : 0);
        byte[] movement = [(byte)direction, 0, 0, 0, 0, 0, Server.Mobile.FineUnitsPerTile, 4];
        IncomingMovementPackets.MovementReq(_riderState, new SpanReader(movement));
        int launchX = _rider.X;
        Assert.Equal(StartX + 1, launchX);
        if (nearbyHurdle)
        {
            var hurdle = _world.TrackItem(new Item(TestTiles.Counter) { Movable = false });
            hurdle.MoveToWorld(new Point3D(launchX + 1, StartY, _rider.Z), _rider.Map);
        }

        Request(JumpWire.Request(true));
        var jump = ReadOwnerJump();
        Assert.True(jump.ValidPlayback);
        Assert.Equal(mounted, jump.Mounted);
        Assert.Equal(running, jump.Running);
        Assert.Equal(flightMs, jump.LandingMs);
        Assert.Equal(distance, jump.End.X - jump.Start.X);
        Assert.Equal(StartY, jump.End.TileY);
        Assert.True(ObserverReceived(jump));
        if (mounted && !nearbyHurdle)
        {
            jump.Sample(jump.ApexMs, out _, out _, out var peak);
            Assert.InRange(peak - SpherePhysics.ZToQ(jump.Start.Z), SpherePhysics.ZToQ(1), SpherePhysics.ZToQ(2));
        }

        TimerWheelScope.RunFor(flightMs / 2);
        Assert.Equal(launchX, _rider.X);
        TimerWheelScope.RunFor(flightMs / 2 + 20);
        Assert.Equal(jump.End.TileX, _rider.X);
        Assert.Equal(jump.End.SubX, _rider.SubX);
        Assert.Equal(StartY, _rider.Y);
        Assert.Equal(running, (_rider.Direction & Direction.Running) != 0);
    }

    [Fact]
    public void ARunningHorseCannotJumpOverAWall()
    {
        EquipMount(200, 0x3E9F);
        _rider.Direction = Direction.East | Direction.Running;
        var wall = _world.TrackItem(new Item(TestTiles.Wall) { Movable = false });
        wall.MoveToWorld(new Point3D(StartX + 1, StartY, _rider.Z), _rider.Map);

        Request(JumpWire.Request(true));

        Assert.Equal(0, ReadOwnerJump().Ticks);
        Assert.Equal(StartX, _rider.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARunningJumpClearsALowFenceAndAppliesFallDamageOnLanding(bool mounted)
    {
        using var terrain = TestTerrain.Scope();
        const sbyte balconyZ = 38;
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY - 1, 6, 3), TestTiles.Grass, 0);
        TestTerrain.AddStatic(StartX, StartY, TestTiles.Floor, balconyZ);
        TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.Floor, balconyZ);
        TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.LowFence, balconyZ);
        _rider.MoveToWorld(new Point3D(StartX, StartY, balconyZ), _rider.Map);
        if (mounted)
        {
            EquipMount(200, 0x3E9F);
        }
        _rider.Direction = Direction.East | Direction.Running;
        int initialHits = _rider.Hits;

        Request(JumpWire.Request(true));
        var jump = ReadOwnerJump();
        Assert.True(jump.ValidTiming);
        Assert.True(ObserverReceived(jump));
        Assert.Equal(mounted, jump.Mounted);
        Assert.Equal(new Point3D(StartX, StartY, balconyZ), _rider.Location);
        Assert.Equal(initialHits, _rider.Hits);
        Assert.True(jump.End.TileX > StartX + 1);
        Assert.Equal(0, jump.End.Z);

        var destination = new Point3D(jump.End.TileX, StartY, 0);
        Assert.True(TimerWheelScope.RunUntil(() => _rider.Location == destination, jump.LandingMs + 20));
        Assert.Equal(initialHits - 5, _rider.Hits);
        Assert.Equal(mounted, _rider.Mounted);
    }

    // The pathfinding prefab has 20-Z walls. Give this boat a low rail and
    // walkable planks three Z above its waterline, like the sailing multis.
    private sealed class BoardingBoat : Server.Multis.SmallBoat
    {
        private static readonly MultiComponentList Deck = new([
            new MultiTileEntry(TestTiles.LowFence, -2, 0, 0, TileFlag.Background),
            new MultiTileEntry(TestTiles.Floor, -1, 0, 3, TileFlag.Background),
            new MultiTileEntry(TestTiles.Floor, 0, 0, 3, TileFlag.Background),
            new MultiTileEntry(TestTiles.Floor, 1, 0, 3, TileFlag.Background),
            new MultiTileEntry(TestTiles.Floor, -1, 1, 3, TileFlag.Background)
        ]);

        public override MultiComponentList Components => Deck;
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(false, false, 1)]
    [InlineData(false, false, -1)]
    public void BoardOverTheRailOnlyIfTheDeckStillSupportsTheLanding(bool mounted, bool forward, int boatShift)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX - 2, StartY - 6, 10, 13), TestTiles.SeaWater, -5);
        TestTerrain.AddStatic(StartX, StartY, TestTiles.Floor, -2);
        _rider.MoveToWorld(new Point3D(StartX, StartY, -2), _rider.Map);
        var boat = _world.TrackItem(new BoardingBoat());
        boat.MoveToWorld(new Point3D(StartX + 3, StartY, -5), _rider.Map);
        boat.UpdateComponents();
        if (mounted)
        {
            EquipMount(200, 0x3E9F);
        }
        _rider.Direction = Direction.East | Direction.Running;
        Request(forward ? JumpWire.Request(true) : JumpWire.Request(StartX + 2, StartY));
        var jump = ReadOwnerJump();
        Assert.True(jump.ValidTiming);
        Assert.Equal(-2, jump.End.Z);
        Assert.Equal(StartX + (forward ? 3 : 2), jump.End.TileX);
        Assert.True(ObserverReceived(jump));

        TimerWheelScope.RunFor(100);
        if (boatShift != 0)
        {
            Assert.True(boat.Move(boatShift > 0 ? Direction.South : Direction.North, 1, 1, false));
        }
        TimerWheelScope.RunFor(jump.LandingMs);
        // North leaves another plank under the target. South leaves open water.
        Assert.Equal(boatShift > 0 ? StartX : jump.End.TileX, _rider.X);
        Assert.Equal(-2, _rider.Z);
        Assert.Equal(mounted, _rider.Mounted);
        Assert.True(boat.Move(Direction.South, 1, 1, false));
        Assert.Equal(boatShift > 0 ? StartY : StartY + 1, _rider.Y);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ShoreAndBoatDeckPermitJumpsInBothDirectionsUnlessBlocked(bool ashore, bool blocked)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX - 2, StartY - 2, 10, 5), TestTiles.SeaWater, -5);
        TestTerrain.FillLand(new Rectangle2D(StartX - 1, StartY, 3, 2), TestTiles.Grass, 0);
        var boat = _world.TrackItem(new BoardingBoat());
        boat.MoveToWorld(new Point3D(StartX + 3, StartY, -5), _rider.Map);
        boat.UpdateComponents();
        var shore = new Point3D(StartX, StartY, 0);
        var deck = new Point3D(StartX + 2, StartY, -2);
        if (blocked)
        {
            TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.Wall, 0);
        }
        _rider.MoveToWorld(ashore ? deck : shore, _rider.Map);
        _rider.Direction = (ashore ? Direction.West : Direction.East) | Direction.Running;
        var target = ashore ? shore : deck;
        Request(JumpWire.Request(target.X, target.Y));
        var jump = ReadOwnerJump();
        Assert.Equal(!blocked, jump.ValidTiming);
        TimerWheelScope.RunFor(jump.LandingMs + 20);
        Assert.Equal(blocked ? shore : target, _rider.Location);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public void JumpLandsOnTheBridgeDeckAboveWater(bool mounted, bool moving, bool flatPlanks)
    {
        using var terrain = TestTerrain.Scope();
        const sbyte deckZ = 11;
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 4, 2), TestTiles.SeaWater, -5);
        for (int x = StartX; x <= StartX + 2; x++)
        {
            TestTerrain.AddStatic(x, StartY, flatPlanks ? TestTiles.Floor : TestTiles.Bridge,
                flatPlanks ? deckZ : (sbyte)(deckZ - 1));
        }

        _rider.MoveToWorld(new Point3D(StartX, StartY, deckZ), _rider.Map);
        if (mounted)
        {
            EquipMount(200, 0x3E9F);
        }

        _rider.Direction = Direction.East | Direction.Running;
        Assert.True(Server.Movement.Movement.TryGetWetSupportZ(_rider.Map, StartX + 2, StartY, deckZ, out int waterZ));
        Assert.Equal(-5, waterZ);

        Request(moving ? JumpWire.Request(StartX + 2, StartY) : JumpWire.Request(false));
        var jump = ReadOwnerJump();
        Assert.True(jump.ValidTiming);
        Assert.Equal(mounted, jump.Mounted);
        Assert.Equal(moving, jump.Moving);
        Assert.Equal(deckZ, jump.End.Z);
        Assert.True(ObserverReceived(jump));

        TimerWheelScope.RunFor(jump.LandingMs + 20);
        Assert.Equal(new Point3D(StartX + (moving ? 2 : 0), StartY, deckZ), _rider.Location);
    }

    [Theory]
    [InlineData(3, true)]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void SwimmingCanReachAHigherNaturalBank(int rise, bool allowed)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 3, 2), TestTiles.Grass, (sbyte)(rise - 5));
        TestTerrain.SetLand(StartX, StartY, TestTiles.SeaWater, -5);
        _rider.MoveToWorld(new Point3D(StartX, StartY, -5), _rider.Map);

        Assert.Equal(allowed, _rider.CheckMovement(Direction.East, out var z));
        if (allowed)
        {
            Assert.Equal(rise - 5, z);
        }
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(7, false)]
    public void BankReachUsesTheSlopeCenterAboveStaticWater(int rise, bool allowed)
    {
        using var terrain = TestTerrain.Scope();
        // A static water surface over the seabed. Both banks have a low
        // edge three units above water, but only one has a reachable center.
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 3, 2), TestTiles.Grass, -2);
        TestTerrain.SetLand(StartX, StartY, TestTiles.RockLand, -10);
        TestTerrain.AddStatic(StartX, StartY, TestTiles.Water, -5);
        TestTerrain.FillLand(new Rectangle2D(StartX + 2, StartY, 1, 2), TestTiles.Grass, (sbyte)(2 * rise - 8));
        _rider.MoveToWorld(new Point3D(StartX, StartY, -5), _rider.Map);

        Assert.Equal(allowed, _rider.CheckMovement(Direction.East, out var z));
        if (allowed)
        {
            Assert.Equal(rise - 5, z);
        }
    }

    [Fact]
    public void SwimmerCannotUseBankReachToClimbAnElevatedDeck()
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 3, 2), TestTiles.SeaWater, -5);
        TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.Floor, 0);
        _rider.MoveToWorld(new Point3D(StartX, StartY, -5), _rider.Map);
        Assert.False(_rider.CheckMovement(Direction.East, out _));
    }

    [Theory]
    [InlineData(TestTiles.Grass, TestTiles.Wall)]
    [InlineData(TestTiles.RockLand, 0)]
    [InlineData(TestTiles.SeaWater, 0)]
    public void ShoreReachDoesNotBypassBlockedBanksOrRaiseWaterSteps(short land, ushort obstruction)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 3, 2), land, 0);
        TestTerrain.SetLand(StartX, StartY, TestTiles.SeaWater, -5);
        if (obstruction != 0)
        {
            TestTerrain.AddStatic(StartX + 1, StartY, obstruction, 0);
        }
        _rider.MoveToWorld(new Point3D(StartX, StartY, -5), _rider.Map);
        Assert.False(_rider.CheckMovement(Direction.East, out _));
    }

    [Theory]
    [InlineData(false, 520, 400)]
    [InlineData(true, 420, 200)]
    public void WaterMovementUsesTheSwimPaceAndADeckUsesTheLandPace(bool run, int swimMs, int landMs)
    {
        using var terrain = TestTerrain.Scope();
        var direction = Direction.East | (run ? Direction.Running : 0);
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 4, 2), TestTiles.SeaWater, -5);
        TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.Floor, 7);

        _rider.MoveToWorld(new Point3D(StartX, StartY, -5), _rider.Map);
        _rider.SetFineFacing(4);
        Assert.Equal(swimMs, _rider.GetMoveDelay(direction, 4, 22));
        Assert.Equal(swimMs * 6 / 22, _rider.GetMoveDelay(direction, 4, 6));

        _rider.MoveToWorld(new Point3D(StartX + 1, StartY, 7), _rider.Map);
        _rider.SetFineFacing(4);
        Assert.Equal(landMs, _rider.GetMoveDelay(direction, 4, 22));
    }

    [Theory]
    [InlineData(false, 8, true)]
    [InlineData(false, 11, false)]
    [InlineData(true, 8, true)]
    public void AimedJumpCanLandOnARaisedWalkableLedge(bool mounted, int rise, bool accepted)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.Bridge, (sbyte)(_rider.Z + rise - 1));
        if (mounted)
        {
            EquipMount(200, 0x3E9F);
        }

        Request(JumpWire.Request(StartX + 1, StartY));
        var jump = ReadOwnerJump();
        Assert.Equal(accepted, jump.ValidTiming);
        if (accepted)
        {
            Assert.Equal(_rider.Z + rise, jump.End.Z);
            TimerWheelScope.RunFor(jump.LandingMs + 20);
            Assert.Equal(new Point3D(StartX + 1, StartY, jump.End.Z), _rider.Location);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExposedWaterCanOnlyBeALandingOnFoot(bool mounted)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.AddStatic(StartX + 2, StartY, TestTiles.Water, 2);
        if (mounted)
        {
            EquipMount(200, 0x3E9F);
        }

        _rider.Direction = Direction.East | Direction.Running;
        Request(JumpWire.Request(StartX + 2, StartY));
        var jump = ReadOwnerJump();
        if (mounted)
        {
            Assert.Equal(0, jump.Ticks);
        }
        else
        {
            Assert.True(jump.ValidTiming);
            Assert.Equal(2, jump.End.Z);
            TimerWheelScope.RunFor(jump.LandingMs + 20);
            Assert.Equal(new Point3D(StartX + 2, StartY, 2), _rider.Location);
        }
    }

    [Theory]
    [InlineData(false, false, 6, 78, 0)]
    [InlineData(false, true, 12, 88, 0)]
    [InlineData(false, true, 20, 88, 0)]
    [InlineData(false, true, 21, 88, 5)]
    [InlineData(false, true, 42, 88, 15)]
    [InlineData(true, true, 16, 88, 0)]
    [InlineData(true, true, 21, 88, 5)]
    public void DescendingJumpCarriesFartherAndOnlyTheLandingDropCausesDamage(
        bool wet, bool aimed, int drop, int distance, int damage)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY - 1, 6, 3),
            wet ? TestTiles.SeaWater : TestTiles.Grass, 0);
        // Stand on a dry platform above the landing height.
        TestTerrain.AddStatic(StartX, StartY, TestTiles.Bridge, (sbyte)(drop - 1));
        _rider.MoveToWorld(new Point3D(StartX, StartY, drop), _rider.Map);
        _rider.Direction = Direction.East | Direction.Running;
        int initialHits = _rider.Hits;

        Request(aimed ? JumpWire.Request(StartX + 4, StartY) : JumpWire.Request(true));
        var jump = ReadOwnerJump();
        Assert.True(jump.ValidTiming);
        Assert.Equal(distance, jump.End.X - jump.Start.X);
        Assert.Equal((200 * distance + 11) / 22, jump.FlightMs);
        Assert.Equal(0, jump.End.Z);
        Assert.True(ObserverReceived(jump));
        Assert.Equal(initialHits, _rider.Hits);

        // Check the landing tick before the synthetic world's regeneration timer runs.
        var destination = new Point3D(jump.End.TileX, StartY, 0);
        Assert.True(TimerWheelScope.RunUntil(() => _rider.Location == destination, jump.LandingMs + 20));
        Assert.Equal(jump.End.SubX, _rider.SubX);
        Assert.Equal(wet, Server.Movement.Movement.IsWetSupportAt(_rider.Map, _rider.Location));
        Assert.Equal(initialHits - damage, _rider.Hits);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ABlockedFarLandingShortensOnlyAnUnaimedJump(bool running, bool aimed)
    {
        _rider.Direction = Direction.East | (running ? Direction.Running : 0);
        var wall = _world.TrackItem(new Item(TestTiles.Wall) { Movable = false });
        wall.MoveToWorld(new Point3D(StartX + 2, StartY, _rider.Z), _rider.Map);

        Request(aimed ? JumpWire.Request(StartX + 2, StartY) : JumpWire.Request(true));

        var jump = ReadOwnerJump();
        if (aimed)
        {
            Assert.Equal(0, jump.Ticks);
        }
        else
        {
            Assert.Equal(StartX + 1, jump.End.TileX);
            Assert.Equal(running ? 200 : 400, jump.LandingMs);
        }
    }

    public void Dispose()
    {
        _rider.NetState = null;
        _observerState.Mobile.NetState = null;
        _riderState.Mobile = null;
        _observerState.Mobile = null;
        _riderState.Dispose();
        _observerState.Dispose();
        _world.Dispose();
        _clock.Dispose();
    }

    [Fact]
    public void DrySupportAtWaterLevelSuppressesSwimmingAndWetLanding()
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.FillLand(new Rectangle2D(StartX, StartY, 3, 2), TestTiles.SeaWater, -5);
        var map = _rider.Map;
        var loc = new Point3D(StartX + 1, StartY, -5);
        Assert.False(Server.Movement.Movement.CanFitWetLanding(map, StartX, StartY, -5, 16));
        Assert.True(Server.Movement.Movement.Swimming(_rider, map, loc).PlayerSwimming);
        Assert.True(Server.Movement.Movement.CanFitWetLanding(map, StartX + 1, StartY, -5, 16));
        TestTerrain.AddStatic(StartX + 1, StartY, TestTiles.Floor, -5);
        Assert.False(Server.Movement.Movement.Swimming(_rider, map, loc).UseSwimPace);
        Assert.False(Server.Movement.Movement.CanFitWetLanding(map, StartX + 1, StartY, -5, 16));
    }
}
