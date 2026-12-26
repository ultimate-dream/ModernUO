using System;
using System.Buffers;
using System.Buffers.Binary;
using Server;
using Server.Gumps;
using Server.Items;
using Server.Multis;
using Server.Network;
using Server.Targeting;
using Server.Spells;
using Server.Tests;
using Server.Tests.Network;
using Server.Tests.Terrain;
using Uohd.Ships;
using Uohd.Physics;
using Xunit;

namespace UOContent.Tests.Multis.Boats;

[Collection("Sequential Pathfinding Tests")]
public class UltimateShipTests
{
    static UltimateShipTests() => ShipController.Initialize();

    private static void SetSubTileSailing(bool enabled)
    {
        ServerConfiguration.SetSetting(ShipController.ModernUoSettingKey, enabled);
        ShipController.Configure();
    }

    [Fact]
    public void AboardDoubleClickWithoutHandshakeOpensControlsAndOnlyRenamePrompts()
    {
        using var clock = new TimerWheelScope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var boat = world.TrackItem(new SmallBoat());
        boat.MoveToWorld(Prefabs.DeepSea.Anchor, Map.Maps[1]);
        boat.UpdateComponents();
        var owner = world.NewPlayer();
        owner.Body = 400;
        owner.Player = true;
        owner.Str = owner.Hits = 100;
        state.Account = new MockAccount();
        state.Mobile = owner;
        owner.NetState = state;
        owner.MoveToWorld(new Point3D(boat.X, boat.Y, boat.Z + 3), boat.Map);
        boat.Owner = owner;

        void Press(Helm order, string name = null)
        {
            var panel = Assert.IsType<ShipController.BoatControlsGump>(owner.FindGump<ShipController.BoatControlsGump>());
            Assert.Equal(ShipSnapshot.StandardHelmGump, panel.TypeID);
            Span<byte> response = stackalloc byte[name == null ? 20 : 24 + name.Length * 2];
            var writer = new SpanWriter(response);
            writer.Write(panel.Serial);
            writer.Write(panel.TypeID);
            writer.Write((int)order);
            writer.Write(0); // switches
            writer.Write(name == null ? 0 : 1);
            if (name != null)
            {
                writer.Write((ushort)1);
                writer.Write((ushort)name.Length);
                foreach (char c in name) writer.Write((ushort)c);
            }
            GumpSystem.DisplayGumpResponse(state, new SpanReader(response));
        }

        try
        {
            boat.TillerMan.OnDoubleClick(owner);
            Assert.Null(owner.Prompt);
            Press(Helm.Lower);
            Assert.True(boat.Anchored);
            Assert.Null(owner.Prompt);
            Press(Helm.Rename, "Gull");
            Assert.Equal("Gull", boat.ShipName);
            Assert.Null(owner.Prompt);
            Press(Helm.Rename);
            Assert.IsType<RenameBoatPrompt>(owner.Prompt).OnResponse(owner, "Sea Lark");
            Assert.Equal("Sea Lark", boat.ShipName);
            Assert.False(owner.HasGump<ShipController.BoatControlsGump>());
        }
        finally
        {
            owner.CloseGump<ShipController.BoatControlsGump>();
            owner.NetState = null;
            state.Mobile = null;
        }
    }

    // Synthetic terrain supplies one footprint. Reuse it at each heading.
    private sealed class TestBoat : SmallBoat
    {
        public override int EastID => TestMultis.SmallBoatNorth;
        public override int WestID => TestMultis.SmallBoatNorth;
        public override int SouthID => TestMultis.SmallBoatNorth;
    }

    private static void WithSpeaker(Action<TestBoat, Mobile, MobileTestHarness> test, bool hello = true)
    {
        using var clock = new TimerWheelScope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var boat = world.TrackItem(new TestBoat());
        boat.MoveToWorld(Prefabs.DeepSea.Anchor, Map.Maps[1]);
        boat.UpdateComponents();
        var speaker = world.NewPlayer();
        speaker.Player = true;
        speaker.Body = 400;
        speaker.Str = speaker.Hits = 100;
        speaker.AccessLevel = AccessLevel.GameMaster;
        state.Account = new MockAccount();
        state.Mobile = speaker;
        speaker.NetState = state;
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y, boat.Z + 3), boat.Map);
        try
        {
            if (hello)
            {
                IncomingExtendedCommandPackets.ExtendedCommand(state, new SpanReader(ShipSnapshot.Request(Helm.Hello).AsSpan(3)));
            }
            SetSubTileSailing(true);
            speaker.AccessLevel = AccessLevel.Player;
            test(boat, speaker, world);
        }
        finally
        {
            SetSubTileSailing(false);
            EventSink.InvokeDisconnected(speaker);
            speaker.NetState = null;
            state.Mobile = null;
        }
    }

    [Fact]
    public void InlineNameEditsReturnTheAuthoritativeNameAndRespectOwnership() => WithSpeaker((boat, speaker, _) =>
    {
        void Send(byte[] packet) =>
            IncomingExtendedCommandPackets.ExtendedCommand(speaker.NetState, new SpanReader(packet.AsSpan(3)));

        uint tiller = (uint)boat.TillerMan.Serial;
        Send(ShipSnapshot.Request(Helm.Open, tiller));
        Send(ShipSnapshot.Request(Helm.ReadName, tiller));
        Assert.Equal("", LastFrame(speaker).ShipName);
        Send(ShipSnapshot.NamePacket(tiller, "Not mine"));
        Assert.Equal("", LastFrame(speaker).ShipName);
        boat.Owner = speaker;
        Send(ShipSnapshot.NamePacket(tiller, "Étoile"));
        Assert.Equal("Étoile", boat.ShipName);
        Assert.Equal("Étoile", LastFrame(speaker).ShipName);
        Assert.Null(speaker.Prompt);
        var invalid = ShipSnapshot.NamePacket(tiller, "invalid");
        invalid[12]++;
        Send(invalid);
        Assert.Equal("Étoile", boat.ShipName);
        Send(ShipSnapshot.NamePacket(tiller, ""));
        Assert.True(string.IsNullOrEmpty(boat.ShipName));
    });

    private static ShipSnapshot LastFrame(Mobile speaker)
    {
        var data = speaker.NetState.SendBuffer.GetReadSpan();
        int start = data.LastIndexOf(new byte[] { 0, ShipSnapshot.Command, ShipSnapshot.Version });
        Assert.True(start >= 3);
        int length = data[start - 2] * 256 + data[start - 1];
        return Assert.IsType<ShipSnapshot>(ShipSnapshot.Decode(data.Slice(start + 2, length - 5).ToArray()));
    }

    [Fact]
    public void GroundedBroadsideCanOnlyMoveOffTheShore() => WithSpeaker((boat, speaker, _) =>
    {
        var coast = Prefabs.Coastline.Anchor;
        boat.MoveToWorld(new Point3D(coast.X - 1, coast.Y, -5), boat.Map);
        boat.UpdateComponents();
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y, -2), boat.Map);

        // Moving parallel to a straight bank and moving further inland both fail.
        speaker.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(150);
        Assert.False(boat.IsMoving);
        Assert.Equal(0, LastFrame(speaker).OffsetY);
        speaker.DoSpeech("right", [0x48], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(150);
        Assert.False(boat.IsMoving);
        Assert.Equal(0, LastFrame(speaker).OffsetX);

        // The first retreat still touches the same dry tiles.
        speaker.DoSpeech("left", [0x47], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(150);
        Assert.True(boat.IsMoving);
        Assert.True(LastFrame(speaker).OffsetX < 0);
        TimerWheelScope.RunFor(1300);
        Assert.True(boat.X < coast.X - 2);
        speaker.DoSpeech("right", [0x48], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(2400);
        Assert.False(boat.IsMoving);
        Assert.Equal(coast.X - 2, boat.X);
        Assert.InRange(LastFrame(speaker).OffsetX, -2048, 0);
    });

    [Fact]
    public void GroundedSternCanLeaveASteppedBankButCannotPushThroughAWall() => WithSpeaker((boat, speaker, _) =>
    {
        using var terrain = TestTerrain.Scope();
        // Eastbound with the tiller at (4647, 1329). The water statics start
        // at X 4649, 4648 and 4646 across the three rows under the stern.
        const int x = 4651, y = 1329;
        TestTerrain.FillLand(new Rectangle2D(x - 8, y - 8, 24, 16), TestTiles.SeaWater, -5);
        int[] bank = [4649, 4648, 4646];
        for (var i = 0; i < bank.Length; ++i)
        {
            TestTerrain.FillLand(new Rectangle2D(x - 8, y - 1 + i, bank[i] - x + 9, 1), TestTiles.Grass, 0);
            TestTerrain.AddStatic(bank[i], y - 1 + i, 0x1796, -5);
        }
        Assert.True(boat.SetFacing(Direction.East));
        boat.MoveToWorld(new Point3D(x, y, -5), boat.Map);
        boat.UpdateComponents();
        speaker.MoveToWorld(new Point3D(x, y, -2), boat.Map);

        TestTerrain.AddStatic(x + 6, y, TestTiles.Wall, 0);
        speaker.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(150);
        Assert.False(boat.IsMoving);
        Assert.Equal(0, LastFrame(speaker).OffsetX);

        TestTerrain.ClearStatics(x + 6, y);
        speaker.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(1600);
        Assert.True(boat.IsMoving);
        Assert.True(boat.X >= x + 3);
    });

    [Fact]
    public void GroundedBowCanTurnBackToSea() => WithSpeaker((boat, speaker, _) =>
    {
        var coast = Prefabs.Coastline.Anchor;
        Assert.True(boat.SetFacing(Direction.East));
        boat.MoveToWorld(new Point3D(coast.X - 5, coast.Y, -5), boat.Map);
        boat.UpdateComponents();
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y, -2), boat.Map);
        speaker.DoSpeech("turn left", [0x66], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(2500);
        Assert.Equal(Direction.North, boat.Facing);
        Assert.Equal(0, LastFrame(speaker).Heading);
    });

    [Fact]
    public void CoastStopsTheSweepingBowBeforeTheProxyTurns() => WithSpeaker((boat, speaker, _) =>
    {
        var coast = Prefabs.Coastline.Anchor;
        boat.MoveToWorld(new Point3D(coast.X - 4, coast.Y, -5), boat.Map);
        boat.UpdateComponents();
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y, -2), boat.Map);
        speaker.DoSpeech("turn right", [0x65], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(2600);
        var stopped = LastFrame(speaker);
        Assert.False(boat.IsMoving);
        Assert.Equal(Direction.North, boat.Facing);
        // The starboard corner of the stem should meet the western edge
        // of the first land tile within one fine unit, without crossing it.
        double angle = stopped.Heading * Math.PI / 1800;
        double bow = 5.5 * Math.Sin(angle) + (1.25 / 22) * Math.Cos(angle);
        Assert.InRange(3.5 - bow, 0, 1.0 / 22);
        speaker.DoSpeech("turn left", [0x66], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(350);
        Assert.True(LastFrame(speaker).Heading < stopped.Heading);
    });

    [Fact]
    public void ProxyCannotPickUpSomeoneOnTheQuay() => WithSpeaker((boat, speaker, world) =>
    {
        var coast = Prefabs.Coastline.Anchor;
        boat.MoveToWorld(new Point3D(coast.X - 4, coast.Y, -5), boat.Map);
        boat.UpdateComponents();
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y, -2), boat.Map);
        var bystander = world.NewPlayer();
        bystander.MoveToWorld(coast, boat.Map);
        speaker.DoSpeech("right", [0x48], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(2400);
        Assert.False(boat.Contains(bystander));
        speaker.DoSpeech("left", [0x47], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(1200);
        Assert.Equal(coast, bystander.Location);
    });

    [Fact]
    public void BroadsideComesAlongsideWithoutCountingSailOverhangAsHull() => WithSpeaker((boat, speaker, _) =>
    {
        var coast = Prefabs.Coastline.Anchor;
        boat.MoveToWorld(new Point3D(coast.X - 5, coast.Y, -5), boat.Map);
        boat.UpdateComponents();
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y, -2), boat.Map);
        speaker.DoSpeech("right", [0x48], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(3000);
        Assert.False(boat.IsMoving);
        Assert.Equal(coast.X - 2, boat.X);
        Assert.InRange(LastFrame(speaker).OffsetX, -2048, 0);
        speaker.DoSpeech("left", [0x47], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(700);
        Assert.True(boat.X < coast.X - 2);
    });

    private sealed class ProbeSpell(Mobile caster) : ITargetingSpell<Mobile>
    {
        public Mobile Caster => caster;
        public int TargetRange => 2;
        public Mobile Hit { get; private set; }
        public void Target(Mobile target) => Hit = target;
        public void FinishSequence()
        {
        }
    }

    private sealed class ProbeTarget(int range) : Target(range, true, TargetFlags.None)
    {
        public object Hit { get; private set; }
        protected override void OnTarget(Mobile from, object targeted) => Hit = targeted;
    }

    private static void Sit(BaseBoat boat, Mobile pilot)
    {
        boat.TillerMan.OnDoubleClick(pilot);
        var request = ShipSnapshot.Request(Helm.Sit, (uint)boat.TillerMan.Serial);
        IncomingExtendedCommandPackets.ExtendedCommand(pilot.NetState, new SpanReader(request.AsSpan(3)));
        Assert.Equal((uint)pilot.Serial, LastFrame(pilot).Pilot);
    }

    [Fact]
    public void EngineRangeAndGenericTargetUseBothPhysicalEndpoints() => WithSpeaker((boat, pilot, world) =>
    {
        var shore = world.Track(new Mobile());
        shore.MoveToWorld(new Point3D(boat.X + 1, boat.Y + 6, pilot.Z), boat.Map);
        Sit(boat, pilot);
        Assert.True(shore.InRange(pilot, 2));
        Assert.Equal(2d, pilot.GetDistanceToSqrt(shore));
        Assert.Equal(2d, shore.GetDistanceToSqrt((IPoint2D)pilot));
        Assert.Equal(2d, pilot.GetDistanceToSqrt(shore.Location));
        Assert.False(pilot.InRange(pilot.Location, 2));
        var backpack = pilot.Backpack;
        if (backpack == null)
        {
            backpack = new Backpack();
            pilot.AddItem(backpack);
        }
        var carried = world.TrackItem(new Item(TestTiles.Plain));
        backpack.DropItem(carried);
        var ownItem = new ProbeTarget(0);
        ownItem.Invoke(pilot, carried);
        Assert.Same(carried, ownItem.Hit);
        var nonlocal = new ProbeTarget(2);
        nonlocal.Invoke(shore, carried);
        Assert.Null(nonlocal.Hit);
        var target = new ProbeTarget(2);
        target.Invoke(shore, pilot);
        Assert.Same(pilot, target.Hit);
        var reverse = new ProbeTarget(2);
        reverse.Invoke(pilot, shore);
        Assert.Same(shore, reverse.Hit);
        var tooFar = new ProbeTarget(1);
        tooFar.Invoke(shore, pilot);
        Assert.Null(tooFar.Hit);
    });

    [Fact]
    public void HelmSightLineIsBlockedOnlyOnTheVisiblePath() => WithSpeaker((boat, pilot, world) =>
    {
        var shore = world.NewPlayer();
        pilot.MoveToWorld(new Point3D(boat.X - 1, boat.Y + 3, pilot.Z), boat.Map);
        shore.MoveToWorld(new Point3D(boat.X + 1, boat.Y + 7, pilot.Z), boat.Map);
        Sit(boat, pilot);
        var eye = new Point3D(boat.X + 1, boat.Y + 4, pilot.Z + 14);
        var end = new Point3D(shore.X, shore.Y, shore.Z + 14);
        Assert.Equal(eye, boat.Map.GetPoint(pilot, true));
        Assert.True(pilot.InLOS(shore));
        var wall = world.TrackItem(new Item(TestTiles.Wall));
        wall.MoveToWorld(new Point3D(boat.X + 1, boat.Y + 5, pilot.Z), boat.Map);
        Assert.True(boat.Map.LineOfSight(new Point3D(pilot.X, pilot.Y, pilot.Z + 14), end));
        Assert.False(pilot.InLOS(shore));
        Assert.False(shore.InLOS(pilot));
        Assert.False(pilot.InLOS(end));
        Assert.False(shore.InLOS((object)pilot));
        var target = new ProbeTarget(8);
        target.Invoke(shore, pilot);
        Assert.Null(target.Hit);
    });

    private static Point3D EffectPoint(ReadOnlySpan<byte> packet, int offset) =>
        new(BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]),
            BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]), (sbyte)packet[offset + 4]);

    [Fact]
    public void EffectAudienceUsesTheSeatAtBothRangeBoundaries() => WithSpeaker((boat, pilot, _) =>
    {
        Sit(boat, pilot);
        var seat = pilot.InteractionLocation();
        var range = Core.GlobalMaxUpdateRange;
        var near = new Point3D(seat.X, seat.Y + range, seat.Z);
        var far = new Point3D(pilot.X, pilot.Y - range, pilot.Z);
        pilot.ProcessDelta();
        var before = pilot.NetState.SendBuffer.GetReadSpan().Length;
        Effects.SendLocationEffect(far, boat.Map, 42, 1);
        Assert.Equal(before, pilot.NetState.SendBuffer.GetReadSpan().Length);
        Effects.SendLocationEffect(near, boat.Map, 42, 1);
        var sent = pilot.NetState.SendBuffer.GetReadSpan();
        Assert.Equal(before + OutgoingEffectPackets.HuedEffectLength, sent.Length);
        Assert.Equal(near, EffectPoint(sent[before..], 12));
    });

    [Fact]
    public void EffectPacketsResolveBothEndsOfATurningDeckOnce() => WithSpeaker((boat, pilot, world) =>
    {
        var rider = world.NewPlayer();
        rider.MoveToWorld(new Point3D(boat.X, boat.Y - 2, pilot.Z), boat.Map);
        Sit(boat, pilot);
        pilot.DoSpeech("turn right", [0x65], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(750);
        var seat = pilot.InteractionLocation();
        var passenger = rider.InteractionLocation();
        Assert.NotEqual(pilot.Location, seat);
        Assert.NotEqual(rider.Location, passenger);
        var packet = new byte[OutgoingEffectPackets.ParticleEffectLength];
        OutgoingEffectPackets.CreateMovingParticleEffect(packet, pilot, rider, 42, 1, 2, false, false, 0, 0, 0, 0, 0, 0, 0);
        Assert.Equal(seat, EffectPoint(packet, 12));
        Assert.Equal(passenger, EffectPoint(packet, 17));
        packet[0] = 0;
        OutgoingEffectPackets.CreateBoltEffect(packet, pilot, 0);
        Assert.Equal(seat, EffectPoint(packet, 12));
        Assert.Equal(seat, EffectPoint(packet, 17));
        packet[0] = 0;
        OutgoingEffectPackets.CreateSoundEffect(packet, 42, rider);
        Assert.Equal(passenger.X, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6)));
        Assert.Equal(passenger.Y, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8)));
        Effects.SendMovingEffect(rider, pilot, 42, 1, 2);
        var sent = pilot.NetState.SendBuffer.GetReadSpan()[^OutgoingEffectPackets.HuedEffectLength..];
        Assert.Equal(0xC0, sent[0]);
        Assert.Equal(passenger, EffectPoint(sent, 12));
        Assert.Equal(seat, EffectPoint(sent, 17));
    });

    [Fact]
    public void HelmChangesBothSidesOfRangeAndSpellTargetingUntilStand() => WithSpeaker((boat, pilot, world) =>
    {
        var observer = world.NewPlayer();
        observer.MoveToWorld(new Point3D(boat.X + 1, boat.Y + 6, boat.Z + 3), boat.Map);
        var deck = pilot.Location;
        Assert.False(observer.InRange(pilot, 2));
        Assert.False(pilot.InRange(observer, 2));
        boat.TillerMan.OnDoubleClick(pilot);
        void Order(Helm op) => IncomingExtendedCommandPackets.ExtendedCommand(pilot.NetState,
            new SpanReader(ShipSnapshot.Request(op, (uint)boat.TillerMan.Serial).AsSpan(3)));
        Order(Helm.Sit);
        Assert.Equal(deck, pilot.Location);
        Assert.Equal(new Point3D(boat.X + 1, boat.Y + 4, boat.Z + 3), pilot.InteractionLocation());
        Assert.True(pilot.InRange(observer, 2));
        Assert.True(observer.InRange(pilot, 2));
        Assert.False(pilot.InRange(deck, 2));
        var spell = new ProbeSpell(observer);
        new SpellTarget<Mobile>(spell, TargetFlags.None) { CheckLOS = false }.Invoke(observer, pilot);
        Assert.Same(pilot, spell.Hit);
        Order(Helm.Stand);
        Assert.Equal(deck, pilot.InteractionLocation());
        Assert.False(observer.InRange(pilot, 2));
        Assert.False(pilot.InRange(observer, 2));
        Assert.True(pilot.InRange(deck, 0));
    });

    [Fact]
    public void ShoreObjectFacesTheHelmAndAnOverheadActorStaysInWorldSpace() => WithSpeaker((boat, pilot, world) =>
    {
        var shoreItem = world.TrackItem(new Item(0x126D));
        shoreItem.MoveToWorld(new Point3D(boat.X + 3, boat.Y + 4, boat.Z + 3), boat.Map);
        void AssertHelmIsWest()
        {
            var helm = PhysicalPosition.RelativeTo(PhysicalPosition.Of(pilot), shoreItem);
            var dx = helm.X - SpherePhysics.FromTile(shoreItem.X, shoreItem.SubX);
            var dy = helm.Y - SpherePhysics.FromTile(shoreItem.Y, shoreItem.SubY);
            Assert.True(dx < 0);
            Assert.True(Math.Abs(dx) > Math.Abs(dy));
        }

        var above = world.Track(new Mobile());
        above.MoveToWorld(new Point3D(boat.X, boat.Y + 2, boat.Z + 30), boat.Map);
        Sit(boat, pilot);
        AssertHelmIsWest();
        pilot.DoSpeech("turn right", [0x65], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(450);
        Assert.Equal(boat.Z + 30, above.Z);
        Assert.DoesNotContain((uint)above.Serial, LastFrame(pilot).Members);
        Assert.Equal(above.Location, above.InteractionLocation());
        AssertHelmIsWest();
    });

    [Fact]
    public void PassengerCargoAndCarriedItemsUseOneFrameAndReleaseItOnDisable() => WithSpeaker((boat, rider, world) =>
    {
        var cargo = world.TrackItem(new Item(0x126D));
        cargo.MoveToWorld(new Point3D(boat.X, boat.Y + 2, boat.Z + 3), boat.Map);
        var stored = cargo.Location;
        rider.MoveToWorld(new Point3D(boat.X, boat.Y + 1, boat.Z + 3), boat.Map);
        rider.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
        rider.DoSpeech("turn right", [0x65], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(450);
        var frame = LastFrame(rider);
        var actor = PhysicalPosition.Of(rider);
        var item = PhysicalPosition.Of(cargo);
        var relative = PhysicalPosition.RelativeTo(actor, cargo);
        Assert.InRange(Math.Abs(relative.X - rider.X * (long)ShipFrame.Tile), 0, 1);
        Assert.InRange(Math.Abs(relative.Y - rider.Y * (long)ShipFrame.Tile), 0, 1);
        double angle = frame.Heading * Math.PI / 1800;
        Assert.InRange(Math.Abs(item.X - actor.X + Math.Sin(angle) * ShipFrame.Tile), 0, 1);
        Assert.InRange(Math.Abs(item.Y - actor.Y - Math.Cos(angle) * ShipFrame.Tile), 0, 1);
        if (rider.Backpack == null)
        {
            rider.AddItem(new Backpack());
        }
        Assert.Equal(actor, PhysicalPosition.Of(rider.Backpack));
        Assert.NotEqual(stored, cargo.InteractionLocation());
        SetSubTileSailing(false);
        Assert.Equal(rider.Location, rider.InteractionLocation());
        Assert.Equal(cargo.Location, cargo.InteractionLocation());
        Assert.Null(EntityPosition.Project);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WandPacketStartsAtRotatedDeckOrSeat(bool pilot) => WithSpeaker((boat, speaker, world) =>
    {
        speaker.AccessLevel = AccessLevel.Administrator;
        speaker.MoveToWorld(new Point3D(boat.X, boat.Y + 2, boat.Z + 3), boat.Map);
        var wand = world.TrackItem(new WandOfPhysicsAndLighting());
        if (speaker.Backpack == null)
        {
            speaker.AddItem(new Backpack());
        }
        speaker.Backpack.DropItem(wand);
        if (pilot)
        {
            boat.TillerMan.OnDoubleClick(speaker);
            var sit = ShipSnapshot.Request(Helm.Sit, (uint)boat.TillerMan.Serial);
            IncomingExtendedCommandPackets.ExtendedCommand(speaker.NetState, new SpanReader(sit.AsSpan(3)));
        }
        speaker.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
        speaker.DoSpeech("turn right", [0x65], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(450);
        var pose = LastFrame(speaker);
        Assert.InRange(pose.Heading, 135, 225);
        Assert.Equal(pilot, pose.Pilot != 0);
        wand.OnDoubleClick(speaker);
        speaker.Target.Invoke(speaker, new LandTarget(new Point3D(boat.X + 6, boat.Y, -5), boat.Map));
        var packets = speaker.NetState.SendBuffer.GetReadSpan();
        int index = packets.LastIndexOf(new byte[] { 0xBF, 0, 47, 0, FireworkWire.Subcommand, FireworkWire.Version });
        Assert.True(index >= 0);
        int offset = index + 23;
        var launch = FireworkWire.GetBody(packets.ToArray(), ref offset, BodyShape.Firework);
        double a = pose.Heading * Math.PI / 1800;
        double side = pilot ? 5.0 / 22 : 0, aft = pilot ? 4 - 6.0 / 22 : 2;
        double dx = side * Math.Cos(a) - aft * Math.Sin(a), dy = side * Math.Sin(a) + aft * Math.Cos(a);
        Assert.InRange(Math.Abs(launch.X - (pose.X + dx) * ShipFrame.Tile - 2 * pose.OffsetX), 0, 2);
        Assert.InRange(Math.Abs(launch.Y - (pose.Y + dy) * ShipFrame.Tile - 2 * pose.OffsetY), 0, 2);
        Assert.Equal(SpherePhysics.ZToQ(boat.Z + (pilot ? 11 : 9)), launch.Z);
        speaker.DoSpeech("stop", [0x4F], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor((FireworkBurst.MaxTicks + 20) * SpherePhysics.TickMs + 1000);
        Assert.Equal(0, PhysicsFireworks.ActiveCount);
    });

    [Fact]
    public void SpeechStartsWithoutAPanelAndTurnsWhileUnderWay() => WithSpeaker((boat, speaker, _) =>
    {
        var origin = boat.Location;
        speaker.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
        Assert.True(ShipController.UnderWay(boat));
        TimerWheelScope.RunFor(150);
        var frame = LastFrame(speaker);
        Assert.Equal(origin, boat.Location);
        Assert.InRange(frame.OffsetY, -9020, -9000);
        Assert.Equal(ShipFlags.Active | ShipFlags.Moving, frame.Flags);
        Assert.Equal(0u, frame.Pilot);

        speaker.DoSpeech("turn right", [0x65], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(600);
        Assert.InRange(LastFrame(speaker).Heading, 180, 360);
        Assert.True(boat.Y < origin.Y);
        TimerWheelScope.RunFor(1800);
        Assert.Equal(900, LastFrame(speaker).Heading);
        Assert.True(boat.X > origin.X);
        Assert.True(boat.IsMoving);
        speaker.DoSpeech("furl sail", [0x69], MessageType.Regular, 0x3B2);
        Assert.False(boat.IsMoving);
        var stopped = boat.Location;
        speaker.DoSpeech("come about", [0x67], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(4500);
        Assert.Equal(2700, LastFrame(speaker).Heading);
        Assert.Equal(stopped, boat.Location);
        Assert.False(boat.IsMoving);
    });

    [Fact]
    public void SlowSingleAnchorAndStockOrdersRemainDistinct() => WithSpeaker((boat, speaker, _) =>
    {
        var origin = boat.Location;
        void Say(string text, int keyword) => speaker.DoSpeech(text, [keyword], MessageType.Regular, 0x3B2);
        Say("slow forward", 0x52);
        TimerWheelScope.RunFor(150);
        Assert.InRange(LastFrame(speaker).OffsetY, -4510, -4500);
        Say("drop anchor", 0x6A);
        Say("unfurl sail", 0x68);
        Assert.True(boat.Anchored);
        Assert.False(boat.IsMoving);
        Say("raise anchor", 0x6B);
        Say("one back left", 0x5F);
        TimerWheelScope.RunFor(1200);
        Assert.Equal(new Point3D(origin.X - 1, origin.Y + 1, origin.Z), boat.Location);
        Assert.False(boat.IsMoving);
        Say("port", 0x4A);
        TimerWheelScope.RunFor(450);
        Assert.InRange(LastFrame(speaker).Heading, 3300, 3599);
        Say("stop", 0x4F);
        Assert.False(boat.IsMoving);
        SetSubTileSailing(false);
        Say("forward", 0x45);
        Assert.True(boat.IsMoving);
        Assert.False(ShipController.UnderWay(boat));
        SetSubTileSailing(true);
        Say("starboard", 0x49);
        TimerWheelScope.RunFor(2400);
        Assert.True(ShipController.UnderWay(boat));
        Assert.Equal(900, LastFrame(speaker).Heading);
        Say("stop", 0x4F);
        Assert.False(boat.IsMoving);
    });

    [Theory]
    [InlineData(0x58, -1, 0)]
    [InlineData(0x59, 1, 0)]
    [InlineData(0x5A, 0, -1)]
    [InlineData(0x5B, 0, 1)]
    [InlineData(0x5C, -1, -1)]
    [InlineData(0x5D, 1, -1)]
    [InlineData(0x5E, 1, 1)]
    [InlineData(0x5F, -1, 1)]
    public void OneMoveUsesTheShipAxesAndStops(int keyword, int dx, int dy) => WithSpeaker((boat, speaker, _) =>
    {
        var origin = boat.Location;
        boat.OnSpeech(new SpeechEventArgs(speaker, "one", MessageType.Regular, 0x3B2, [keyword]));
        TimerWheelScope.RunFor(150);
        var first = LastFrame(speaker);
        Assert.Equal(dx, Math.Sign(first.OffsetX));
        Assert.Equal(dy, Math.Sign(first.OffsetY));
        Assert.Equal(origin, boat.Location);
        TimerWheelScope.RunFor(1000);
        Assert.Equal(new Point3D(origin.X + dx, origin.Y + dy, origin.Z), boat.Location);
        Assert.False(boat.IsMoving);
        Assert.False(LastFrame(speaker).Flags.HasFlag(ShipFlags.Moving));
    });

    [Fact]
    public void SpeechDoesNotRequireThePanelOrSendCustomFramesToStandardClients() =>
        WithSpeaker((boat, speaker, _) =>
        {
            speaker.DoSpeech("forward", [0x45], MessageType.Regular, 0x3B2);
            TimerWheelScope.RunFor(750);
            Assert.True(ShipController.UnderWay(boat));
            Assert.True(boat.Y < Prefabs.DeepSea.Anchor.Y);
            Assert.False(speaker.HasGump<ShipController.BoatControlsGump>());
            Assert.Equal(-1, speaker.NetState.SendBuffer.GetReadSpan().IndexOf(
                new byte[] { 0, ShipSnapshot.Command, ShipSnapshot.Version }));
            speaker.DoSpeech("stop", [0x4F], MessageType.Regular, 0x3B2);
            Assert.False(boat.IsMoving);
        }, hello: false);

    [Fact]
    public void SpokenCourseTurnsAndStopsAtEachRequestedPin() => WithSpeaker((boat, speaker, world) =>
    {
        var origin = boat.Location;
        var chart = world.TrackItem(new Server.Items.MapItem(boat.Map));
        chart.SetDisplay(origin.X - 10, origin.Y - 10, origin.X + 10, origin.Y + 10, 20, 20);
        chart.AddPin(12, 10);
        chart.AddPin(12, 8);
        chart.MoveToWorld(speaker.Location, boat.Map);
        boat.AssociateMap(chart);
        speaker.DoSpeech("single 1", [0x64], MessageType.Regular, 0x3B2);
        TimerWheelScope.RunFor(500);
        Assert.InRange(LastFrame(speaker).Heading, 100, 300);
        Assert.True(TimerWheelScope.RunUntil(() => !boat.IsMoving, 4000));
        Assert.Equal(new Point3D(origin.X + 2, origin.Y, origin.Z), boat.Location);
        Assert.Equal(1, boat.NextNavPoint);
        speaker.DoSpeech("continue", [0x62], MessageType.Regular, 0x3B2);
        Assert.True(TimerWheelScope.RunUntil(() => !boat.IsMoving, 4500));
        Assert.Equal(new Point3D(origin.X + 2, origin.Y - 2, origin.Z), boat.Location);
        Assert.Equal(-1, boat.NextNavPoint);
    });

    [Fact]
    public void CommandButtonsCanPreselectAndChangeSailWithoutStartingOrStopping() => WithSpeaker((boat, captain, _) =>
    {
        void Order(Helm op, int value = 0) => IncomingExtendedCommandPackets.ExtendedCommand(captain.NetState,
            new SpanReader(ShipSnapshot.Request(op, op == Helm.Instruments ? 0 : (uint)boat.TillerMan.Serial, value).AsSpan(3)));

        Order(Helm.Open);
        Assert.False(LastFrame(captain).HasSailTelemetry);
        Order(Helm.Instruments);
        Order(Helm.Lower);
        Assert.True(LastFrame(captain).HasSailTelemetry);
        Assert.Equal(SailSetting.Cruise, LastFrame(captain).Sail);
        Order(Helm.SetSail, (int)SailSetting.Slow);
        Assert.Equal(SailSetting.Slow, LastFrame(captain).Sail);
        Assert.True(boat.Anchored);
        Order(Helm.Raise);
        Assert.False(boat.IsMoving);
        Order(Helm.Forward);
        TimerWheelScope.RunFor(550);
        Assert.Equal(10, LastFrame(captain).Speed);
        Order(Helm.SetSail, (int)SailSetting.Full);
        Assert.Equal(10, LastFrame(captain).Speed);
        TimerWheelScope.RunFor(110);
        Assert.InRange(LastFrame(captain).Speed, 11, 34);
        TimerWheelScope.RunFor(700);
        Assert.Equal(35, LastFrame(captain).Speed);
        Assert.Equal(ShipMotion.Ahead, LastFrame(captain).Motion);
        Order(Helm.SetSail, 3);
        Order(Helm.Open);
        Assert.Equal(SailSetting.Full, LastFrame(captain).Sail);
        Order(Helm.SetSail, (int)SailSetting.Cruise);
        TimerWheelScope.RunFor(550);
        Assert.Equal(20, LastFrame(captain).Speed);
        Order(Helm.Stop);
        Assert.Equal(0, LastFrame(captain).Speed);
        Assert.Equal(ShipMotion.Stopped, LastFrame(captain).Motion);
        Assert.Equal(0u, LastFrame(captain).Pilot);
        Order(Helm.Port);
        TimerWheelScope.RunFor(550);
        Assert.Equal(ShipMotion.Port, LastFrame(captain).Motion);
        Order(Helm.Stop);
        Order(Helm.Backward);
        TimerWheelScope.RunFor(550);
        Assert.Equal(ShipMotion.Astern, LastFrame(captain).Motion);
    });

    [Theory]
    [InlineData(Helm.Manual, 7)]
    [InlineData(Helm.Aim, 0)]
    public void PilotSailKeepsItsSpeedPastTheInputTimeoutAndBrakesToRest(Helm drive, int value) =>
        WithSpeaker((boat, pilot, _) =>
        {
            void Order(Helm op, int arg = 0) => IncomingExtendedCommandPackets.ExtendedCommand(pilot.NetState,
                new SpanReader(ShipSnapshot.Request(op, op == Helm.Instruments ? 0 : (uint)boat.TillerMan.Serial, arg).AsSpan(3)));

            Order(Helm.Instruments);
            Sit(boat, pilot);
            Order(Helm.SetSail, (int)SailSetting.Full);
            Order(drive, value);
            TimerWheelScope.RunFor(150);
            Assert.InRange(LastFrame(pilot).Speed, 1, 34);
            TimerWheelScope.RunFor(1000);
            Assert.Equal(35, LastFrame(pilot).Speed);
            Assert.Equal(ShipMotion.Ahead, LastFrame(pilot).Motion);
            Order(Helm.Manual, 1);
            TimerWheelScope.RunFor(200);
            Assert.InRange(LastFrame(pilot).Speed, 1, 34);
            TimerWheelScope.RunFor(500);
            Assert.Equal(0, LastFrame(pilot).Speed);
            Assert.False(boat.IsMoving);
            Assert.Equal(SailSetting.Full, LastFrame(pilot).Sail);
        });

    [Fact]
    public void DownFromRestMovesAsternWithoutTurningTheHull() => WithSpeaker((boat, pilot, _) =>
    {
        pilot.MoveToWorld(new Point3D(boat.X, boat.TillerMan.Y - 1, pilot.Z), boat.Map);
        boat.TillerMan.OnDoubleClick(pilot);
        var heading = LastFrame(pilot).Heading;
        var stoppedY = boat.Y;
        IncomingExtendedCommandPackets.ExtendedCommand(
            pilot.NetState, new SpanReader(ShipSnapshot.Request(Helm.Manual, (uint)boat.TillerMan.Serial, 1).AsSpan(3)));
        TimerWheelScope.RunFor(600);
        Assert.True(boat.Y > stoppedY);
        Assert.Equal(heading, LastFrame(pilot).Heading);
    });

    [Fact]
    public void DoubleClickTogglesTheHelmAndOppositeInputBrakesWithoutReversing() => WithSpeaker((boat, pilot, _) =>
    {
        void Request(Helm op, int value = 0) => IncomingExtendedCommandPackets.ExtendedCommand(
            pilot.NetState, new SpanReader(ShipSnapshot.Request(op, (uint)boat.TillerMan.Serial, value).AsSpan(3)));

        var old = pilot.Location;
        pilot.MoveToWorld(new Point3D(boat.X, boat.TillerMan.Y - 1, pilot.Z), boat.Map);
        Assert.False(boat.TillerMan.HandlesOnMovement);
        Request(Helm.Open);
        Assert.Equal(0u, LastFrame(pilot).Pilot);
        boat.TillerMan.OnDoubleClick(pilot);
        Assert.Equal((uint)pilot.Serial, LastFrame(pilot).Pilot);
        Request(Helm.Open);
        Assert.Equal((uint)pilot.Serial, LastFrame(pilot).Pilot);
        Request(Helm.Manual, 7);
        TimerWheelScope.RunFor(200);
        Request(Helm.Manual, 5);
        TimerWheelScope.RunFor(200);
        Request(Helm.Manual, 4);
        TimerWheelScope.RunFor(200);
        var heading = LastFrame(pilot).Heading;
        Assert.InRange(heading, 1, 200);
        Assert.True(boat.Y < old.Y);
        Request(Helm.Left);
        TimerWheelScope.RunFor(400);
        Assert.Equal(heading - ShipFrame.TurnStep, LastFrame(pilot).Heading);
        Assert.True(boat.IsMoving);
        Request(Helm.Manual, 8);
        Request(Helm.Manual, 7);
        TimerWheelScope.RunFor(300);
        Assert.Equal(heading, LastFrame(pilot).Heading);
        Assert.True(boat.IsMoving);
        Request(Helm.Manual, 1);
        TimerWheelScope.RunFor(200);
        Assert.True(boat.IsMoving);
        Request(Helm.Manual, 1);
        TimerWheelScope.RunFor(400);
        Request(Helm.Manual, 1);
        Assert.False(boat.IsMoving);
        Request(Helm.Manual, 4);
        Request(Helm.Manual, 1);
        Assert.True(boat.IsMoving);
        Request(Helm.Manual, 7);
        TimerWheelScope.RunFor(500);
        Assert.False(boat.IsMoving);
        Request(Helm.Manual, 4);
        Request(Helm.Manual, 7);
        Assert.True(boat.IsMoving);
        Request(Helm.Lower);
        Assert.False(boat.IsMoving);
        boat.TillerMan.OnDoubleClick(pilot);
        Assert.Equal(0u, LastFrame(pilot).Pilot);
    });

    [Fact]
    public void ToggleBoardCompeteSteerStandAndDisconnect()
    {
        using var clock = new TimerWheelScope();
        using var world = new MobileTestHarness();
        using var a = PacketTestUtilities.CreateTestNetState();
        using var b = PacketTestUtilities.CreateTestNetState();
        Prefabs.DeepSea.AssertPresent();
        var origin = Prefabs.DeepSea.Anchor;
        var boat = world.TrackItem(new TestBoat());
        boat.MoveToWorld(origin, Map.Maps[1]);
        boat.UpdateComponents();
        var tiller = (uint)boat.TillerMan.Serial;
        var crate = world.TrackItem(new Item(0xE7D));
        crate.MoveToWorld(new Point3D(origin.X - 1, origin.Y, origin.Z + 3), boat.Map);

        Mobile Client(NetState state, int dx)
        {
            var m = world.NewPlayer();
            m.Player = true;
            m.Body = 400;
            m.Str = m.Dex = m.Int = 100;
            state.Account = new MockAccount();
            state.Mobile = m;
            m.NetState = state;
            m.MoveToWorld(new Point3D(origin.X + dx, origin.Y, origin.Z + 3), boat.Map);
            Request(state, Helm.Hello);
            return m;
        }

        void Request(NetState state, Helm op, int value = 0)
        {
            var packet = ShipSnapshot.Request(op, op == Helm.Hello ? 0 : tiller, value);
            IncomingExtendedCommandPackets.ExtendedCommand(state, new SpanReader(packet.AsSpan(3)));
        }

        static bool Blocked(Mobile m)
        {
            var e = new MovementEventArgs(m, Direction.East);
            EventSink.InvokeMovement(e);
            return e.Blocked;
        }

        var captain = Client(a, 0);
        var passenger = Client(b, 1);
        var horse = world.Track(new Server.Mobiles.Horse());
        horse.MoveToWorld(new Point3D(origin.X, origin.Y + 1, origin.Z + 3), boat.Map);
        horse.ControlMaster = captain;
        horse.Controlled = true;
        horse.ControlOrder = Server.Mobiles.OrderType.Stay;
        horse.Home = horse.Location;
        captain.AccessLevel = AccessLevel.GameMaster;
        try
        {
            Assert.False(ShipController.Enabled);
            Request(a, Helm.Open);
            Assert.True(captain.HasGump<ShipController.BoatControlsGump>());
            Assert.Null(captain.Prompt);
            Request(a, Helm.Sit);
            Assert.False(Blocked(captain));
            SetSubTileSailing(true);
            Assert.True(ShipController.Enabled);
            var deck = captain.Location;
            captain.MoveToWorld(new Point3D(boat.TillerMan.X, boat.TillerMan.Y, deck.Z), boat.Map);
            var start = a.SendBuffer.GetReadSpan().Length;
            boat.TillerMan.OnDoubleClick(captain);
            Assert.False(captain.HasGump<ShipController.BoatControlsGump>());
            Assert.Null(captain.Prompt);
            var sent = a.SendBuffer.GetReadSpan()[start..];
            var open = sent.IndexOf(new byte[] { 0, ShipSnapshot.Command, ShipSnapshot.Version,
                (byte)(ShipFlags.Active | ShipFlags.Open) });
            Assert.True(open >= 3);
            var snapshot = ShipSnapshot.Decode(sent[(open + 2)..].ToArray());
            Assert.NotNull(snapshot);
            Assert.Equal(tiller, snapshot.Tiller);
            Assert.Single(snapshot.Members, id => id == (uint)captain.Serial);
            captain.MoveToWorld(deck, boat.Map);
            Request(b, Helm.Open);
            Request(b, Helm.Rename);
            Assert.Null(passenger.Prompt);
            Request(a, Helm.Sit);
            Assert.True(Blocked(captain));
            Request(a, Helm.Rename);
            Assert.IsType<RenameBoatPrompt>(captain.Prompt);
            Assert.True(Blocked(captain));
            Request(b, Helm.Sit);
            Request(b, Helm.Stand);
            Assert.True(Blocked(captain));
            Assert.False(Blocked(passenger));

            Request(a, Helm.Lower);
            Request(a, Helm.Manual, 8);
            TimerWheelScope.RunFor(500);
            Assert.False(boat.IsMoving);
            Assert.Equal(origin, boat.Location);
            Request(a, Helm.Raise);
            Request(a, Helm.Manual, 8);
            TimerWheelScope.RunFor(150);
            Assert.True(boat.IsMoving);
            Assert.False(boat.StartMove(Direction.North, true));
            Assert.Equal(origin, boat.Location);
            TimerWheelScope.RunFor(350);
            Assert.True(boat.Y < origin.Y);
            Assert.Equal(boat.Y, passenger.Y);
            Assert.Equal(horse.Location, horse.Home);
            Assert.Equal(boat.Y + 1, horse.Y);
            TimerWheelScope.RunFor(1400);
            Assert.True(boat.IsMoving);
            Request(a, Helm.Stop);
            Assert.False(boat.IsMoving);
            var stopped = boat.Location;
            TimerWheelScope.RunFor(700);
            Assert.Equal(stopped, boat.Location);
            // A gump turn keeps the throttle set. The server rotates both
            // deck offsets once, even if a tile boundary falls on the turn.
            Request(a, Helm.Forward);
            passenger.DoSpeech("stop", [0x4F], MessageType.Regular, 0x3B2);
            Assert.True(ShipController.UnderWay(boat));
            for (var i = 0; i < 20; i++)
            {
                Request(a, Helm.Right);
                TimerWheelScope.RunFor(ShipFrame.TickMs);
            }
            TimerWheelScope.RunFor(500);
            Assert.Equal(Direction.East, boat.Facing);
            Assert.True(boat.X > stopped.X);
            Assert.Equal(boat.X, passenger.X);
            Assert.Equal(boat.Y + 1, passenger.Y);
            Assert.Equal(boat.X, crate.X);
            Assert.Equal(boat.Y - 1, crate.Y);
            Assert.Equal(boat.X - 1, horse.X);
            Assert.Equal(boat.Y, horse.Y);
            Assert.Equal(horse.Location, horse.Home);
            Assert.True(Blocked(captain));
            stopped = boat.Location;
            Request(a, Helm.Stand);
            Assert.True(boat.IsMoving);
            Assert.False(Blocked(captain));
            Request(b, Helm.Sit);
            Assert.True(Blocked(passenger));
            EventSink.InvokeDisconnected(passenger);
            Assert.False(Blocked(passenger));

            Request(a, Helm.Sit);
            Assert.True(Blocked(captain));
            Request(a, Helm.Forward);
            SetSubTileSailing(false);
            Assert.False(Blocked(captain));
            TimerWheelScope.RunFor(800);
            Assert.Equal(stopped, boat.Location);
        }
        finally
        {
            SetSubTileSailing(false);
            EventSink.InvokeDisconnected(captain);
            EventSink.InvokeDisconnected(passenger);
            captain.NetState = passenger.NetState = null;
            a.Mobile = b.Mobile = null;
        }
    }

    [Fact]
    public void ServerConfigControlsSubTileSailingAndDirectiveIsRemoved()
    {
        using var clock = new TimerWheelScope();
        using var world = new MobileTestHarness();
        using var state = PacketTestUtilities.CreateTestNetState();
        var gm = world.NewPlayer();
        gm.Player = true;
        gm.Body = 400;
        gm.AccessLevel = AccessLevel.GameMaster;
        state.Account = new MockAccount();
        state.Mobile = gm;
        gm.NetState = state;
        try
        {
            SetSubTileSailing(false);
            Assert.False(ShipController.Enabled);
            Assert.False(CommandSystem.Entries.ContainsKey("UltimateShip"));
            CommandSystem.Handle(gm, "[ultimateship on");
            Assert.False(ShipController.Enabled);

            var hello = ShipSnapshot.Request(Helm.Hello);
            IncomingExtendedCommandPackets.ExtendedCommand(state, new SpanReader(hello.AsSpan(3)));
            Assert.Equal(0, (int)LastFrame(gm).Flags);

            SetSubTileSailing(true);
            Assert.True(ShipController.Enabled);
            Assert.Equal(ShipFlags.Enabled, LastFrame(gm).Flags);

            SetSubTileSailing(false);
            Assert.False(ShipController.Enabled);
            Assert.Null(EntityPosition.Project);
            Assert.Equal(0, (int)LastFrame(gm).Flags);
        }
        finally
        {
            SetSubTileSailing(false);
            EventSink.InvokeDisconnected(gm);
            gm.NetState = null;
            state.Mobile = null;
        }
    }
}
