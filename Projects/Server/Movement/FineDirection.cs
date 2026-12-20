// SPDX-License-Identifier: BSD-2-Clause
// Canonical 16-way ("fine") headings shared by ClassicUO, ServUO, ModernUO and GUO.
// Pure C# 7.3, no dependencies (PROTOCOL.md sections 2 and 3).

namespace Uohd.Movement
{
    /// <summary>A delta on the fine grid, in fine units (+X east, +Y south).</summary>
    public readonly struct FineDelta
    {
        public readonly int X, Y;

        public FineDelta(int x, int y)
        {
            X = x;
            Y = y;
        }
    }

    /// <summary>
    ///     16-way facings: 0..15 clockwise from north (map -Y, screen up-right). Even values are
    ///     the 8 legacy directions times two; an odd value sits between two legacy directions and
    ///     maps to the counter-clockwise one.
    /// </summary>
    public static class FineDirection
    {
        public const int Count = 16;
        public const byte None = 0xFF;

        // Unit deltas of the 8 legacy directions: North, Right, East, Down, South, Left, West, Up.
        private static readonly sbyte[] UnitX = { 0, 1, 1, 1, 0, -1, -1, -1 };
        private static readonly sbyte[] UnitY = { -1, -1, 0, 1, 1, 1, 0, -1 };

        /// <summary>The even fine facing of a legacy direction; the running bit (0x80) is ignored.</summary>
        public static byte FromLegacy(int direction)
        {
            return (byte)((direction & 7) << 1);
        }

        /// <summary>The legacy direction of a fine facing: odd facings take the counter-clockwise neighbour.</summary>
        public static byte ToLegacy(int facing)
        {
            return (byte)((facing & 15) >> 1);
        }

        /// <summary>
        ///     A stored fine facing counts only while valid and in agreement with the legacy direction;
        ///     otherwise (None, out of range, or changed by code unaware of fine facings) the legacy
        ///     direction's even facing.
        /// </summary>
        public static byte Resolve(int facing, int legacy)
        {
            int dir = legacy & 7;
            return facing >= 0 && facing < Count && (facing >> 1) == dir ? (byte)facing : (byte)(dir << 1);
        }

        /// <summary>
        ///     Fine delta of a step of <paramref name="distance" /> units in <paramref name="facing" />.
        ///     Even facings move the full distance along both axes of their legacy direction; odd ones
        ///     average their two neighbours, multiplying before the truncating division:
        ///     <c>(a + b) * distance / 2</c>. Must match Mobile.GetFineStepDelta bit for bit.
        /// </summary>
        public static FineDelta GetDelta(int facing, int distance)
        {
            int f = facing & 15;
            int a = f >> 1;
            if ((f & 1) == 0)
            {
                return new FineDelta(UnitX[a] * distance, UnitY[a] * distance);
            }

            int b = (a + 1) & 7;
            return new FineDelta((UnitX[a] + UnitX[b]) * distance / 2, (UnitY[a] + UnitY[b]) * distance / 2);
        }

        /// <summary>
        ///     The legacy direction of a tile change, from the tile axes a step actually crossed
        ///     (signs only). None when no tile was crossed.
        /// </summary>
        public static byte CrossingDirection(int tileDX, int tileDY)
        {
            if (tileDX > 0)
            {
                return tileDY < 0 ? (byte)1 : tileDY > 0 ? (byte)3 : (byte)2;
            }

            if (tileDX < 0)
            {
                return tileDY < 0 ? (byte)7 : tileDY > 0 ? (byte)5 : (byte)6;
            }

            return tileDY < 0 ? (byte)0 : tileDY > 0 ? (byte)4 : None;
        }
    }
}
