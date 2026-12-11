// SPDX-License-Identifier: BSD-2-Clause
using System;
using System.Buffers.Binary;

namespace Uohd.Celestial
{
    /// <summary>A running offset or a held minute, before local facet and longitude offsets.</summary>
    public readonly record struct WorldClock(bool Held, int Minutes)
    {
        public const int MinutesPerDay = 1440;
        private static readonly DateTime Epoch = new(1997, 9, 1, 0, 0, 0, DateTimeKind.Utc);

        public static double BaseMinutes(DateTime utc) => (utc - Epoch).TotalSeconds / 5;
        private static int LocalOffset(int facet, int x) => Math.Max(0, facet) * 320 + x / 16;

        public double LocalMinutes(DateTime utc, int facet, int x) =>
            (Held ? Minutes : BaseMinutes(utc) + Minutes) + LocalOffset(facet, x);

        public static int MinuteOfDay(int minutes) => (minutes % MinutesPerDay + MinutesPerDay) % MinutesPerDay;

        public WorldClock SetLocalTime(DateTime utc, int facet, int x, int targetMinuteOfDay, bool hold)
        {
            int local = (int)Math.Floor(LocalMinutes(utc, facet, x));
            int targetBase = local - MinuteOfDay(local) + targetMinuteOfDay - LocalOffset(facet, x);
            return hold
                ? new WorldClock(true, targetBase)
                : new WorldClock(false, targetBase - (int)Math.Floor(BaseMinutes(utc)));
        }

        public WorldClock Resume(DateTime utc) =>
            Held ? new WorldClock(false, Minutes - (int)Math.Floor(BaseMinutes(utc))) : this;
    }

    // Server -> client extended command. Running mode carries a signed offset.
    // Held mode carries the absolute minute since the epoch at zero longitude.
    public static class WorldClockWire
    {
        public const ushort Subcommand = 0x0084;
        public const byte Version = 1;
        public const int PayloadLength = 6;

        public static byte[] Encode(WorldClock clock)
        {
            var packet = new byte[5 + PayloadLength];
            packet[0] = 0xBF;
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(1), (ushort)packet.Length);
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(3), Subcommand);
            packet[5] = Version;
            packet[6] = clock.Held ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(7), clock.Minutes);
            return packet;
        }

        public static bool TryDecode(byte version, byte mode, int minutes, out WorldClock clock)
        {
            clock = default;
            if (version != Version || mode > 1)
            {
                return false;
            }

            clock = new WorldClock(mode == 1, minutes);
            return true;
        }
    }
}
