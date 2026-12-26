using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using Server;
using Server.Items;
using Server.Network;
using Server.Tests;
using Server.Tests.Network;
using Server.Tests.Terrain;
using Uohd.Movement;
using Xunit;

namespace UOContent.Tests.Movement;

[Collection("Sequential Pathfinding Tests")]
public class DistantFixtureTests
{
    [Fact]
    public void PerspectiveTracksVisibleFixturesAcrossRangeChangesAndExpires()
    {
        using var clock = new TimerWheelScope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var player = world.NewPlayer();
        state.Account = new MockAccount();
        state.Mobile = player;
        player.NetState = state;
        var map = Map.Maps[1];
        var start = Prefabs.Coastline.Anchor;
        Point3D At(int dx) => new(start.X + dx, start.Y, start.Z);
        void Request(string command)
        {
            var payload = new byte[command.Length + 2];
            Encoding.ASCII.GetBytes(command, 0, command.Length, payload, 1);
            payload[0] = 0xC7;
            IncomingPlayerPackets.TextCommand(state, new SpanReader(payload));
        }

        Dictionary<uint, WorldObjectFields> Receive(int ms = 250)
        {
            TimerWheelScope.RunFor(ms);
            var results = new Dictionary<uint, WorldObjectFields>();
            var span = state.SendBuffer.GetReadSpan();
            for (int i = 0; i <= span.Length - FixtureWire.Header; i++)
            {
                if (span[i] != 0xBF || span[i + 3] != 0 || span[i + 4] != FixtureWire.Subcommand)
                {
                    continue;
                }

                int length = (span[i + 1] << 8) | span[i + 2];
                var records = new WorldObjectFields[FixtureWire.MaxRecords];
                int count = FixtureWire.Decode(span.Slice(i + 5, length - 5).ToArray(), 0, length - 5, player.Map.MapID, records);
                Assert.True(count > 0);
                for (int j = 0; j < count; j++)
                {
                    results[records[j].Serial] = records[j];
                }
                i += length - 1;
            }
            state.SendBuffer.CommitRead(span.Length);
            return results;
        }

        bool oldFlight = Server.Movement.Movement.FlightEnabled;
        try
        {
            player.MoveToWorld(start, map);
            var door = world.TrackItem(new DarkWoodDoor(DoorFacing.WestCW));
            var lamp = world.TrackItem(new LampPost1());
            var hidden = world.TrackItem(new LampPost1 { Visible = false });
            var loot = world.TrackItem(new Dagger());
            var extra = world.TrackItem(new LampPost1());
            door.MoveToWorld(At(170), map);
            lamp.MoveToWorld(At(240), map);
            hidden.MoveToWorld(At(145), map);
            loot.MoveToWorld(At(130), map);
            extra.MoveToWorld(At(300), map);
            Assert.Empty(Receive());
            Request(FixtureWire.Subscribe);
            var records = Receive();
            Assert.Equal(2, records.Count);
            Assert.Equal(door.ItemID, records[door.Serial.Value].Graphic);
            Assert.Equal(lamp.ItemID, records[lamp.Serial.Value].Graphic);
            Assert.Empty(Receive());
            door.Open = true;
            lamp.Ignite();
            records = Receive();
            Assert.Equal(door.ItemID, records[door.Serial.Value].Graphic);
            Assert.Equal(door.X, records[door.Serial.Value].X);
            Assert.Equal(lamp.LitItemID, records[lamp.Serial.Value].Graphic);
            lamp.Douse();
            Assert.Equal(lamp.UnlitItemID, Receive()[lamp.Serial.Value].Graphic);
            lamp.Visible = false;
            Assert.Equal(0, Receive()[lamp.Serial.Value].Graphic);
            lamp.Visible = true;
            Assert.Equal(lamp.ItemID, Receive()[lamp.Serial.Value].Graphic);
            lamp.Delete();
            Assert.Equal(0, Receive()[lamp.Serial.Value].Graphic);

            player.MoveToWorld(At(162), map);
            Assert.Equal(extra.ItemID, Receive()[extra.Serial.Value].Graphic);
            player.MoveToWorld(start, map);
            records = Receive();
            Assert.Equal(door.ItemID, records[door.Serial.Value].Graphic);
            Assert.Equal(0, records[extra.Serial.Value].Graphic);

            // The same subscription should expand on takeoff, then withdraw
            // the distant lamp when the player returns to the ground.
            ServerConfiguration.SetSetting("movement.flightEnabled", true);
            Server.Movement.Movement.Configure();
            player.Player = true;
            player.Body = 400;
            player.BodyMod = Server.Gumps.PolymorphEntry.Dragon.BodyID;
            player.Str = player.Dex = player.Hits = 100;
            player.Stam = 100;
            Request(Uohd.Physics.FlightWire.Takeoff);
            Assert.True(player.InCreatureFlight);
            Assert.Equal(extra.ItemID, Receive()[extra.Serial.Value].Graphic);
            player.BodyMod = 0;
            Assert.Equal(0, Receive(500)[extra.Serial.Value].Graphic);
            Assert.False(player.InCreatureFlight);
            // The cached subscription only widens retention for records
            // already delivered. Returning to the same lamp needs no packet.
            Request(FixtureWire.Cache);
            Assert.Empty(Receive());
            player.MoveToWorld(At(162), map);
            Assert.Equal(extra.ItemID, Receive()[extra.Serial.Value].Graphic);
            player.MoveToWorld(start, map);
            Assert.False(Receive().ContainsKey(extra.Serial.Value));
            player.MoveToWorld(At(162), map);
            Assert.False(Receive().ContainsKey(extra.Serial.Value));
            player.MoveToWorld(start, map);
            Receive();
            extra.Visible = false;
            Assert.Equal(0, Receive()[extra.Serial.Value].Graphic);
            extra.Visible = true;
            Assert.Empty(Receive());
            Request(FixtureWire.Unsubscribe);
            door.Hue = 20;
            Assert.Empty(Receive());
            Request(FixtureWire.Subscribe);
            Assert.Equal(20, Receive()[door.Serial.Value].Hue);
            player.MoveToWorld(start, Map.Maps[0]);
            Assert.Empty(Receive());
            player.MoveToWorld(start, map);
            Assert.Equal(20, Receive()[door.Serial.Value].Hue);
            Receive(12500);
            door.Hue = 21;
            Assert.Empty(Receive());
        }
        finally
        {
            Request(FixtureWire.Unsubscribe);
            TimerWheelScope.RunFor(250);
            player.NetState = null;
            ServerConfiguration.SetSetting("movement.flightEnabled", oldFlight);
            Server.Movement.Movement.Configure();
        }
    }
}
