using System;
using System.Buffers;

using Server;
using Server.BedPose;
using Server.Network;
using Server.Mobiles;
using Server.Tests;
using Server.Tests.Network;
using Server.Tests.Terrain;
using Uohd.BedPose;
using Xunit;

namespace UOContent.Tests.BedPose;

[Collection("Sequential Pathfinding Tests")]
public class BedPoseIntegrationTests : IDisposable
{
    private const ushort BedGraphic = 0x0A5D;
    private static bool _configured;
    private readonly MobileTestHarness _world = new();
    private readonly NetState _actorState;
    private readonly NetState _observerState;
    private readonly Mobile _actor;
    private readonly Mobile _observer;
    private readonly Item _bed;

    public BedPoseIntegrationTests()
    {
        if (!_configured)
        {
            BedPoseService.Configure();
            _configured = true;
        }

        _actorState = PacketTestUtilities.CreateTestNetState();
        _observerState = PacketTestUtilities.CreateTestNetState();
        _actor = Client(_actorState, 500, 500);
        _observer = Client(_observerState, 501, 500);
        _bed = _world.TrackItem(new Item(BedGraphic));
        _bed.MoveToWorld(_actor.Location, _actor.Map);
    }

    private Mobile Client(NetState state, int x, int y)
    {
        var mobile = _world.NewPlayer();
        mobile.Player = true;
        mobile.Body = 0x190;
        state.Account = new MockAccount();
        state.Mobile = mobile;
        mobile.NetState = state;
        var map = Map.Maps[1];
        map.GetAverageZ(x, y, out _, out var z, out _);
        mobile.MoveToWorld(new Point3D(x, y, z), map);
        return mobile;
    }

    private void Request(byte[] packet) => IncomingExtendedCommandPackets.ExtendedCommand(_actorState, new SpanReader(packet.AsSpan(3)));

    private byte[] Lie(Item bed) => BedWire.LieMessage(true, 0, (uint)bed.Serial, (ushort)bed.ItemID,
        (ushort)bed.X, (ushort)bed.Y, (sbyte)bed.Z, (sbyte)bed.SubX, (sbyte)bed.SubY);

    private byte[] Set() => BedWire.LieMessage(false, (uint)_actor.Serial, (uint)_bed.Serial, BedGraphic,
        (ushort)_bed.X, (ushort)_bed.Y, (sbyte)_bed.Z, (sbyte)_bed.SubX, (sbyte)_bed.SubY);

    private static bool Contains(NetState state, byte[] packet) => state.SendBuffer.GetReadSpan().IndexOf(packet) >= 0;

    [Fact]
    public void ValidRequestBroadcastsAndLateVisibilityReceivesPose()
    {
        Request(Lie(_bed));
        Assert.True(Contains(_actorState, Set()));
        Assert.True(Contains(_observerState, Set()));

        using var lateState = PacketTestUtilities.CreateTestNetState();
        var late = Client(lateState, 502, 500);
        lateState.SendMobileIncoming(late, _actor);
        Assert.True(Contains(lateState, Set()));
        late.NetState = null;
        lateState.Mobile = null;
    }

    [Fact]
    public void ClearRequestBroadcastsAndRemovesLateVisibilityState()
    {
        Request(Lie(_bed));
        Assert.True(Contains(_observerState, Set()));
        Request(BedWire.ClearMessage(true));
        Assert.True(Contains(_observerState, BedWire.ClearMessage(false, (uint)_actor.Serial)));
        using var lateState = PacketTestUtilities.CreateTestNetState();
        var late = Client(lateState, 502, 500);
        lateState.SendMobileIncoming(late, _actor);
        Assert.False(Contains(lateState, Set()));
        late.NetState = null;
        lateState.Mobile = null;
    }

    [Theory]
    [InlineData(BedGraphic)]
    [InlineData(0x0A66)]
    [InlineData(0x0A68)]
    [InlineData(0x0A69)]
    [InlineData(0x0A6A)]
    [InlineData(0x0A6B)]
    [InlineData(0x0A7B)]
    public void StaticBedRequestBroadcastsAndSynchronizesLateVisibility(ushort graphic)
    {
        using var terrain = TestTerrain.Scope();
        TestTerrain.AddStatic(_actor.X, _actor.Y, graphic, (sbyte)_actor.Z);
        var request = BedWire.LieMessage(true, 0, 0, graphic, (ushort)_actor.X, (ushort)_actor.Y,
            (sbyte)_actor.Z, 0, 0);
        var expected = BedWire.LieMessage(false, (uint)_actor.Serial, 0, graphic, (ushort)_actor.X,
            (ushort)_actor.Y, (sbyte)_actor.Z, 0, 0);
        Request(request);
        Assert.True(Contains(_observerState, expected));
        using var lateState = PacketTestUtilities.CreateTestNetState();
        var late = Client(lateState, 502, 500);
        lateState.SendMobileIncoming(late, _actor);
        Assert.True(Contains(lateState, expected));
        late.NetState = null;
        lateState.Mobile = null;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeathOrMountingInvalidatesPoseOnLateVisibility(bool mounted)
    {
        Request(Lie(_bed));
        Assert.True(Contains(_observerState, Set()));
        if (mounted)
        {
            var mount = _world.TrackItem(new VirtualMountItem(_actor));
            _actor.AddItem(mount);
            Assert.True(_actor.Mounted);
        }
        else
        {
            _actor.Body = 0x192;
            Assert.False(_actor.Alive);
        }

        using var lateState = PacketTestUtilities.CreateTestNetState();
        var late = Client(lateState, 502, 500);
        lateState.SendMobileIncoming(late, _actor);
        Assert.False(Contains(lateState, Set()));
        Assert.True(Contains(_observerState, BedWire.ClearMessage(false, (uint)_actor.Serial)));
        late.NetState = null;
        lateState.Mobile = null;
    }

    [Fact]
    public void InvalidTargetAndOutOfReachAreRejected()
    {
        var wrongGraphic = Lie(_bed);
        wrongGraphic[12] = 0;
        Request(wrongGraphic);
        Assert.False(Contains(_observerState, Set()));
        Assert.True(Contains(_actorState, BedWire.ClearMessage(false, (uint)_actor.Serial)));

        _bed.MoveToWorld(new Point3D(_actor.X + 3, _actor.Y, _actor.Z), _actor.Map);
        Request(Lie(_bed));
        Assert.False(Contains(_observerState, Set()));
    }

    [Fact]
    public void BlockedLineOfSightIsRejected()
    {
        const int wallGraphic = 1;
        var original = TileData.ItemTable[wallGraphic];
        try
        {
            TileData.ItemTable[wallGraphic] = new ItemData("wall", TileFlag.NoShoot | TileFlag.Wall, 255, 0, 0, 0, 0, 20);
            _bed.MoveToWorld(new Point3D(_actor.X + 1, _actor.Y + 1, _actor.Z), _actor.Map);
            var wall = _world.TrackItem(new Item(wallGraphic));
            wall.MoveToWorld(_actor.Location, _actor.Map);
            Assert.False(_actor.InLOS(_bed.Location));
            Request(Lie(_bed));
            Assert.False(Contains(_observerState, Set()));
            Assert.True(Contains(_actorState, BedWire.ClearMessage(false, (uint)_actor.Serial)));
        }
        finally
        {
            TileData.ItemTable[wallGraphic] = original;
        }
    }

    [Fact]
    public void AcceptedFineMovementClearsPoseForObservers()
    {
        Request(Lie(_bed));
        Assert.True(Contains(_observerState, Set()));
        _actor.Direction = Direction.East;
        Assert.True(_actor.MoveFine(Direction.East, 4, Mobile.FineStepDefault));
        Assert.True(Contains(_observerState, BedWire.ClearMessage(false, (uint)_actor.Serial)));
    }

    [Fact]
    public void InvalidatedBedIsClearedWhenMobileBecomesVisible()
    {
        Request(Lie(_bed));
        Assert.True(Contains(_observerState, Set()));
        _bed.Delete();
        using var lateState = PacketTestUtilities.CreateTestNetState();
        var late = Client(lateState, 502, 500);
        lateState.SendMobileIncoming(late, _actor);
        Assert.False(Contains(lateState, Set()));
        Assert.True(Contains(_observerState, BedWire.ClearMessage(false, (uint)_actor.Serial)));
        late.NetState = null;
        lateState.Mobile = null;
    }

    public void Dispose()
    {
        Request(BedWire.ClearMessage(true));
        _actor.NetState = null;
        _observer.NetState = null;
        _actorState.Mobile = null;
        _observerState.Mobile = null;
        _actorState.Dispose();
        _observerState.Dispose();
        _world.Dispose();
    }
}
