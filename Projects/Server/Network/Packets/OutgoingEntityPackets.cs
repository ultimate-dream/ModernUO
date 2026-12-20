/*************************************************************************
 * ModernUO                                                              *
 * Copyright 2019-2026 - ModernUO Development Team                       *
 * Email: hi@modernuo.com                                                *
 * File: OutgoingEntityPackets.cs                                        *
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
using Server.Items;
using Uohd.Movement;

namespace Server.Network;

public static class OutgoingEntityPackets
{
    public const int OPLPacketLength = 9;
    public const int RemoveEntityLength = 5;
    // 26-byte High Seas form plus the uohd tail: sub-tile position, model ID, fine facing.
    public const int MaxWorldEntityPacketLength = ClassicWire.WorldObjectExtendedLength;
    public const int BundledWorldEntityLength = ClassicWire.WorldObjectHighSeasLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void CreateOPLInfo(Span<byte> buffer, Item item) =>
        CreateOPLInfo(buffer, item.Serial, item.PropertyList.Hash);

    public static void CreateOPLInfo(Span<byte> buffer, Serial serial, int hash)
    {
        if (buffer[0] != 0)
        {
            return;
        }

        var writer = new SpanWriter(buffer);
        writer.Write((byte)0xDC); // Packet ID
        writer.Write(serial);
        writer.Write(hash);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SendOPLInfo(this NetState ns, IObjectPropertyListEntity obj) =>
        ns.SendOPLInfo(obj.Serial, obj.PropertyList.Hash);

    public static void SendOPLInfo(this NetState ns, Serial serial, int hash)
    {
        if (ns.CannotSendPackets())
        {
            return;
        }

        var buffer = stackalloc byte[OPLPacketLength].InitializePacket();
        CreateOPLInfo(buffer, serial, hash);

        ns.Send(buffer);
    }

    public static void CreateRemoveEntity(Span<byte> buffer, Serial serial)
    {
        if (buffer[0] != 0)
        {
            return;
        }

        var writer = new SpanWriter(buffer);
        writer.Write((byte)0x1D); // Packet ID
        writer.Write(serial);
    }

    public static void SendRemoveEntity(this NetState ns, Serial serial)
    {
        if (ns.CannotSendPackets())
        {
            return;
        }

        var buffer = stackalloc byte[RemoveEntityLength].InitializePacket();
        CreateRemoveEntity(buffer, serial);

        ns.Send(buffer);
    }

    /// <param name="uohdFields">
    ///     Append the uohd tail to the High Seas form. Only standalone 0xF3 packets carry it: the
    ///     client cannot size records bundled in 0xF7, so callers building 0xF7 pass false.
    /// </param>
    public static int CreateWorldEntity(Span<byte> buffer, IEntity entity, bool isHS, bool uohdFields = true)
    {
        var frame = new ClassicFraming(uohdFields, false, isHS, false, !uohdFields);
        int length = ClassicWire.PacketLength(ClassicWire.WorldObjectId, PacketDirection.ServerToClient, frame);
        if (buffer.Length < length) { throw new ArgumentException("World record buffer too small.", nameof(buffer)); }
        if (buffer[0] != 0) { return length; }

        var type = 0;
        var gfx = 0;
        var amount = 1;
        var hue = 0;
        byte light = 0;
        var flags = 0;

        if (entity is BaseMulti multi)
        {
            type = 2;
            gfx = multi.ItemID & (isHS ? 0xFFFF : 0x7FFF);
            hue = multi.Hue;
            amount = multi.Amount;
        }
        else if (entity is Item item)
        {
            // type = 3 if is damageable
            gfx = item.ItemID & (isHS ? 0xFFFF : 0x7FFF);
            hue = item.Hue;
            amount = item.Amount;
            light = (byte)item.Light;
            flags = item.GetPacketFlags();
        }
        else if (entity is Mobile mobile)
        {
            type = 1;
            gfx = mobile.Body;
            hue = mobile.Hue;
            flags = mobile.GetPacketFlags(true);
        }

        var (sx, sy, model, facing) = entity switch
        {
            Item i => (i.SubX, i.SubY, i.ModelID, i.FineFacing),
            Mobile m => (m.SubX, m.SubY, (ushort)0, (byte)m.FineFacing),
            _ => (0, 0, (ushort)0, Item.FineFacingNone)
        };
        var value = new WorldObjectFields((byte)type, entity.Serial.Value, (ushort)gfx, 0,
            (ushort)amount, (ushort)amount, (ushort)(entity.X & 0x7FFF), (ushort)(entity.Y & 0x3FFF),
            (sbyte)entity.Z, light, (ushort)hue, (byte)flags, 0, (sbyte)sx, (sbyte)sy, model, facing);
        return ClassicPacketAdapter.Write(buffer, ClassicWire.WorldObjectId, frame, value, ClassicWire.TryWriteWorldObject);
    }
}
