using System.Buffers;
using System.Text;
using Server;
using Server.Gumps;
using Server.Network;
using Server.Tests;
using Server.Tests.Network;
using Server.Tests.Terrain;
using Uohd.Physics;
using Xunit;
using MovementSettings = Server.Movement.Movement;

namespace UOContent.Tests.Movement;

[Collection("Sequential Pathfinding Tests")]
public class CreatureFlightTests
{
    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    public void OnlyEquippedAngelWingsGrantHumanFlight(int body)
    {
        using var clock = new TimerWheelScope();
        using var terrain = TestTerrain.Scope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = world.NewPlayer();
        var oldFlight = MovementSettings.FlightEnabled;
        try
        {
            ServerConfiguration.SetSetting("movement.flightEnabled", true);
            MovementSettings.Configure();
            player.Player = true;
            player.Body = body;
            player.Str = player.Dex = player.Hits = 100;
            player.Stam = 100;
            state.Account = new MockAccount();
            state.Mobile = player;
            player.NetState = state;
            TestTerrain.FillLand(new Rectangle2D(1498, 1498, 20, 5), TestTiles.Grass, 0);
            player.MoveToWorld(new Point3D(1500, 1500, 0), Map.Maps[1]);
            player.Direction = Direction.East;
            var fake = new Item(FlightWire.AngelWingGraphic) { Layer = Layer.Cloak };
            player.AddItem(fake);
            player.HandleFlightRequest(FlightWire.Takeoff);
            Assert.False(player.InCreatureFlight);
            fake.Delete();
            var wings = new Server.Items.AngelWings();
            if (player.Backpack == null)
            {
                player.AddItem(new Server.Items.Backpack());
            }
            player.Backpack.DropItem(wings);
            player.HandleFlightRequest(FlightWire.Takeoff);
            Assert.False(player.InCreatureFlight);
            wings.OnDoubleClick(player);
            Assert.Same(wings, player.FindItemOnLayer(Layer.Cloak));
            player.HandleFlightRequest(FlightWire.Takeoff);
            Assert.True(player.InCreatureFlight);
            TimerWheelScope.RunFor(600);
            Assert.True(player.InCreatureFlight);
            player.Backpack.DropItem(wings);
            TimerWheelScope.RunFor(200);
            Assert.False(player.InCreatureFlight);
            Assert.Equal(0, player.Z);
        }
        finally
        {
            player.NetState = null;
            ServerConfiguration.SetSetting("movement.flightEnabled", oldFlight);
            MovementSettings.Configure();
        }
    }

    [Fact]
    public void DragonPolymorphUsesRedDragonAndCreatureLabel()
    {
        Assert.Equal(0x3B, PolymorphEntry.Dragon.BodyID);
        Assert.Equal(1153963, PolymorphEntry.Dragon.LocNumber);
        Assert.True(FlightWire.HasWings(PolymorphEntry.Dragon.BodyID));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void DragonOnlyPerchesWhereItCanRelaunch(bool subTile, bool lowCeiling, bool parapet)
    {
        using var clock = new TimerWheelScope();
        using var terrain = TestTerrain.Scope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = world.NewPlayer();
        var oldFlight = MovementSettings.FlightEnabled;
        var oldSubTile = MovementSettings.SubTileEnabled;
        try
        {
            ServerConfiguration.SetSetting("movement.subTileEnabled", subTile);
            ServerConfiguration.SetSetting("movement.flightEnabled", true);
            MovementSettings.Configure();
            player.Player = true;
            player.Body = 400;
            player.BodyMod = PolymorphEntry.Dragon.BodyID;
            player.Str = player.Dex = player.Hits = 100;
            player.Stam = 100;
            state.Account = new MockAccount();
            state.Mobile = player;
            player.NetState = state;
            TestTerrain.FillLand(new Rectangle2D(1498, 1498, 20, 5), TestTiles.Grass, 0);
            if (parapet)
            {
                // The dragon leaves the launch at Z 20 and glides down to 19
                // as it crosses the wall at Z 22 on the way to the roof.
                TestTerrain.AddStatic(1501, 1500, TestTiles.Wall, 2);
            }
            for (int x = 1502; x < 1514; x++)
            {
                TestTerrain.AddStatic(x, 1500, TestTiles.Roof, 19);
                if (lowCeiling) TestTerrain.AddStatic(x, 1500, TestTiles.Roof, 47);
            }
            player.MoveToWorld(new Point3D(1500, 1500, 0), Map.Maps[1]);
            player.Direction = Direction.East;
            player.HandleFlightRequest(FlightWire.Takeoff);
            TimerWheelScope.RunFor(1700);
            Assert.True(player.InCreatureFlight);
            Assert.True(player.X >= 1503);
            Assert.True(player.Z > 20);
            player.HandleFlightRequest(FlightWire.Control(FlightKeys.Land));
            TimerWheelScope.RunFor(1100);
            Assert.True(player.InCreatureFlight);
            if (lowCeiling)
            {
                Assert.True(player.X > 1505);
                Assert.InRange(player.Z, 21, 30);
                return;
            }
            Assert.Equal(20, player.Z);
            Assert.True(player.TryGetFlightDrop(out var drop));
            Assert.Equal((0L, 0L, 0L), (drop.VX, drop.VY, drop.VZ));
            var perch = player.Location;
            player.HandleFlightRequest(FlightWire.Control(FlightKeys.None));
            TimerWheelScope.RunFor(750);
            Assert.Equal(perch, player.Location);
            player.HandleFlightRequest(FlightWire.Control(FlightKeys.Flap));
            TimerWheelScope.RunFor(750);
            Assert.True(player.Z >= 39);
            player.BodyMod = 0;
            TimerWheelScope.RunFor(200);
            Assert.False(player.InCreatureFlight);
            Assert.Equal(0, player.Z);
        }
        finally
        {
            player.NetState = null;
            ServerConfiguration.SetSetting("movement.flightEnabled", oldFlight);
            ServerConfiguration.SetSetting("movement.subTileEnabled", oldSubTile);
            MovementSettings.Configure();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DragonFliesOnServerTicksAndLandsWithWalkPolicy(bool subTile)
    {
        using var clock = new TimerWheelScope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = world.NewPlayer();
        void Request(string command)
        {
            var payload = new byte[command.Length + 2];
            Encoding.ASCII.GetBytes(command, 0, command.Length, payload, 1);
            payload[0] = 0xC7;
            IncomingPlayerPackets.TextCommand(state, new SpanReader(payload));
        }

        var oldFlight = MovementSettings.FlightEnabled;
        var oldSubTile = MovementSettings.SubTileEnabled;
        try
        {
            ServerConfiguration.SetSetting("movement.subTileEnabled", subTile);
            ServerConfiguration.SetSetting("movement.flightEnabled", false);
            MovementSettings.Configure();
            player.Player = true;
            player.Body = 400;
            player.BodyMod = PolymorphEntry.Dragon.BodyID;
            player.Str = player.Dex = player.Hits = 100;
            player.Stam = 100;
            state.Account = new MockAccount();
            state.Mobile = player;
            player.NetState = state;
            Prefabs.Coastline.AssertPresent();
            var start = Prefabs.Coastline.Anchor;
            player.MoveToWorld(start, Map.Maps[1]);
            player.Direction = Direction.East;
            Request(FlightWire.Takeoff);
            TimerWheelScope.RunFor(600);
            Assert.Equal(start, player.Location);
            Assert.False(player.TryGetFlightDrop(out _));

            ServerConfiguration.SetSetting("movement.flightEnabled", true);
            MovementSettings.Configure();
            Request(FlightWire.Takeoff);
            var bytes = state.SendBuffer.GetReadSpan();
            Assert.True(bytes.Length >= 25);
            Assert.Equal(FlightWire.Subcommand, bytes[^(FlightWire.PayloadLength + 1)]);
            Assert.True(FlightWire.TryDecode(bytes[^FlightWire.PayloadLength..].ToArray(), out uint serial, out var takeoff));
            Assert.Equal((uint)player.Serial, serial);
            Assert.True(takeoff.Active && takeoff.Flapping);
            Assert.False(player.Move(Direction.West));
            TimerWheelScope.RunFor(850);
            Assert.True(player.X > start.X);
            Assert.True(player.Z > start.Z);
            Assert.True(player.TryGetFlightDrop(out var drop));
            Assert.Equal(SpherePhysics.FromTile(player.X, player.SubX), drop.X);
            Assert.True(drop.VX > 0 && drop.VY == 0 && drop.VZ < 0);
            var glideZ = player.Z;
            Request(FlightWire.Control(FlightKeys.Flap | FlightKeys.Down));
            TimerWheelScope.RunFor(600);
            Assert.True(player.Z > glideZ);
            Assert.True(player.TryGetFlightDrop(out drop));
            Assert.True(drop.VZ > 0);
            Request(FlightWire.Control(FlightKeys.Land));
            // A powered 70-degree climb gains more height before the approach.
            for (int i = 0; i < 22 && player.InCreatureFlight; i++) TimerWheelScope.RunFor(100);
            Assert.Equal(start.Z, player.Z);
            Assert.False(player.TryGetFlightDrop(out _));
            if (!subTile)
            {
                Assert.Equal(0, player.SubX);
                Assert.Equal(0, player.SubY);
            }
            Assert.True(player.Move(Direction.West));

            // Bank in a circle over the fixture while climbing above ordinary mobile Z.
            TimerWheelScope.RunFor(400); // Allow the 350 ms touchdown cooldown to expire.
            player.MoveToWorld(start, Map.Maps[1]);
            Request(FlightWire.Takeoff);
            Assert.True(player.InCreatureFlight);
            for (int i = 0; i < 48; i++)
            {
                Request(FlightWire.Control(FlightKeys.Flap | FlightKeys.Down | FlightKeys.Right));
                TimerWheelScope.RunFor(500);
            }
            Assert.True(player.TryGetFlightDrop(out drop));
            Assert.Equal(SpherePhysics.ZToQ(FlightWire.Ceiling), drop.Z);
            Assert.Equal(0, drop.VZ);
            Assert.Equal(FlightWire.MobileZLimit, player.Z);
            var high = state.SendBuffer.GetReadSpan();
            Assert.True(FlightWire.TryDecode(high[^FlightWire.PayloadLength..].ToArray(), out _, out var frame));
            Assert.Equal(FlightWire.Ceiling, frame.Point.Z);
            Request(FlightWire.Control(FlightKeys.Land));
            TimerWheelScope.RunFor(17500);
            Assert.False(player.InCreatureFlight);
            Assert.Equal(start.Z, player.Z);

            player.MoveToWorld(start, Map.Maps[1]);
            Request(FlightWire.Takeoff);
            TimerWheelScope.RunFor(500);
            Assert.True(player.Z > start.Z);
            player.BodyMod = 0;
            TimerWheelScope.RunFor(200);
            Assert.Equal(start.Z, player.Z);
            TimerWheelScope.RunFor(500);
            Request(FlightWire.Takeoff);
            TimerWheelScope.RunFor(600);
            Assert.Equal(start.Z, player.Z);

            player.BodyMod = PolymorphEntry.Daemon.BodyID;
            Request(FlightWire.Takeoff);
            TimerWheelScope.RunFor(600);
            Assert.True(player.Z > start.Z);
            TimerWheelScope.RunFor(4000);
            Assert.Equal(start.Z, player.Z);

            player.BodyMod = PolymorphEntry.Gargoyle.BodyID;
            Request(FlightWire.Takeoff);
            TimerWheelScope.RunFor(550);
            Assert.True(player.Z > start.Z);
            player.NetState = null;
            Assert.Equal(start.Z, player.Z);
            var end = player.Location;
            TimerWheelScope.RunFor(1000);
            Assert.Equal(end, player.Location);
        }
        finally
        {
            player.NetState = null;
            ServerConfiguration.SetSetting("movement.flightEnabled", oldFlight);
            ServerConfiguration.SetSetting("movement.subTileEnabled", oldSubTile);
            MovementSettings.Configure();
        }
    }
}
