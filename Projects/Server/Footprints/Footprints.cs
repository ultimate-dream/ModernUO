// uohd sub-tile footprints. CANONICAL COPY: shared/footprints/Footprints.cs in the uohd workspace.
// `task shared:sync` copies it (and footprints.txt) into the client and both servers; edit it here
// and re-sync, never one of the copies. C# 7.3 (ServUO's language version).
//
// Mobiles stand anywhere on a 16x16 grid of fine cells per tile. footprints.txt (generated from
// the art by scripts/footprints) lists, for impassable static items whose base doesn't cover the
// whole tile (walls, posts, trees, statues...), which cells they actually stand on. Movement asks
// Blocks() instead of treating every impassable item as filling its tile; items without a
// footprint still block everywhere, so behaviour only changes where the data says so.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Uohd.World
{
    public static class Footprints
    {
        public const int Cells = 16;

        // Clearance a body keeps from a footprint, in cells (a cell is 1/16 of a tile).
        public const int BodyMargin = 1;

        // Fine cells whose screen columns overlap a body's (for IsBehind), in cell units of x - y.
        private const int BodyColumns = 5;

        private static readonly Dictionary<int, ushort[]> _masks = new Dictionary<int, ushort[]>();

        public static bool Loaded { get; private set; }

        public static int Count
        {
            get { return _masks.Count; }
        }

        /// <summary>Reads footprints.txt; a missing file leaves every impassable item whole-tile.</summary>
        public static void Load(string path)
        {
            _masks.Clear();
            Loaded = true;

            if (!File.Exists(path))
            {
                return;
            }

            foreach (string raw in File.ReadAllLines(path))
            {
                int hash = raw.IndexOf('#');
                string line = (hash >= 0 ? raw.Substring(0, hash) : raw).Trim();

                if (line.Length == 0)
                {
                    continue;
                }

                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length < 2 + Cells)
                {
                    continue;
                }

                int id = int.Parse(parts[0].Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var rows = new ushort[Cells];

                for (int y = 0; y < Cells; y++)
                {
                    rows[y] = ushort.Parse(parts[2 + y], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }

                _masks[id] = rows;
            }
        }

        public static bool HasFootprint(int itemId)
        {
            return _masks.ContainsKey(itemId);
        }

        /// <summary>
        ///     Whether impassable item `itemId` blocks a body standing at fine cell (subX, subY) of its
        ///     tile: any of its cells within BodyMargin. Items without a footprint block everywhere.
        /// </summary>
        public static bool Blocks(int itemId, int subX, int subY)
        {
            ushort[] rows;

            if (!_masks.TryGetValue(itemId, out rows))
            {
                return true;
            }

            for (int y = Math.Max(0, subY - BodyMargin); y <= Math.Min(Cells - 1, subY + BodyMargin); y++)
            {
                for (int x = Math.Max(0, subX - BodyMargin); x <= Math.Min(Cells - 1, subX + BodyMargin); x++)
                {
                    if ((rows[y] & (1 << x)) != 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        ///     Whether a body at fine cell (subX, subY) is behind item `itemId`'s base on screen: part of
        ///     the footprint lies nearer the viewer (larger x + y) within the body's screen columns.
        ///     Items without a footprint fill their tile, and a body on their tile is never behind them.
        /// </summary>
        public static bool IsBehind(int itemId, int subX, int subY)
        {
            ushort[] rows;

            if (!_masks.TryGetValue(itemId, out rows))
            {
                return false;
            }

            for (int y = 0; y < Cells; y++)
            {
                if (rows[y] == 0)
                {
                    continue;
                }

                for (int x = 0; x < Cells; x++)
                {
                    if ((rows[y] & (1 << x)) != 0 && x + y > subX + subY && Math.Abs((x - y) - (subX - subY)) <= BodyColumns)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
