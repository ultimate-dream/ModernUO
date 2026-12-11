// SPDX-License-Identifier: BSD-2-Clause

namespace Uohd.Movement
{
    public static class MovementPolicyWire
    {
        public const byte PacketId = 0xBF;
        public const byte PacketLength = 6;
        public const byte FramingCommand = 0x85;
        public const byte FramingVersion = 1;
        public const byte PolicyCommand = 0x86;
        public const int TileUnits = 22;
        public const int FacingCount = 16;
        private const byte SubTileFlag = 1;

        public static byte Encode(bool enabled) => enabled ? SubTileFlag : (byte)0;

        public static bool AllowsSubTileMovement(byte flags) => (flags & SubTileFlag) != 0;

        public static bool AllowsStep(bool enabled, int step, int facing) =>
            step >= 1 && step <= TileUnits && facing >= 0 && facing < FacingCount &&
            (enabled || step == TileUnits && (facing & 1) == 0);
    }
}
