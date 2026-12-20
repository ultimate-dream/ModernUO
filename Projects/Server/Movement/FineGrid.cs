// SPDX-License-Identifier: BSD-2-Clause
// Canonical sub-tile grid shared by ClassicUO, ServUO, ModernUO and GUO.
// Pure C# 7.3, no dependencies (PROTOCOL.md sections 1 and 3).
using System;

namespace Uohd.Movement
{
    /// <summary>A movement request: 16-way facing and distance in fine units.</summary>
    public readonly struct FineMove
    {
        public readonly byte Facing, Distance;

        public FineMove(byte facing, byte distance)
        {
            Facing = facing;
            Distance = distance;
        }
    }

    /// <summary>
    ///     A step applied to a sub-position: its fine delta, the tiles it crossed on each axis and
    ///     the canonical sub-position (-11..10) on the tile it ends on.
    /// </summary>
    public readonly struct FineStepResult
    {
        public readonly int DeltaX, DeltaY, TileDX, TileDY;
        public readonly sbyte SubX, SubY;

        public FineStepResult(int deltaX, int deltaY, int tileDX, int tileDY, sbyte subX, sbyte subY)
        {
            DeltaX = deltaX;
            DeltaY = deltaY;
            TileDX = tileDX;
            TileDY = tileDY;
            SubX = subX;
            SubY = subY;
        }
    }

    public static class FineGrid
    {
        public const int UnitsPerTile = 22;
        public const int MinSub = -UnitsPerTile / 2;
        public const int MaxSub = UnitsPerTile / 2 - 1;
        public const sbyte Center = 0;
        // Steps are even so an odd heading's half step on its minor axis is whole.
        public const byte DefaultStep = 6;
        public const byte PreciseStep = 2;
        public const byte HalfTile = UnitsPerTile / 2;

        /// <summary>
        ///     Splits an absolute fine coordinate (<c>tile * 22 + sub</c>) into its tile and canonical
        ///     sub-position: <c>tile = floor((abs + 11) / 22)</c>. +11 belongs to the next tile as -11.
        /// </summary>
        public static void Split(int absolute, out int tile, out int sub)
        {
            SplitLong(absolute, out tile, out sub);
        }

        private static void SplitLong(long absolute, out int tile, out int sub)
        {
            long shifted = absolute - MinSub;
            long t = shifted >= 0 ? shifted / UnitsPerTile : -((-shifted + UnitsPerTile - 1) / UnitsPerTile);
            tile = (int)t;
            sub = (int)(absolute - t * UnitsPerTile);
        }

        /// <summary>Moves one axis of a sub-position by <paramref name="delta" />; returns the new canonical sub-position.</summary>
        public static sbyte AdvanceAxis(int sub, int delta, out int tileDelta)
        {
            int next;
            SplitLong((long)sub + delta, out tileDelta, out next);
            return (sbyte)next;
        }

        /// <summary>Applies a step of <paramref name="distance" /> units in <paramref name="facing" /> to a sub-position.</summary>
        public static FineStepResult Advance(sbyte subX, sbyte subY, byte facing, int distance)
        {
            FineDelta d = FineDirection.GetDelta(facing, distance);
            int tileDX, tileDY;
            sbyte x = AdvanceAxis(subX, d.X, out tileDX);
            sbyte y = AdvanceAxis(subY, d.Y, out tileDY);
            return new FineStepResult(d.X, d.Y, tileDX, tileDY, x, y);
        }

        /// <summary>
        ///     Converts a sub-position of the retired 16-cell grid (saved items):
        ///     <c>clamp(round((v - 8) * 22 / 16), -11, +10)</c>, rounding midpoints to even.
        /// </summary>
        public static int FromLegacySub16(int value)
        {
            int rounded = (int)Math.Round((value - 8) * UnitsPerTile / 16.0, MidpointRounding.ToEven);
            if (rounded < MinSub)
            {
                return MinSub;
            }

            return rounded > MaxSub ? MaxSub : rounded;
        }

        /// <summary>
        ///     The classic (8-way, tile-to-tile) step in legacy heading <paramref name="legacyFine" />
        ///     (an even facing) from sub-position (<paramref name="subX" />, <paramref name="subY" />).
        ///     From a tile centre it is a whole tile. Off centre it is a step landing exactly on a tile
        ///     centre ahead, or else the first of two that do, the second as straight and long as
        ///     possible so the first is the correction; ties keep the first candidate in heading,
        ///     distance order. From anywhere on a tile the player is back on a centre within two steps.
        /// </summary>
        public static FineMove ClassicStep(byte legacyFine, sbyte subX, sbyte subY)
        {
            if (subX == 0 && subY == 0)
            {
                return new FineMove(legacyFine, UnitsPerTile);
            }

            FineDelta unit = FineDirection.GetDelta(legacyFine, 1);
            byte fine = legacyFine, step = UnitsPerTile;
            int b0 = int.MaxValue, b1 = 0, b2 = 0, b3 = 0, b4 = 0;

            // A one-step arrival always outranks two steps, so they are searched first; the
            // second pass runs only when no centre ahead is a single legal step away.
            for (int i = -1; i <= 1; i++)
            {
                for (int j = -1; j <= 1; j++)
                {
                    int tx = i * UnitsPerTile - subX, ty = j * UnitsPerTile - subY;
                    if (tx * unit.X + ty * unit.Y <= 0)
                    {
                        continue;
                    }

                    int start, end;
                    StepTable.Range(tx, ty, out start, out end);
                    for (int k = start; k < end; k++)
                    {
                        int m = StepTable.ByDelta[k];
                        byte d = StepTable.Facing[m], s = StepTable.Distance[m];
                        Consider(0, Turn(legacyFine, d), -s, 0, 0, d, s,
                            ref b0, ref b1, ref b2, ref b3, ref b4, ref fine, ref step);
                    }
                }
            }

            if (b0 == 0)
            {
                return new FineMove(fine, step);
            }

            for (int i = -1; i <= 1; i++)
            {
                for (int j = -1; j <= 1; j++)
                {
                    int tx = i * UnitsPerTile - subX, ty = j * UnitsPerTile - subY;
                    if (tx * unit.X + ty * unit.Y <= 0)
                    {
                        continue;
                    }

                    for (int m2 = 0; m2 < StepTable.MoveCount; m2++)
                    {
                        int start, end;
                        StepTable.Range(tx - StepTable.DeltaX[m2], ty - StepTable.DeltaY[m2], out start, out end);
                        if (start == end)
                        {
                            continue;
                        }

                        int turn2 = Turn(legacyFine, StepTable.Facing[m2]), s2 = StepTable.Distance[m2];
                        for (int k = start; k < end; k++)
                        {
                            int m = StepTable.ByDelta[k];
                            byte d = StepTable.Facing[m], s = StepTable.Distance[m];
                            Consider(1, turn2, -s2, Turn(legacyFine, d), -s, d, s,
                                ref b0, ref b1, ref b2, ref b3, ref b4, ref fine, ref step);
                        }
                    }
                }
            }

            return new FineMove(fine, step);
        }

        private static void Consider(int k0, int k1, int k2, int k3, int k4, byte d, byte s,
            ref int b0, ref int b1, ref int b2, ref int b3, ref int b4, ref byte fine, ref byte step)
        {
            // Lexicographic tuple comparison; strictly less keeps the first of equal candidates.
            int c = k0 != b0 ? k0.CompareTo(b0) : k1 != b1 ? k1.CompareTo(b1) : k2 != b2 ? k2.CompareTo(b2) :
                k3 != b3 ? k3.CompareTo(b3) : k4.CompareTo(b4);
            if (c >= 0)
            {
                return;
            }

            b0 = k0;
            b1 = k1;
            b2 = k2;
            b3 = k3;
            b4 = k4;
            fine = d;
            step = s;
        }

        private static int Turn(byte from, byte to)
        {
            int k = (to - from) & 15;
            return Math.Min(k, 16 - k);
        }

        // Every legal step (16 headings x 1..22 units, heading-major) and the steps grouped by
        // delta, each group keeping that order. Built once; read-only afterwards.
        private static class StepTable
        {
            public const int MoveCount = FineDirection.Count * UnitsPerTile;
            private const int Span = 2 * UnitsPerTile + 1;

            public static readonly byte[] Facing = new byte[MoveCount];
            public static readonly byte[] Distance = new byte[MoveCount];
            public static readonly int[] DeltaX = new int[MoveCount];
            public static readonly int[] DeltaY = new int[MoveCount];
            public static readonly short[] ByDelta = new short[MoveCount];
            private static readonly short[] CellStart = new short[Span * Span + 1];

            static StepTable()
            {
                int[] counts = new int[Span * Span];
                for (int d = 0, m = 0; d < FineDirection.Count; d++)
                {
                    for (int s = 1; s <= UnitsPerTile; s++, m++)
                    {
                        FineDelta delta = FineDirection.GetDelta(d, s);
                        Facing[m] = (byte)d;
                        Distance[m] = (byte)s;
                        DeltaX[m] = delta.X;
                        DeltaY[m] = delta.Y;
                        counts[Cell(delta.X, delta.Y)]++;
                    }
                }

                for (int c = 0; c < counts.Length; c++)
                {
                    CellStart[c + 1] = (short)(CellStart[c] + counts[c]);
                }

                int[] fill = new int[Span * Span];
                for (int m = 0; m < MoveCount; m++)
                {
                    int c = Cell(DeltaX[m], DeltaY[m]);
                    ByDelta[CellStart[c] + fill[c]++] = (short)m;
                }
            }

            private static int Cell(int dx, int dy)
            {
                return (dx + UnitsPerTile) * Span + dy + UnitsPerTile;
            }

            public static void Range(int dx, int dy, out int start, out int end)
            {
                if (dx < -UnitsPerTile || dx > UnitsPerTile || dy < -UnitsPerTile || dy > UnitsPerTile)
                {
                    start = end = 0;
                    return;
                }

                int c = Cell(dx, dy);
                start = CellStart[c];
                end = CellStart[c + 1];
            }
        }
    }
}
