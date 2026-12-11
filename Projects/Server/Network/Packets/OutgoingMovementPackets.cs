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
    public static void SendUohdMovementOffer(this NetState ns, bool subTileEnabled)
    {
        ns.Send(stackalloc byte[]
        {
            MovementPolicyWire.PacketId, 0, MovementPolicyWire.PacketLength, 0,
            MovementPolicyWire.FramingCommand, MovementPolicyWire.FramingVersion
        });
        ns.Send(stackalloc byte[]
        {
            MovementPolicyWire.PacketId, 0, MovementPolicyWire.PacketLength, 0,
            MovementPolicyWire.PolicyCommand, MovementPolicyWire.Encode(subTileEnabled)
        });
    }

    public static void SendMovementAck(this NetState ns, int seq, Mobile m) =>
        ns?.Send(stackalloc byte[] { 0x22, (byte)seq, (byte)Notoriety.Compute(m, m), (byte)(sbyte)m.SubX, (byte)(sbyte)m.SubY });

    public static void SendMovementRej(this NetState ns, int seq, Mobile m)
    {
        if (ns.CannotSendPackets())
        {
            return;
        }

        // Standard 8 bytes plus the uohd signed sub-position (two sbytes) and 16-way facing.
        var writer = new SpanWriter(stackalloc byte[11]);
        writer.Write((byte)0x21); // Packet ID
        writer.Write((byte)seq);
        writer.Write((short)m.X);
        writer.Write((short)m.Y);
        writer.Write((byte)m.Direction);
        writer.Write((sbyte)m.Z);
        writer.Write((sbyte)m.SubX);
        writer.Write((sbyte)m.SubY);
        writer.Write((byte)m.FineFacing);

        ns.Send(writer.Span);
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
