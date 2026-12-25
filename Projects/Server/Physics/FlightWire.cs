// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.Movement;

namespace Uohd.Physics
{
    [Flags]
    public enum FlightKeys : byte
    {
        None = 0, Left = 1, Up = 2, Down = 4, Right = 8, Flap = 16, Land = 32
    }

    public readonly struct FlightFrame
    {
        public readonly JumpPoint Point;
        public readonly byte Facing, Speed;
        public readonly sbyte Roll, Pitch;
        public readonly bool Active, Flapping;

        // Ordinary movement and the client's tile list still use signed-byte Z.
        // Leave room for the mobile's head. Only the flight frame carries full altitude.
        public JumpPoint WorldPoint => Active && Point.Z > FlightWire.LegacyCeiling
            ? new JumpPoint(Point.X, Point.Y, FlightWire.LegacyCeiling) : Point;

        public FlightFrame(JumpPoint point, byte facing, byte speed, sbyte roll, sbyte pitch, bool active, bool flapping)
        {
            Point = point;
            Facing = facing;
            Speed = speed;
            Roll = roll;
            Pitch = pitch;
            Active = active;
            Flapping = flapping;
        }
    }

    public static class FlightWire
    {
        public const int TickMs = 100;
        public const int LegacyCeiling = 110;
        public const int Ceiling = 240;
        public const int MinimumGlideSpeed = 20; // tenths of a tile per second
        public const int BrakeStep = 20;
        public const byte Subcommand = 0x88;
        public const int PayloadLength = 19;
        public const string Takeoff = "fly";
        public const string HighTakeoff = "fly2";
        private const byte PolicyBit = 4;
        private const byte HighFlightBit = 8;
        private const byte Version = 1;
        private const byte HighVersion = 2;

        public static byte Policy(bool subTile, bool flight) =>
            (byte)(MovementPolicyWire.Encode(subTile) | (flight ? PolicyBit | HighFlightBit : 0));
        public static bool Enabled(byte flags) => (flags & PolicyBit) != 0;
        public static string TakeoffFor(byte flags) =>
            Enabled(flags) && (flags & HighFlightBit) != 0 ? HighTakeoff : Takeoff;
        public static bool IsTakeoff(string request) => request == Takeoff || request == HighTakeoff;

        // The stock mobtypes.txt CanFlying (0x08) bodies, plus player gargoyles.
        // Both endpoints use the effective body (including BodyMod) so a client
        // animation override cannot grant a form the ability to fly.
        public static bool HasWings(int body)
        {
            switch (body)
            {
                case 4: case 67: case 754: case 755: case 666: case 667: // gargoyles
                case 9: case 10: case 38: case 40: case 43: // daemons, balron, ice fiend
                case 5: case 6: case 30: case 73: case 831: case 832: // birds and harpies
                case 39: case 317: // mongbat and vampire bat
                case 12: case 49: case 59: case 60: case 61: case 62:
                case 102: case 104: case 106: case 718: case 758: case 826:
                case 1417: case 1418: case 1419: case 1420: case 1421: case 1422:
                    return true;
                default:
                    return false;
            }
        }

        public static string Control(FlightKeys keys) => "fly:" + ((byte)keys).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);

        public static bool TryControl(string command, out FlightKeys keys)
        {
            keys = FlightKeys.None;
            if (command == null || command.Length != 6 || !command.StartsWith("fly:", StringComparison.Ordinal) ||
                command[4] < '0' || command[4] > '9' || command[5] < '0' || command[5] > '9')
            {
                return false;
            }
            int value = (command[4] - '0') * 10 + command[5] - '0';
            if (value > (int)FlightKeys.Land)
            {
                return false;
            }
            keys = (FlightKeys)value;
            return true;
        }

        public static byte[] Encode(uint serial, FlightFrame frame)
        {
            var point = frame.Point;
            return new byte[]
            {
                0xBF, 0, 5 + PayloadLength, 0, Subcommand, point.Z > sbyte.MaxValue ? HighVersion : Version,
                (byte)(serial >> 24), (byte)(serial >> 16), (byte)(serial >> 8), (byte)serial,
                (byte)(point.X >> 24), (byte)(point.X >> 16), (byte)(point.X >> 8), (byte)point.X,
                (byte)(point.Y >> 24), (byte)(point.Y >> 16), (byte)(point.Y >> 8), (byte)point.Y,
                (byte)point.Z, frame.Facing, frame.Speed, (byte)frame.Roll, (byte)frame.Pitch,
                (byte)((frame.Active ? 1 : 0) | (frame.Flapping ? 2 : 0))
            };
        }

        private static int Read(byte[] p, int i) => p[i] << 24 | p[i + 1] << 16 | p[i + 2] << 8 | p[i + 3];

        public static bool TryDecode(byte[] p, out uint serial, out FlightFrame frame) =>
            TryDecode(p, 0, p?.Length ?? 0, out serial, out frame);

        public static bool TryDecode(byte[] p, int start, int length, out uint serial, out FlightFrame frame)
        {
            serial = 0;
            frame = default;
            if (p == null || length != PayloadLength || start < 0 || start > p.Length - length ||
                p[start + 14] >= 16 || p[start + 18] > 3 || p[start + 18] == 2)
            {
                return false;
            }
            int z = p[start + 13];
            if (p[start] == Version)
            {
                z = (sbyte)z;
            }
            else if (p[start] != HighVersion || z <= sbyte.MaxValue || z > Ceiling || p[start + 18] == 0)
            {
                return false;
            }
            var point = new JumpPoint(Read(p, start + 5), Read(p, start + 9), z);
            if ((uint)point.TileX > ushort.MaxValue || (uint)point.TileY > ushort.MaxValue)
            {
                return false;
            }
            serial = (uint)Read(p, start + 1);
            frame = new FlightFrame(point, p[start + 14], p[start + 15], (sbyte)p[start + 16], (sbyte)p[start + 17],
                (p[start + 18] & 1) != 0, (p[start + 18] & 2) != 0);
            return true;
        }
    }
}
