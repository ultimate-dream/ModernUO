// uohd sub-tile footprints. CANONICAL COPY: shared/footprints/Footprints.cs in the uohd workspace.
// `task shared:sync` copies it (and footprints.txt) into the client and both servers; edit it here
// and re-sync, never one of the copies. C# 7.3 (ServUO's language version).
//
// Mobiles stand anywhere on the 22x22 grid of fine cells per tile (PROTOCOL.md: signed
// sub-positions -11..+10, 0 = tile centre; cell = sub + 11). footprints.txt (generated from
// the art by scripts/footprints) lists, for impassable static items whose base doesn't cover the
// whole tile (walls, posts, trees, statues...), which cells they actually stand on. Movement asks
// Blocks() instead of treating every impassable item as filling its tile; items without a
// footprint still block everywhere, so behaviour only changes where the data says so.
//
// A body is a disc of cells around its position (BodyRadius): it keeps that clearance from
// footprints and from neighbouring tiles that an impassable item fills, so a body can't press its
// centre up against a wall face or a crate.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Uohd.World
{
    public static class Footprints
    {
        public const int Cells = 22;

        // Signed sub-position of cell 0 (the tile's west / north edge).
        public const int MinSub = -Cells / 2;

        // Body radii in cells (a cell is 1/22 tile; at 0.713 m per tile, 6 cells is about 0.19 m,
        // roughly half a person's shoulder width). A cell is inside a body of radius r when its
        // distance d from the body's cell has d^2 <= r(r + 1), so radius 1 is a 3x3 square.
        public const int BodyRadius = 6;
        public const int MountedBodyRadius = 8;

        // Classic whole-tile moves (NPC pathing) treat a body as a point, as the tile rules do, so a
        // creature may still pass a wall's corner diagonally where those rules allow it.
        public const int TileMoveRadius = 0;

        // A body of this height whose feet are at z collides with the impassable items it overlaps
        // vertically, except those buried under a floor on their tile that it could stand on (a
        // walkable surface no higher than its knees, FloorReach): a house's stone foundation under
        // the porch boards is reached by the stairs below it, but the body steps onto the boards.
        // Whether it can climb that high is the tile walk rules' call, not the footprints'.
        public const int PersonHeight = 16;
        public const int KneeHeight = 8;

        /// <summary>Highest floor (walkable surface top) a body with feet at z could stand on.</summary>
        public static int FloorReach(int z)
        {
            return z + KneeHeight;
        }

        /// <summary>
        ///     Whether an impassable item from itemZ to itemTop stands in the way of feet at z, on a
        ///     tile whose highest floor within FloorReach(z) is floorZ (int.MinValue for none).
        /// </summary>
        public static bool OverlapsBody(int itemZ, int itemTop, int z, int floorZ)
        {
            return itemTop > z && z + PersonHeight > itemZ && itemTop > floorZ;
        }

        // Fine cells whose screen columns overlap a body's (for IsBehind), in cell units of x - y.
        private const int BodyColumns = 7;

        private static readonly Dictionary<int, uint[]> _masks = new Dictionary<int, uint[]>();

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
                var rows = new uint[Cells];

                for (int y = 0; y < Cells; y++)
                {
                    rows[y] = uint.Parse(parts[2 + y], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }

                _masks[id] = rows;
            }
        }

        public static bool HasFootprint(int itemId)
        {
            return _masks.ContainsKey(itemId);
        }

        /// <summary>
        ///     Item `itemId`'s footprint rows (bit x of row y is cell (x, y)), or null when it has none.
        ///     Shared, so callers must not modify them.
        /// </summary>
        public static uint[] Rows(int itemId)
        {
            uint[] rows;

            return _masks.TryGetValue(itemId, out rows) ? rows : null;
        }

        /// <summary>
        ///     Whether impassable item `itemId` blocks a body of `radius` standing at signed fine
        ///     sub-position (subX, subY) of its tile: any of its cells inside the body. Items without
        ///     a footprint block everywhere.
        /// </summary>
        public static bool Blocks(int itemId, int subX, int subY, int radius)
        {
            return !_masks.ContainsKey(itemId) || Overlap(itemId, subX, subY, radius) != 0;
        }

        /// <summary>
        ///     How deep a body of `radius` at (subX, subY) is in item `itemId`'s footprint: the number of
        ///     its cells inside the body (0 = clear). (subX, subY) is relative to the item's tile and may
        ///     lie outside it (a body on a neighbouring tile). Items without a footprint count as 0.
        /// </summary>
        public static int Overlap(int itemId, int subX, int subY, int radius)
        {
            uint[] rows;

            return _masks.TryGetValue(itemId, out rows) ? CountInBody(rows, subX, subY, radius) : 0;
        }

        /// <summary>
        ///     As Overlap, for an impassable item that fills its whole tile: the number of that tile's
        ///     cells inside the body. Used for neighbouring tiles; a body is never on such a tile.
        /// </summary>
        public static int FilledOverlap(int subX, int subY, int radius)
        {
            return CountInBody(null, subX, subY, radius);
        }

        /// <summary>
        ///     Which neighbouring tiles a body of `radius` at sub-position `sub` reaches on one axis:
        ///     from offset `lo` (-1 or 0) to `hi` (0 or 1). On a neighbour at offset o, the body's
        ///     sub-position relative to that tile is sub - o * Cells.
        /// </summary>
        public static void Reach(int sub, int radius, out int lo, out int hi)
        {
            int cell = sub - MinSub;
            lo = cell - radius < 0 ? -1 : 0;
            hi = cell + radius > Cells - 1 ? 1 : 0;
        }

        /// <summary>
        ///     How deep a body is in impassable item `itemId` on a tile it reaches: its footprint
        ///     cells inside the body, or for an item without one, the whole tile's (none on the body's
        ///     own tile, which tile movement rules have already allowed it onto).
        /// </summary>
        public static int ItemOverlap(int itemId, int subX, int subY, int radius, bool ownTile)
        {
            if (_masks.ContainsKey(itemId))
            {
                return Overlap(itemId, subX, subY, radius);
            }

            return ownTile ? 0 : FilledOverlap(subX, subY, radius);
        }

        /// <summary>
        ///     Sums tileOverlap(x, y, subX, subY, ownTile) over the body's tile and each neighbour it
        ///     reaches, with the sub-position given relative to that tile.
        /// </summary>
        public static int SumOverReach(int tileX, int tileY, int subX, int subY, int radius, Func<int, int, int, int, bool, int> tileOverlap)
        {
            int loX, hiX, loY, hiY;
            Reach(subX, radius, out loX, out hiX);
            Reach(subY, radius, out loY, out hiY);
            int sum = 0;

            for (int oy = loY; oy <= hiY; oy++)
            {
                for (int ox = loX; ox <= hiX; ox++)
                {
                    sum += tileOverlap(tileX + ox, tileY + oy, subX - ox * Cells, subY - oy * Cells, ox == 0 && oy == 0);
                }
            }

            return sum;
        }

        // Cells of a mask (null: every cell) inside a body of `radius` centred on cell (subX, subY).
        private static int CountInBody(uint[] rows, int subX, int subY, int radius)
        {
            int cx = subX - MinSub, cy = subY - MinSub, limit = radius * (radius + 1), count = 0;

            for (int y = Math.Max(0, cy - radius); y <= Math.Min(Cells - 1, cy + radius); y++)
            {
                int dy = y - cy;

                for (int x = Math.Max(0, cx - radius); x <= Math.Min(Cells - 1, cx + radius); x++)
                {
                    int dx = x - cx;

                    if (dx * dx + dy * dy <= limit && (rows == null || (rows[y] & (1u << x)) != 0))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        // ---------------------------------------------------------------- step sweeps
        //
        // A step is checked at every fine point it passes, not just where it lands, so it can't skip
        // over a footprint thinner than the step (a 2-3 cell wall against a 6-unit step) or leave a
        // tile through the wall standing on it. The points are the same integers everywhere:
        // point k (1..PathLength) is the start plus (dx * k / n, dy * k / n), truncating, in
        // absolute fine units (tile * Cells + sub). A step is allowed when every point is clear
        // (overlap 0) or, for a body that starts inside a footprint, strictly less deep than where
        // it started: it may only work its way out, never further in.

        /// <summary>Number of points a step of (dx, dy) fine units passes (its last is where it lands).</summary>
        public static int PathLength(int dx, int dy)
        {
            return Math.Max(Math.Abs(dx), Math.Abs(dy));
        }

        /// <summary>Offset of point k (1..PathLength) of a step of (dx, dy) from its start.</summary>
        public static void PathPoint(int dx, int dy, int k, out int ox, out int oy)
        {
            int n = PathLength(dx, dy);
            ox = dx * k / n;
            oy = dy * k / n;
        }

        /// <summary>Splits an absolute fine coordinate (tile * Cells + sub) into its tile and sub-position.</summary>
        public static void Split(int abs, out int tile, out int sub)
        {
            int shifted = abs - MinSub;
            tile = shifted >= 0 ? shifted / Cells : -((-shifted + Cells - 1) / Cells);
            sub = abs - tile * Cells;
        }

        /// <summary>
        ///     Whether a step of (dx, dy) fine units from (tileX, tileY, subX, subY) is allowed by the
        ///     footprints along it. overlapAt(tileX, tileY, subX, subY) gives how deep the body is in
        ///     obstacles at that point: the summed Overlap of footprinted impassable items on that tile
        ///     and the neighbours it reaches, plus FilledOverlap of neighbours an impassable item fills
        ///     (the caller filters them by height).
        /// </summary>
        public static bool CanSweep(int tileX, int tileY, int subX, int subY, int dx, int dy, Func<int, int, int, int, int> overlapAt)
        {
            int n = PathLength(dx, dy);

            if (n == 0)
            {
                return true;
            }

            int start = overlapAt(tileX, tileY, subX, subY);
            int absX = tileX * Cells + subX, absY = tileY * Cells + subY;

            for (int k = 1; k <= n; k++)
            {
                int ox, oy, tx, ty, sx, sy;
                PathPoint(dx, dy, k, out ox, out oy);
                Split(absX + ox, out tx, out sx);
                Split(absY + oy, out ty, out sy);

                int overlap = overlapAt(tx, ty, sx, sy);

                if (overlap != 0 && overlap >= start)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        ///     Whether a body at signed fine sub-position (subX, subY) is behind item `itemId`'s base on screen: part of
        ///     the footprint lies nearer the viewer (larger x + y) within the body's screen columns.
        ///     Items without a footprint fill their tile, and a body on their tile is never behind them.
        /// </summary>
        public static bool IsBehind(int itemId, int subX, int subY)
        {
            uint[] rows;

            if (!_masks.TryGetValue(itemId, out rows))
            {
                return false;
            }

            subX -= MinSub;
            subY -= MinSub;

            for (int y = 0; y < Cells; y++)
            {
                if (rows[y] == 0)
                {
                    continue;
                }

                for (int x = 0; x < Cells; x++)
                {
                    if ((rows[y] & (1u << x)) != 0 && x + y > subX + subY && Math.Abs((x - y) - (subX - subY)) <= BodyColumns)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }
}
