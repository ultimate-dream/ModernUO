using System;
using System.Buffers;
using Uohd.Physics;

namespace Server.Network;

public static class OutgoingBodyPackets
{
    /// <summary>
    ///     uohd 0xFE: authoritative state of a physics body, for the client's matching simulation.
    ///     serial, then X, Y, Z, VX, VY, VZ as int32 Q16 tiles (per tick for velocities), flags
    ///     (1 = grounded, 2 = asleep, 4 = upright), shape (BodyShape), yaw (uint16 binary angle) and
    ///     yaw rate (int16 per tick). Big-endian.
    /// </summary>
    public const int BodyStatePacketLength = 35;

    public static void CreateBodyState(Span<byte> buffer, Serial serial, in BodyState s)
    {
        var writer = new SpanWriter(buffer);
        writer.Write((byte)0xFE); // Packet ID
        writer.Write(serial);
        writer.Write((int)s.X);
        writer.Write((int)s.Y);
        writer.Write((int)s.Z);
        writer.Write((int)s.VX);
        writer.Write((int)s.VY);
        writer.Write((int)s.VZ);
        writer.Write((byte)((s.Grounded ? 1 : 0) | (s.Asleep ? 2 : 0) | (s.Upright ? 4 : 0)));
        writer.Write((byte)s.Shape);
        writer.Write((ushort)s.Yaw);
        writer.Write((short)Math.Clamp(s.YawRate, short.MinValue, short.MaxValue));
    }

    public static void SendBodyState(this NetState ns, Serial serial, in BodyState s)
    {
        if (ns.CannotSendPackets())
        {
            return;
        }

        Span<byte> buffer = stackalloc byte[BodyStatePacketLength];
        CreateBodyState(buffer, serial, s);
        ns.Send(buffer);
    }
}
