// uohd shapes of the art (SHAPES.md). CANONICAL COPY: shared/shapes/Shapes.cs in the uohd workspace.
// `task shared:sync` copies it (and the shape files) into the client and both servers; edit it
// here and re-sync, never one of the copies. C# 7.3 (ServUO's language version), no dependencies:
// it reads its JSON itself, the same way in all three.
//
// Mobiles stand anywhere on the 22x22 grid of fine cells per tile (PROTOCOL.md: signed
// sub-positions -11..+10, 0 = tile centre; cell = sub + 11). The shape files say, for
// impassable static items whose base doesn't cover the whole tile (walls, posts, trees,
// statues...), which cells they actually stand on, separately for each purpose: collision
// (movement), light (the client's shadows and lit wall faces) and sort (which side of the item a
// mobile is drawn on). An item with no footprint for a purpose fills its tile for it, as before.
// Seats say where on a bench, chair or throne a sitter may be.
//
// Files (JSON Lines with comments: one JSON object per record, // and /* */ comments allowed):
//   shapes.jsonl            generated from the art by scripts/shapes; never edited by hand
//   shapes.overrides.jsonl  hand fixes, read after it; a record there replaces only what it gives
// A record:
//   { "id": "0x00C8", "name": "stone wall", "rule": "extruded",
//     "volumes": [ { "for": ["collide", "light", "sort"], "cells": [22 hex rows] } ],
//     "seat": { "z": 5, "path": [[-9, 0], [9, 0]], "width": 1, "facings": [2, 6] } }
// A volume gives its cells as 22 hex rows (row y = subY + 11, bit x = subX + 11), as a "box"
// [x0, y0, x1, y1] of signed sub-positions, inclusive, or as a "circle" [x, y, r]: the disc of
// radius r cells around sub-position (x, y), as a body's (a trunk, a lamp post, a barrel: narrow
// or round things a body should slip around); several volumes for one purpose add up, and
// an empty one ("cells": []) means the item doesn't count for that purpose at all. These are
// 2D masks; legacy volumes.z is not retained. Versioned geometry is read independently. In an override,
// "drop": true removes the item's footprint for every purpose (it fills its tile again).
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
    public static partial class Shapes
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

        /// <summary>What a volume is for.</summary>
        [Flags]
        public enum Purpose
        {
            Collide = 1,
            Light = 2,
            Sort = 4
        }

        /// <summary>
        ///     Where on a seat a sitter may be: within Width cells of the polyline Path (signed
        ///     sub-positions, x and y alternating; a single point for a chair), at Z above the item,
        ///     facing one of Facings (fine facings, PROTOCOL.md; empty = any).
        /// </summary>
        public sealed class Seat
        {
            public int Z;
            public int[] Path = new int[0];
            public int Width;
            public int[] Facings = new int[0];

            /// <summary>The nearest place on the seat to (subX, subY).</summary>
            public void Clamp(int subX, int subY, out int seatX, out int seatY)
            {
                float bx = subX, by = subY, best = float.MaxValue;
                seatX = subX;
                seatY = subY;

                for (int k = 0; k + 1 < Path.Length; k += 2)
                {
                    int ax = Path[k], ay = Path[k + 1];
                    int cx = k + 3 < Path.Length ? Path[k + 2] : ax, cy = k + 3 < Path.Length ? Path[k + 3] : ay;
                    float dx = cx - ax, dy = cy - ay, length = dx * dx + dy * dy;
                    float t = length > 0 ? Math.Max(0f, Math.Min(1f, ((bx - ax) * dx + (by - ay) * dy) / length)) : 0f;
                    float px = ax + t * dx, py = ay + t * dy;
                    float ex = bx - px, ey = by - py, d = (float)Math.Sqrt(ex * ex + ey * ey);

                    if (d < best)
                    {
                        best = d;
                        float keep = d > Width ? Width / d : 1f;
                        seatX = (int)Math.Round(px + ex * keep);
                        seatY = (int)Math.Round(py + ey * keep);
                    }

                    if (k + 3 >= Path.Length)
                    {
                        break;
                    }
                }
            }
        }

        private sealed class Entry
        {
            public uint[] Collide, Light, Sort;
            public Seat Seat;
            public Structure Structural;
            public ShapeGeometry Geometry, CachedGeometry;
        }

        // Structural metadata is independent of movement's purpose footprints. Lighting uses
        // emitter faces/apertures and recognizes overhead lintels from this same description.
        public sealed class Structure
        {
            public string Class, Facing;
            public int Top, ArtTop;
            public uint[] Cells;
            public readonly List<StructuralAperture> Apertures = new List<StructuralAperture>();
        }

        public sealed class StructuralAperture
        {
            public int Start, End, Sill, Lintel;
            public bool Passable;
        }

        public static Structure GetStructure(int itemId)
        {
            Entry e;
            return _entries.TryGetValue(itemId, out e) ? e.Structural : null;
        }

        private static volatile Dictionary<int, Entry> _entries = new Dictionary<int, Entry>();

        public static bool Loaded { get; private set; }

        /// <summary>Items with a collision footprint.</summary>
        public static int Count
        {
            get
            {
                int count = 0;

                foreach (Entry e in _entries.Values)
                {
                    if (e.Collide != null)
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        private static uint[] Mask(int itemId, Purpose purpose)
        {
            Entry e;

            if (!_entries.TryGetValue(itemId, out e))
            {
                return null;
            }

            return purpose == Purpose.Collide ? e.Collide : purpose == Purpose.Light ? e.Light : e.Sort;
        }

        /// <summary>
        ///     Reads shapes.jsonl at `path`, then the shapes.overrides.jsonl beside it if there is
        ///     one. A missing file leaves every impassable item whole-tile.
        /// </summary>
        public static void Load(string path)
        {
            string dir = Path.GetDirectoryName(path) ?? string.Empty;
            string overrides = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + ".overrides" + Path.GetExtension(path));
            LoadText(File.Exists(path) ? File.ReadAllText(path) : null,
                File.Exists(overrides) ? File.ReadAllText(overrides) : null);
        }

        /// <summary>Replace the table only after both optional inputs have parsed successfully.</summary>
        public static void LoadText(string generated, string overrides)
        {
            var entries = new Dictionary<int, Entry>();
            ParseInto(entries, generated, false);
            ParseInto(entries, overrides, true);
            _entries = entries;
            _roofTileReach = -1;
            _geometryTileReach = -1;
            Loaded = true;
        }

        /// <summary>Reads records from JSON text (JSON Lines with comments); overrides replace per purpose.</summary>
        public static void Parse(string text, bool overrides)
        {
            _roofTileReach = -1;
            _geometryTileReach = -1;
            ParseInto(_entries, text, overrides);
        }

        private static void ParseInto(Dictionary<int, Entry> entries, string text, bool overrides)
        {
            if (string.IsNullOrEmpty(text)) { return; }
            var reader = new JsonReader(text);
            object value;

            while (reader.Next(out value))
            {
                var record = value as Dictionary<string, object>;

                if (record != null)
                {
                    Apply(entries, record, overrides);
                }
            }
        }

        private static void Apply(Dictionary<int, Entry> entries, Dictionary<string, object> record, bool overrides)
        {
            object idValue;

            if (!record.TryGetValue("id", out idValue))
            {
                return;
            }

            int id = idValue is string
                ? int.Parse(((string)idValue).Replace("0x", string.Empty).Replace("0X", string.Empty), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : Convert.ToInt32(idValue, CultureInfo.InvariantCulture);

            object drop;

            if (overrides && record.TryGetValue("drop", out drop) && drop is bool && (bool)drop)
            {
                entries.Remove(id);

                return;
            }

            Entry entry;

            if (!entries.TryGetValue(id, out entry))
            {
                entries[id] = entry = new Entry();
            }

            object volumes;

            if (record.TryGetValue("volumes", out volumes) && volumes is List<object>)
            {
                // The purposes this record gives start over; the rest keep what came before.
                uint[] collide = null, light = null, sort = null;

                foreach (object v in (List<object>)volumes)
                {
                    var volume = v as Dictionary<string, object>;

                    if (volume == null)
                    {
                        continue;
                    }

                    uint[] rows = VolumeCells(volume);
                    Purpose purpose = Purposes(volume);

                    if ((purpose & Purpose.Collide) != 0)
                    {
                        collide = Union(collide, rows);
                    }

                    if ((purpose & Purpose.Light) != 0)
                    {
                        light = Union(light, rows);
                    }

                    if ((purpose & Purpose.Sort) != 0)
                    {
                        sort = Union(sort, rows);
                    }
                }

                entry.Collide = collide ?? entry.Collide;
                entry.Light = light ?? entry.Light;
                entry.Sort = sort ?? entry.Sort;
            }

            object structure;
            if (record.TryGetValue("structure", out structure))
            {
                var s = structure as Dictionary<string, object>;
                if (s == null) { throw new FormatException("Invalid shape structure."); }
                object classValue, facingValue, apertures;
                s.TryGetValue("class", out classValue);
                s.TryGetValue("facing", out facingValue);
                var value = new Structure
                {
                    Class = classValue as string ?? "none", Facing = facingValue as string ?? "none",
                    Top = Int(s, "top", 0), ArtTop = Int(s, "artTop", Int(s, "top", 0)),
                    Cells = s.ContainsKey("cells") || s.ContainsKey("box") || s.ContainsKey("circle") ? VolumeCells(s) : null
                };
                if (value.Top < 0) { throw new FormatException("Negative structure height."); }
                if (s.TryGetValue("apertures", out apertures) && apertures is List<object>)
                {
                    foreach (var hole in (List<object>)apertures)
                    {
                        var a = hole as Dictionary<string, object>;
                        if (a == null) { throw new FormatException("Invalid aperture."); }
                        object pass;
                        var aperture = new StructuralAperture
                        {
                            Start = Int(a, "start", 0), End = Int(a, "end", 22), Sill = Int(a, "sill", 0),
                            Lintel = Int(a, "lintel", value.Top), Passable = a.TryGetValue("passable", out pass) && pass is bool && (bool)pass
                        };
                        if (aperture.Start < 0 || aperture.End > 22 || aperture.End <= aperture.Start || aperture.Sill < 0 || aperture.Lintel > value.Top || aperture.Lintel <= aperture.Sill)
                        { throw new FormatException("Aperture outside structure."); }
                        value.Apertures.Add(aperture);
                    }
                }
                entry.Structural = value;
                entry.CachedGeometry = null;
            }

            object geometry;
            if (record.TryGetValue("geometry", out geometry))
            {
                entry.Geometry = ReadGeometry(geometry);
                entry.CachedGeometry = null;
            }

            object seat;

            if (record.TryGetValue("seat", out seat) && seat is Dictionary<string, object>)
            {
                var s = (Dictionary<string, object>)seat;
                entry.Seat = new Seat
                {
                    Z = Int(s, "z", 0),
                    Width = Int(s, "width", 0),
                    Path = Flatten(s, "path"),
                    Facings = Flatten(s, "facings")
                };
            }
        }

        private static Purpose Purposes(Dictionary<string, object> volume)
        {
            object list;
            Purpose purpose = 0;

            if (!volume.TryGetValue("for", out list) || !(list is List<object>))
            {
                return Purpose.Collide | Purpose.Light | Purpose.Sort;
            }

            foreach (object p in (List<object>)list)
            {
                switch (p as string)
                {
                    case "collide": purpose |= Purpose.Collide; break;
                    case "light": purpose |= Purpose.Light; break;
                    case "sort": purpose |= Purpose.Sort; break;
                }
            }

            return purpose;
        }

        // A volume's cells: 22 hex rows, or a box of signed sub-positions (inclusive).
        private static uint[] VolumeCells(Dictionary<string, object> volume)
        {
            var rows = new uint[Cells];
            object cells, box, circle;

            if (volume.TryGetValue("cells", out cells) && cells is List<object>)
            {
                var list = (List<object>)cells;

                for (int y = 0; y < Cells && y < list.Count; y++)
                {
                    rows[y] = uint.Parse((string)list[y], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                }
            }
            else if (volume.TryGetValue("box", out box) && box is List<object> && ((List<object>)box).Count == 4)
            {
                var b = (List<object>)box;
                int x0 = Math.Max(0, Convert.ToInt32(b[0], CultureInfo.InvariantCulture) - MinSub), y0 = Math.Max(0, Convert.ToInt32(b[1], CultureInfo.InvariantCulture) - MinSub);
                int x1 = Math.Min(Cells - 1, Convert.ToInt32(b[2], CultureInfo.InvariantCulture) - MinSub), y1 = Math.Min(Cells - 1, Convert.ToInt32(b[3], CultureInfo.InvariantCulture) - MinSub);

                for (int y = y0; y <= y1; y++)
                {
                    for (int x = x0; x <= x1; x++)
                    {
                        rows[y] |= 1u << x;
                    }
                }
            }
            else if (volume.TryGetValue("circle", out circle) && circle is List<object> && ((List<object>)circle).Count == 3)
            {
                var c = (List<object>)circle;
                int cx = Convert.ToInt32(c[0], CultureInfo.InvariantCulture) - MinSub, cy = Convert.ToInt32(c[1], CultureInfo.InvariantCulture) - MinSub;
                int r = Math.Max(0, Convert.ToInt32(c[2], CultureInfo.InvariantCulture));

                // Inside when d^2 <= r(r + 1), as a body's disc (radius 1 is a 3x3 square).
                for (int y = Math.Max(0, cy - r); y <= Math.Min(Cells - 1, cy + r); y++)
                {
                    for (int x = Math.Max(0, cx - r); x <= Math.Min(Cells - 1, cx + r); x++)
                    {
                        if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * (r + 1))
                        {
                            rows[y] |= 1u << x;
                        }
                    }
                }
            }

            return rows;
        }

        private static uint[] Union(uint[] a, uint[] b)
        {
            if (a == null)
            {
                return b;
            }

            var rows = new uint[Cells];

            for (int y = 0; y < Cells; y++)
            {
                rows[y] = a[y] | b[y];
            }

            return rows;
        }

        private static int Int(Dictionary<string, object> o, string key, int fallback)
        {
            object v;

            return o.TryGetValue(key, out v) && v is double ? (int)Math.Round((double)v) : fallback;
        }

        // Numbers of a list, nested lists flattened ([[-9, 0], [9, 0]] -> -9, 0, 9, 0).
        private static int[] Flatten(Dictionary<string, object> o, string key)
        {
            object v;
            var result = new List<int>();

            if (o.TryGetValue(key, out v))
            {
                Flatten(v, result);
            }

            return result.ToArray();
        }

        private static void Flatten(object v, List<int> into)
        {
            if (v is double)
            {
                into.Add((int)Math.Round((double)v));
            }
            else if (v is List<object>)
            {
                foreach (object item in (List<object>)v)
                {
                    Flatten(item, into);
                }
            }
        }

        /// <summary>Whether item `itemId` has a collision footprint (it doesn't fill its tile).</summary>
        public static bool HasFootprint(int itemId)
        {
            return Mask(itemId, Purpose.Collide) != null;
        }

        /// <summary>
        ///     Item `itemId`'s footprint rows for `purpose` (bit x of row y is cell (x, y)), or null when it
        ///     has none for it (it fills its tile). Shared, so callers must not modify them.
        /// </summary>
        public static uint[] Rows(int itemId, Purpose purpose)
        {
            return Mask(itemId, purpose);
        }

        /// <summary>Item `itemId`'s seat, or null if it has none.</summary>
        public static Seat GetSeat(int itemId)
        {
            Entry e;

            return _entries.TryGetValue(itemId, out e) ? e.Seat : null;
        }

        /// <summary>
        ///     Whether impassable item `itemId` blocks a body of `radius` standing at signed fine
        ///     sub-position (subX, subY) of its tile: any of its cells inside the body. Items without
        ///     a footprint block everywhere.
        /// </summary>
        public static bool Blocks(int itemId, int subX, int subY, int radius)
        {
            return !HasFootprint(itemId) || Overlap(itemId, subX, subY, radius) != 0;
        }

        /// <summary>
        ///     How deep a body of `radius` at (subX, subY) is in item `itemId`'s footprint: the number of
        ///     its cells inside the body (0 = clear). (subX, subY) is relative to the item's tile and may
        ///     lie outside it (a body on a neighbouring tile). Items without a footprint count as 0.
        /// </summary>
        public static int Overlap(int itemId, int subX, int subY, int radius)
        {
            uint[] rows = Mask(itemId, Purpose.Collide);

            return rows != null ? CountInBody(rows, subX, subY, radius) : 0;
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
            return ItemOverlap(Mask(itemId, Purpose.Collide), subX, subY, radius, ownTile);
        }

        public static int ItemOverlap(uint[] rows, int subX, int subY, int radius, bool ownTile)
        {
            if (rows == null && ownTile) { return 0; }
            return CountInBody(rows, subX, subY, radius);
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
        // absolute fine units (tile * Cells + sub). A step is allowed when no point is deeper in
        // obstacles than the point before it (the first, than the start): a clear body stays
        // clear, and a body that starts inside a footprint (a door swung onto it, a teleport) may
        // move out of it, or along it at the same depth, but never further in or into another.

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
            var adapter = new TileSweep { Overlap = overlapAt };
            return CanSweep(tileX, tileY, subX, subY, dx, dy, ref adapter);
        }

        /// <summary>Endpoints and callback coordinates are absolute fine cells.</summary>
        public static bool CanSweep<TState>(int x0, int y0, int x1, int y1, TState state, Func<TState, int, int, int> overlapAt)
        {
            int tx, ty, sx, sy;
            Split(x0, out tx, out sx);
            Split(y0, out ty, out sy);
            var adapter = new AbsoluteSweep<TState> { State = state, Overlap = overlapAt };
            return CanSweep(tx, ty, sx, sy, x1 - x0, y1 - y0, ref adapter);
        }

        /// <summary>Overlap at a split tile and signed sub-position, in path order.</summary>
        public interface ISweepOverlap
        {
            int At(int tileX, int tileY, int subX, int subY);
        }

        private struct TileSweep : ISweepOverlap
        {
            public Func<int, int, int, int, int> Overlap;
            public int At(int tx, int ty, int sx, int sy) => Overlap(tx, ty, sx, sy);
        }

        private struct AbsoluteSweep<TState> : ISweepOverlap
        {
            public TState State;
            public Func<TState, int, int, int> Overlap;
            public int At(int tx, int ty, int sx, int sy) => Overlap(State, tx * Cells + sx, ty * Cells + sy);
        }

        /// <summary>Visit the starting position and each step point without capturing or boxing the visitor.</summary>
        public static bool CanSweep<TOverlap>(int tileX, int tileY, int subX, int subY, int dx, int dy, ref TOverlap overlapAt)
            where TOverlap : struct, ISweepOverlap
        {
            int n = PathLength(dx, dy);

            if (n == 0)
            {
                return true;
            }

            int previous = overlapAt.At(tileX, tileY, subX, subY);
            int absX = tileX * Cells + subX, absY = tileY * Cells + subY;

            for (int k = 1; k <= n; k++)
            {
                int ox, oy, tx, ty, sx, sy;
                PathPoint(dx, dy, k, out ox, out oy);
                Split(absX + ox, out tx, out sx);
                Split(absY + oy, out ty, out sy);

                int overlap = overlapAt.At(tx, ty, sx, sy);

                if (overlap > previous)
                {
                    return false;
                }

                previous = overlap;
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
            uint[] rows = Mask(itemId, Purpose.Sort);

            if (rows == null)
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

        // A small JSON reader: objects (Dictionary<string, object>), arrays (List<object>), strings,
        // numbers (double), true, false and null, with // and /* */ comments between tokens. Next
        // reads one value after another, so JSON Lines and pretty-printed records both work.
        private sealed class JsonReader
        {
            private readonly string _text;
            private int _at;

            public JsonReader(string text)
            {
                _text = text;
            }

            public bool Next(out object value)
            {
                Skip();
                value = null;

                if (_at >= _text.Length)
                {
                    return false;
                }

                value = Value();

                return true;
            }

            private void Skip()
            {
                while (_at < _text.Length)
                {
                    char c = _text[_at];

                    if (char.IsWhiteSpace(c) || c == ',')
                    {
                        _at++;
                    }
                    else if (c == '/' && _at + 1 < _text.Length && _text[_at + 1] == '/')
                    {
                        while (_at < _text.Length && _text[_at] != '\n')
                        {
                            _at++;
                        }
                    }
                    else if (c == '/' && _at + 1 < _text.Length && _text[_at + 1] == '*')
                    {
                        int end = _text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                        if (end < 0) { throw Error("unterminated comment"); }
                        _at = end + 2;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            private Exception Error(string what)
            {
                int line = 1;

                for (int i = 0; i < _at && i < _text.Length; i++)
                {
                    if (_text[i] == '\n')
                    {
                        line++;
                    }
                }

                return new FormatException("footprints: " + what + " on line " + line);
            }

            private object Value()
            {
                Skip();

                if (_at >= _text.Length)
                {
                    throw Error("unexpected end");
                }

                char c = _text[_at];

                if (c == '{')
                {
                    _at++;
                    var o = new Dictionary<string, object>();

                    while (true)
                    {
                        Skip();

                        if (_at < _text.Length && _text[_at] == '}')
                        {
                            _at++;

                            return o;
                        }

                        string key = String();
                        Skip();

                        if (_at >= _text.Length || _text[_at] != ':')
                        {
                            throw Error("expected ':'");
                        }

                        _at++;
                        o[key] = Value();
                    }
                }

                if (c == '[')
                {
                    _at++;
                    var list = new List<object>();

                    while (true)
                    {
                        Skip();

                        if (_at < _text.Length && _text[_at] == ']')
                        {
                            _at++;

                            return list;
                        }

                        list.Add(Value());
                    }
                }

                if (c == '"')
                {
                    return String();
                }

                if (Word("true"))
                {
                    return true;
                }

                if (Word("false"))
                {
                    return false;
                }

                if (Word("null"))
                {
                    return null;
                }

                int start = _at;

                while (_at < _text.Length && "+-.0123456789eE".IndexOf(_text[_at]) >= 0)
                {
                    _at++;
                }

                if (_at == start)
                {
                    throw Error("unexpected '" + c + "'");
                }

                return double.Parse(_text.Substring(start, _at - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            private bool Word(string word)
            {
                if (string.CompareOrdinal(_text, _at, word, 0, word.Length) != 0)
                {
                    return false;
                }

                _at += word.Length;

                return true;
            }

            private string String()
            {
                Skip();

                if (_at >= _text.Length || _text[_at] != '"')
                {
                    throw Error("expected a string");
                }

                _at++;
                var sb = new System.Text.StringBuilder();

                while (_at < _text.Length && _text[_at] != '"')
                {
                    char c = _text[_at++];

                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }

                    if (_at >= _text.Length) { throw Error("unterminated escape"); }
                    char e = _text[_at++];

                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u': sb.Append((char)int.Parse(_text.Substring(_at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); _at += 4; break;
                        default: sb.Append(e); break;
                    }
                }

                if (_at >= _text.Length) { throw Error("unterminated string"); }
                _at++;
                return sb.ToString();
            }
        }
    }
}
