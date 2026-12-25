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
            Assert.True(bytes.Length >= 24);
            Assert.Equal(FlightWire.Subcommand, bytes[^20]);
            Assert.True(FlightWire.TryDecode(bytes[^19..].ToArray(), out uint serial, out var takeoff));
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
            TimerWheelScope.RunFor(1800);
            Assert.Equal(start.Z, player.Z);
            Assert.False(player.TryGetFlightDrop(out _));
            if (!subTile)
            {
                Assert.Equal(0, player.SubX);
                Assert.Equal(0, player.SubY);
            }
            Assert.True(player.Move(Direction.West));

            // Bank in a circle over the fixture while climbing above ordinary mobile Z.
            player.MoveToWorld(start, Map.Maps[1]);
            Request(FlightWire.HighTakeoff);
            for (int i = 0; i < 24; i++)
            {
                Request(FlightWire.Control(FlightKeys.Flap | FlightKeys.Down | FlightKeys.Right));
                TimerWheelScope.RunFor(500);
            }
            Assert.True(player.TryGetFlightDrop(out drop));
            Assert.Equal(SpherePhysics.ZToQ(FlightWire.Ceiling), drop.Z);
            Assert.Equal(0, drop.VZ);
            Assert.Equal(FlightWire.LegacyCeiling, player.Z);
            var high = state.SendBuffer.GetReadSpan();
            Assert.True(FlightWire.TryDecode(high[^19..].ToArray(), out _, out var frame));
            Assert.Equal(FlightWire.Ceiling, frame.Point.Z);
            Request(FlightWire.Control(FlightKeys.Land));
            TimerWheelScope.RunFor(9000);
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
