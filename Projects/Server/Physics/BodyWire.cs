// SPDX-License-Identifier: BSD-2-Clause
using System;

namespace Uohd.Physics
{
    // Authoritative snapshots retain the original 0xFE layout. The graphic
    // and hue pair also identifies gifts at rest, outside the simulation.
    public static class BodyWire
    {
        public const int Length = 35;
        public const byte PacketId = 0xFE;

        public static BodyShape ShapeFor(int graphic, int hue)
        {
            if (graphic == 0x46A2 && hue == 0x21) return BodyShape.GiftCube;
            if (graphic == 0x46A5 && hue == 0x48F) return BodyShape.GiftLong;
            if (graphic == 0x46A6 && hue == 0x53) return BodyShape.GiftTall;
            return BodyShape.Sphere;
        }

        public static byte[] Encode(uint serial, BodyState state)
        {
            var packet = new byte[Length];
            packet[0] = PacketId;
            int offset = 1;
            FireworkWire.Put(packet, ref offset, serial);
            FireworkWire.PutBody(packet, ref offset, state);
            packet[29] = (byte)((state.Grounded ? 1 : 0) | (state.Asleep ? 2 : 0) | (state.Upright ? 4 : 0));
            packet[30] = (byte)state.Shape;
            int spin = Math.Max(short.MinValue, Math.Min(short.MaxValue, state.YawRate));
            packet[31] = (byte)(state.Yaw >> 8);
            packet[32] = (byte)state.Yaw;
            packet[33] = (byte)(spin >> 8);
            packet[34] = (byte)spin;
            return packet;
        }

        public static bool TryDecode(byte[] packet, out uint serial, out BodyState state) =>
            TryDecode(packet, 0, packet?.Length ?? 0, out serial, out state);

        public static bool TryDecode(byte[] packet, int start, int length, out uint serial, out BodyState state)
        {
            serial = 0;
            state = default;
            if (packet == null || length != Length || start < 0 || start > packet.Length - length || packet[start] != PacketId)
            {
                return false;
            }

            byte flags = packet[start + 29];
            var shape = (BodyShape)packet[start + 30];
            if (flags > 7 || shape > BodyShape.GiftTall || shape > BodyShape.Barrel && shape < BodyShape.GiftCube)
            {
                return false;
            }
            int offset = start + 1;
            serial = FireworkWire.Get(packet, ref offset);
            state = FireworkWire.GetBody(packet, ref offset, shape);
            state.Grounded = (flags & 1) != 0;
            state.Asleep = (flags & 2) != 0;
            state.Upright = (flags & 4) != 0;
            state.Yaw = packet[start + 31] << 8 | packet[start + 32];
            state.YawRate = unchecked((short)(packet[start + 33] << 8 | packet[start + 34]));
            return true;
        }
    }
}
