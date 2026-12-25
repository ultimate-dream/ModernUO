/*************************************************************************
 * ModernUO                                                              *
 * Copyright 2019-2026 - ModernUO Development Team                       *
 * Email: hi@modernuo.com                                                *
 * File: OutgoingMovementPackets.cs                                      *
 *                                                                       *
 * This program is free software: you can redistribute it and/or modify  *
 * it under the terms of the GNU General Public License as published by  *
 * the Free Software Foundation, either version 3 of the License, or     *
 * (at your option) any later version.                                   *
 *                                                                       *
 * You should have received a copy of the GNU General Public License     *
 * along with this program.  If not, see <http://www.gnu.org/licenses/>. *
 *************************************************************************/

using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using Uohd.Movement;

namespace Server.Network;

public enum SpeedControlSetting
{
    Disable,
    Mount,
    Walk
}

public static class OutgoingMovementPackets
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SendSpeedControl(this NetState ns, SpeedControlSetting speedControl) =>
        ns?.Send(stackalloc byte[] { 0xBF, 0x00, 0x6, 0x00, 0x26, (byte)speedControl });

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SendMovePlayer(this NetState ns, Direction d) => ns?.Send(stackalloc byte[] { 0x97, (byte)d });

    // uohd: 5 bytes, adding the server's sub-position after the step (see PROTOCOL.md), so the
    // client corrects any drift in its prediction.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SendUohdMovementOffer(this NetState ns, bool subTileEnabled, bool flightEnabled = false)
    {
        ns.Send(stackalloc byte[]
        {
            MovementPolicyWire.PacketId, 0, MovementPolicyWire.PacketLength, 0,
            MovementPolicyWire.FramingCommand, MovementPolicyWire.FramingVersion
        });
        ns.Send(stackalloc byte[]
        {
            MovementPolicyWire.PacketId, 0, MovementPolicyWire.PacketLength, 0,
            MovementPolicyWire.PolicyCommand, Uohd.Physics.FlightWire.Policy(subTileEnabled, flightEnabled)
        });
    }

    public static void SendMovementAck(this NetState ns, int seq, Mobile m)
    {
        if (ns.CannotSendPackets()) { return; }
        Span<byte> bytes = stackalloc byte[ClassicWire.MoveAckExtendedLength];
        var value = new MoveAckFields((byte)seq, (byte)Notoriety.Compute(m, m), (sbyte)m.SubX, (sbyte)m.SubY);
        ClassicPacketAdapter.Write(bytes, ClassicWire.MoveAckId, ClassicPacketAdapter.Extended, value,
            ClassicWire.TryWriteMoveAck);
        ns.Send(bytes);
    }

    public static void SendMovementRej(this NetState ns, int seq, Mobile m)
    {
        if (ns.CannotSendPackets()) { return; }
        Span<byte> bytes = stackalloc byte[ClassicWire.MoveRejectExtendedLength];
        var value = new MoveRejectFields((byte)seq, (ushort)m.X, (ushort)m.Y, (byte)m.Direction,
            (sbyte)m.Z, (sbyte)m.SubX, (sbyte)m.SubY, (byte)m.FineFacing);
        ClassicPacketAdapter.Write(bytes, ClassicWire.MoveRejectId, ClassicPacketAdapter.Extended, value,
            ClassicWire.TryWriteMoveReject);
        ns.Send(bytes);
    }

    public static void SendTimeSyncResponse(this NetState ns)
    {
        if (ns.CannotSendPackets())
        {
            return;
        }

        var writer = new SpanWriter(stackalloc byte[25]);
        writer.Write((byte)0xF2); // Packet ID

        writer.Write(Core.TickCount); // ??
        writer.Write(Core.TickCount); // ??
        writer.Write(Core.TickCount); // ??

        ns.Send(writer.Span);
    }
}
