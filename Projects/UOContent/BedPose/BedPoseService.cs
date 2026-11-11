using System;
using System.Buffers;
using System.Collections.Generic;
using Server.Network;
using Server.Collections;
using Uohd.BedPose;

namespace Server.BedPose;

public static class BedPoseService
{
    private sealed class Pose
    {
        public Mobile Mobile;
        public Map Map;
        public int X, Y, Z, SubX, SubY;
        public uint Item;
        public ushort Graphic, BedX, BedY;
        public sbyte BedZ, BedSubX, BedSubY;
    }

    private static readonly Dictionary<Mobile, Pose> _poses = new();
    private static TimerExecutionToken _timer;

    public static unsafe void Configure()
    {
        IncomingExtendedCommandPackets.RegisterExtended(BedWire.Subcommand, true, &Receive);
        OutgoingMobilePackets.BedPoseVisible += SendVisible;
        Mobile.FineMoved += Clear;
    }

    public static void Initialize() => Timer.StartTimer(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100), Tick, out _timer);

    private static void Receive(NetState state, SpanReader reader)
    {
        Mobile mobile = state.Mobile;
        if (mobile == null || reader.Remaining < 2 || reader.ReadByte() != BedWire.Version) { return; }
        byte op = reader.ReadByte();
        if (op == BedWire.ClearRequest && reader.Remaining == 0) { Clear(mobile); return; }
        if (op != BedWire.LieRequest || reader.Remaining != 13) { return; }
        uint item = reader.ReadUInt32();
        ushort graphic = reader.ReadUInt16(), x = reader.ReadUInt16(), y = reader.ReadUInt16();
        sbyte z = unchecked((sbyte)reader.ReadByte()), subX = unchecked((sbyte)reader.ReadByte()), subY = unchecked((sbyte)reader.ReadByte());
        var pose = new Pose { Mobile = mobile, Map = mobile.Map, X = mobile.X, Y = mobile.Y, Z = mobile.Z,
            SubX = mobile.SubX, SubY = mobile.SubY, Item = item, Graphic = graphic, BedX = x, BedY = y,
            BedZ = z, BedSubX = subX, BedSubY = subY };
        if (!Valid(pose))
        {
            Clear(mobile);
            state.Send(BedWire.ClearMessage(false, (uint)mobile.Serial));
            return;
        }
        _poses[mobile] = pose;
        Broadcast(pose, false);
    }

    private static bool Valid(Pose p)
    {
        Mobile m = p.Mobile;
        if (m.Deleted || !m.Player || !m.Alive || !m.Body.IsHuman || m.Mounted || m.Flying || m.NetState == null ||
            !m.NetState.Running || m.Map == null || m.Map == Map.Internal || m.Map != p.Map ||
            m.X != p.X || m.Y != p.Y || m.Z != p.Z || m.SubX != p.SubX || m.SubY != p.SubY ||
            !BedDefinition.TryGetAxis(p.Graphic, out _) || p.BedX >= p.Map.Width || p.BedY >= p.Map.Height ||
            !BedDefinition.InReach(m.X, m.Y, m.Z, m.SubX, m.SubY, p.BedX, p.BedY, p.BedZ, p.BedSubX, p.BedSubY)) { return false; }
        if (p.Item != 0)
        {
            var item = World.FindItem((Serial)p.Item);
            return item != null && !item.Deleted && item.Parent == null && item.Map == p.Map && m.CanSee(item) &&
                m.InLOS(item) && item.ItemID == p.Graphic && item.X == p.BedX && item.Y == p.BedY && item.Z == p.BedZ &&
                item.SubX == p.BedSubX && item.SubY == p.BedSubY;
        }
        if (p.BedSubX != 0 || p.BedSubY != 0 || !m.InLOS(new Point3D(p.BedX, p.BedY, p.BedZ + 1))) { return false; }
        foreach (var tile in p.Map.Tiles.GetStaticAndMultiTiles(p.BedX, p.BedY))
        {
            if (tile.ID == p.Graphic && tile.Z == p.BedZ) { return true; }
        }
        return false;
    }

    private static byte[] Packet(Pose p) => BedWire.LieMessage(false, (uint)p.Mobile.Serial, p.Item,
        p.Graphic, p.BedX, p.BedY, p.BedZ, p.BedSubX, p.BedSubY);

    private static void Broadcast(Pose p, bool clear)
    {
        byte[] packet = clear ? BedWire.ClearMessage(false, (uint)p.Mobile.Serial) : Packet(p);
        foreach (var state in p.Map.GetClientsInRange(new Point3D(p.X, p.Y, p.Z), 18))
        {
            if (state.Mobile != null && (clear || state.Mobile.CanSee(p.Mobile))) { state.Send(packet); }
        }
    }

    private static void Clear(Mobile mobile)
    {
        if (_poses.Remove(mobile, out var pose)) { Broadcast(pose, true); }
    }

    private static void SendVisible(NetState state, Mobile mobile)
    {
        if (_poses.TryGetValue(mobile, out var pose))
        {
            if (Valid(pose)) { state.Send(Packet(pose)); }
            else { Clear(mobile); }
        }
    }

    private static void Tick()
    {
        if (_poses.Count == 0) { return; }
        using var invalid = PooledRefList<Mobile>.Create();
        foreach (var pair in _poses) { if (!Valid(pair.Value)) { invalid.Add(pair.Key); } }
        foreach (var mobile in invalid) { Clear(mobile); }
    }
}
