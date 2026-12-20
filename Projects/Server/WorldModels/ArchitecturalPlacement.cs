// SPDX-License-Identifier: BSD-2-Clause
// Where joined masonry arches, bridge arches, bridge ramp repairs and deck-cut supports come from:
// the placement decisions behind ClassicUO's WorldModelArchOpening, WorldModelMasonryJoins and
// WorldModelBridgeJoins, without their meshes. Pure C# 7.3, no dependencies. Neighbours come from
// an IColumnSource scanned with ColumnPass.Placement. Only placed statics and multi components that
// are neither destroyed nor ignored by the adapter count as masonry, at their exact base Z.
using System;

namespace Uohd.WorldModels
{
    /// <summary>A placed static or multi component: its tile, base Z, graphic and tiledata flags.</summary>
    public readonly struct PlacedTile
    {
        public readonly int X, Y, Z;
        public readonly ushort Graphic;
        public readonly TileItemFlags Flags;

        public PlacedTile(int x, int y, int z, ushort graphic, TileItemFlags flags = TileItemFlags.None)
        {
            X = x;
            Y = y;
            Z = z;
            Graphic = graphic;
            Flags = flags;
        }
    }

    /// <summary>The masonry an arch opening reconstructs. Matches ClassicUO's WorldModelArchOpening.Section.</summary>
    public enum ArchSection
    {
        Sandstone, Plaster, RoofSandstone, Brick, ShortSandstone, ColumnSandstone, BridgeStone, CourtStone, Fieldstone
    }

    /// <summary>
    ///     One arch opening as seen from one placed tile: its run axis, the tile's offset into the
    ///     opening (fine units), the opening's separation in tiles, its section, and the profile numbers
    ///     ClassicUO derives from them. Offsets are local to the placed tile; U runs along the opening.
    /// </summary>
    public readonly struct ArchOpeningInfo
    {
        public readonly bool AlongY;
        public readonly int Offset, Separation, Last;
        public readonly ArchSection Section;
        public readonly bool SeparateCenter;
        public readonly float CourseHeight;
        public readonly float Start, Span, Bearing, Inner, Spring, Crown;
        public readonly bool CapTop, StoneCoping, OnColumns, StoreySandstone, OwnsSpandrel;
        public readonly int LowerStart, LowerEnd;

        public ArchOpeningInfo(bool alongY, int offset, int separation = 2, ArchSection section = ArchSection.Sandstone,
            bool separateCenter = false, float courseHeight = ArchitecturalPlacement.CourseBase)
        {
            const int tile = ArchitecturalPlacement.Tile;
            AlongY = alongY;
            Offset = offset;
            Separation = separation;
            Section = section;
            SeparateCenter = separateCenter;
            CourseHeight = courseHeight;
            Last = separation * tile;
            bool plaster = section == ArchSection.Plaster;
            bool brick = section == ArchSection.Brick;
            bool shortSandstone = section == ArchSection.ShortSandstone;
            StoneCoping = section == ArchSection.CourtStone || section == ArchSection.Fieldstone;
            OnColumns = section == ArchSection.ColumnSandstone;
            StoreySandstone = section == ArchSection.RoofSandstone && separation == 2;
            Start = shortSandstone ? 8 : 0;
            Bearing = section == ArchSection.CourtStone ? 13 : section == ArchSection.Fieldstone ? 14 : 12;
            Span = shortSandstone ? 28 : Last + (plaster || brick ? 11 : Bearing);
            CapTop = section == ArchSection.ShortSandstone || section == ArchSection.RoofSandstone
                || section == ArchSection.ColumnSandstone || section == ArchSection.BridgeStone
                || section == ArchSection.CourtStone || section == ArchSection.Fieldstone;
            Inner = plaster || brick ? 17 : Bearing;
            Spring = OnColumns ? 0 : shortSandstone ? 11.5f : plaster ? 9 : 11;
            switch (section)
            {
                case ArchSection.Brick: Crown = 18.5f; break;
                case ArchSection.BridgeStone: Crown = 17.5f; break;
                case ArchSection.CourtStone:
                case ArchSection.Fieldstone: Crown = 18.5f; break;
                case ArchSection.ShortSandstone: Crown = 16.5f; break;
                case ArchSection.ColumnSandstone: Crown = 9.5f; break;
                case ArchSection.Plaster:
                case ArchSection.RoofSandstone: Crown = separation == 1 ? 17.75f : 19.5f; break;
                default:
                    // The gap tiles have no lower wall. Their existing courses start at Z20, so the
                    // ellipse must reach that level at both ends of the gap.
                    float rise = ArchitecturalPlacement.Ellipse(Last, Start, Span);
                    Crown = Math.Max(22.5f, Spring + (ArchitecturalPlacement.CourseBase - Spring) / rise + .45f);
                    break;
            }
            // Divide the missing spandrel at an existing tile boundary.
            int split = ((separation + 1) / 2) * tile;
            OwnsSpandrel = separation > 1 && section != ArchSection.Sandstone && !separateCenter;
            LowerStart = OwnsSpandrel && offset == Last ? split - offset : 0;
            LowerEnd = OwnsSpandrel && offset == 0 ? split : tile;
        }

        /// <summary>The crown rises through the overhead course (Z20).</summary>
        public bool CrossesCourse
        {
            get { return Crown > ArchitecturalPlacement.CourseBase; }
        }

        /// <summary>The opening's half-ellipse at opening coordinate <paramref name="u" />, 0 at the springs, 1 at the crown.</summary>
        public float Ellipse(float u)
        {
            return ArchitecturalPlacement.Ellipse(u, Start, Span);
        }

        /// <summary>The intrados height at opening coordinate <paramref name="u" />.</summary>
        public float Height(float u)
        {
            return Spring + (Crown - Spring) * Ellipse(u);
        }
    }

    /// <summary>What a placed bridge arch piece becomes. Matches ClassicUO's PlacedBridgeArch.</summary>
    public enum BridgeArchKind : byte
    {
        /// <summary>Keep the authored model.</summary>
        Source = 0,
        /// <summary>A narrow bay after a post or matching arch: the lower piece of a BridgeStone opening.</summary>
        Arch = 1,
        /// <summary>The unsupported hook at the start of a repeated row becomes a 0x01D2 post.</summary>
        Post = 2
    }

    public readonly struct BridgePlacement
    {
        public readonly BridgeArchKind Kind;
        public readonly bool AlongY;
        /// <summary>The model to use: the wall material (0x01D0/0x01D1) for Arch, 0x01D2 for Post, else 0.</summary>
        public readonly ushort Graphic;
        /// <summary>The BridgeStone opening for Arch (offset 0, separation 0); default otherwise.</summary>
        public readonly ArchOpeningInfo Opening;

        public BridgePlacement(BridgeArchKind kind, bool alongY, ushort graphic, in ArchOpeningInfo opening)
        {
            Kind = kind;
            AlongY = alongY;
            Graphic = graphic;
            Opening = opening;
        }

        public static BridgePlacement Source(bool alongY)
        {
            return new BridgePlacement(BridgeArchKind.Source, alongY, 0, default(ArchOpeningInfo));
        }
    }

    /// <summary>
    ///     A bridge border rail beside a flight: the ramp it borders, the step from the rail to the
    ///     missing ramp cell (Cross), the flight's run axis (Run) and the Z rise per run step (Grade).
    /// </summary>
    public readonly struct RampBorder
    {
        public readonly ushort Ramp;
        public readonly int CrossX, CrossY, RunX, RunY, Grade;

        public RampBorder(ushort ramp, int crossX, int crossY, int runX, int runY, int grade)
        {
            Ramp = ramp;
            CrossX = crossX;
            CrossY = crossY;
            RunX = runX;
            RunY = runY;
            Grade = grade;
        }
    }

    /// <summary>What a classic sand-stone arch end draws. Matches ClassicUO's UseClassicSprite.</summary>
    public enum ArchSpriteUse : byte
    {
        /// <summary>Draw the joined model.</summary>
        Model = 0,
        /// <summary>Draw the original sprite.</summary>
        Classic = 1,
        /// <summary>
        ///     Draw the original sprite only while the overhead course (the out course) is drawn:
        ///     classic = !peeled(course) &amp;&amp; !cutaway(course).
        /// </summary>
        WhileCourseDrawn = 2
    }

    /// <summary>The tile a course bearing was found on and its vertical gap below the course.</summary>
    public readonly struct CourseBearing
    {
        public readonly bool Found;
        public readonly int X, Y, Z, Graphic, Gap;

        public CourseBearing(int x, int y, int z, int graphic, int gap)
        {
            Found = true;
            X = x;
            Y = y;
            Z = z;
            Graphic = graphic;
            Gap = gap;
        }
    }

    /// <summary>Whether the engine's model of a candidate bearing wall has a wall cross-section (IsBearingSection).</summary>
    public interface IBearingModelFilter
    {
        bool IsBearing(int graphic, bool south);
    }

    /// <summary>Accepts every candidate; for callers that check the model afterwards, and tests.</summary>
    public struct AnyBearingModel : IBearingModelFilter
    {
        public bool IsBearing(int graphic, bool south)
        {
            return true;
        }
    }

    public static class ArchitecturalPlacement
    {
        public const int Tile = 22;
        public const float CourseBase = 20;
        public const int CourseStep = 20;
        public const int MaxPlasterSeparation = 3;
        public const int MaxSandstoneSeparation = 6;
        public const int MaxGableSeparation = 2;
        public const int MaxColonnadeSeparation = 4;
        public const int MaxStoneSeparation = 3;
        public const int ColonnadeBandHeight = 10;
        public const ushort BridgePost = 0x01D2;
        public const int BearingRadius = 2;
        public const int BearingMinHeight = 10;
        public const int BearingMaxGap = 24;
        /// <summary>A deck's planks are a slab this deep under their Z.</summary>
        public const float DeckDepth = .25f;
        /// <summary>A support rising more than this above the deck is not under it (a post, a parapet).</summary>
        public const float DeckReach = 5;
        public const ushort PlasterSouthWall = 0x0136, PlasterEastWall = 0x0137;

        // ------------------------------------------------------------------ graphic classifiers

        public static bool IsSandstoneEnd(ushort graphic)
        {
            return graphic >= 0x016D && graphic <= 0x0170;
        }

        public static bool IsSandstoneCenter(ushort graphic)
        {
            return graphic == 0x0171 || graphic == 0x0172;
        }

        public static bool IsHalf(ushort graphic)
        {
            return graphic >= 0x013D && graphic <= 0x0140 || graphic >= 0x018A && graphic <= 0x0193
                || IsSandstoneEnd(graphic) || BrickWall(graphic) != 0 || CourtWall(graphic) != 0;
        }

        /// <summary>The plain wall a court sandstone (0x006E..0x0071) or fieldstone (0x0029..0x002C) arch half belongs to.</summary>
        public static ushort CourtWall(ushort graphic)
        {
            switch (graphic)
            {
                case 0x006E: case 0x0071: return 0x0057;
                case 0x006F: case 0x0070: return 0x0058;
                case 0x002A: case 0x002B: return 0x001B;
                case 0x0029: case 0x002C: return 0x001C;
                default: return 0;
            }
        }

        /// <summary>The overhead gable (0x0199/0x019A) and lintel (0x0165/0x0166) courses.</summary>
        public static bool IsCourse(ushort graphic)
        {
            return graphic == 0x0199 || graphic == 0x019A || graphic == 0x0165 || graphic == 0x0166;
        }

        public static bool IsPlasterHalf(ushort graphic)
        {
            return graphic >= 0x013D && graphic <= 0x0140;
        }

        /// <summary>Short sandstone halves: 1/2 the two halves along X, 3/4 along Y; 0 otherwise.</summary>
        public static int ShortSandstoneHalf(ushort graphic)
        {
            switch (graphic)
            {
                case 0x018C: case 0x018E: case 0x0193: return 1;
                case 0x018D: case 0x0192: return 2;
                case 0x018A: case 0x018F: case 0x0191: return 3;
                case 0x018B: case 0x0190: return 4;
                default: return 0;
            }
        }

        public static ushort BrickWall(ushort graphic)
        {
            switch (graphic)
            {
                case 0x0046: case 0x0049: return 0x0035;
                case 0x0047: case 0x0048: return 0x0034;
                default: return 0;
            }
        }

        public static ushort BrickMaterial(ushort graphic)
        {
            switch (graphic)
            {
                case 0x0053: return 0x0034;
                case 0x0054: return 0x0035;
                default: return BrickWall(graphic);
            }
        }

        public static ushort BrickSpandrelMaterial(ushort graphic)
        {
            switch (graphic)
            {
                case 0x004A: return 0x0034;
                case 0x004B: case 0x004C: return 0x0035;
                default: return 0;
            }
        }

        /// <summary>The brick courses 0x0053/0x0054 that a joined brick crown can replace.</summary>
        public static bool IsBrickCourse(ushort graphic)
        {
            return graphic == 0x0053 || graphic == 0x0054;
        }

        /// <summary>The run axis ClassicUO assigns an arch piece before neighbour checks (court/fieldstone halves refine it).</summary>
        public static bool ArchAlongY(ushort graphic)
        {
            ushort court = CourtWall(graphic);
            if (court != 0)
            {
                return court == 0x0057 || court == 0x001B;
            }

            return ShortSandstoneHalf(graphic) >= 3 || BrickWall(graphic) == 0x0035 || graphic == 0x019A
                || graphic == 0x0166 || graphic == 0x016E || graphic == 0x016F || graphic == 0x0171
                || graphic == 0x013D || graphic == 0x0140;
        }

        /// <summary>The plain wall whose cross-section a joined arch piece takes.</summary>
        public static ushort ArchMaterial(ushort graphic, bool alongY)
        {
            ushort court = CourtWall(graphic);
            if (court != 0) { return court; }
            ushort brick = BrickWall(graphic);
            if (brick != 0) { return brick; }
            return IsPlasterHalf(graphic)
                ? (alongY ? PlasterEastWall : PlasterSouthWall)
                : (alongY ? (ushort)0x015F : (ushort)0x0160);
        }

        internal static float Ellipse(float u, float start, float span)
        {
            float x = 2 * (u - start) / span - 1;
            float v = 1 - x * x;
            return (float)Math.Sqrt(v < 0 ? 0 : v);
        }

        // ------------------------------------------------------------------ arch openings

        /// <summary>
        ///     The opening a placed arch half, sandstone center or overhead course belongs to; false
        ///     when its neighbours do not complete one. <paramref name="brickEnabled" /> is ClassicUO's
        ///     UOHD_BRICK_ARCHES switch: without it no brick pair joins.
        /// </summary>
        public static bool TryResolveArch<TSource>(ref TSource source, in PlacedTile tile, bool brickEnabled,
            out ArchOpeningInfo opening) where TSource : struct, IColumnSource
        {
            opening = default(ArchOpeningInfo);
            ushort g = tile.Graphic;
            bool course = IsCourse(g);
            bool center = IsSandstoneCenter(g);
            if (!course && !center && !IsHalf(g)) { return false; }
            ushort brickWall = BrickWall(g);
            bool plaster = IsPlasterHalf(g);
            int shortHalf = ShortSandstoneHalf(g);
            bool east = ArchAlongY(g);
            int z = tile.Z;
            int course20 = (int)CourseBase;

            ushort material = CourtWall(g);
            if (material != 0)
            {
                bool leading = g == 0x006F || g == 0x0071 || g == 0x002B || g == 0x002C;
                bool court = material >= 0x0057;
                ushort mate;
                switch (material)
                {
                    case 0x0057: mate = (ushort)(leading ? 0x006E : 0x0071); break;
                    case 0x0058: mate = (ushort)(leading ? 0x0070 : 0x006F); break;
                    case 0x001B: mate = (ushort)(leading ? 0x002A : 0x002B); break;
                    default: mate = (ushort)(leading ? 0x0029 : 0x002C); break;
                }
                // A long opening needs a continuous course over the intervening tiles. Never carry
                // the arch through a wall or an empty street.
                ushort band = (ushort)(court ? (east ? 0x006A : 0x0069) : (east ? 0x0032 : 0x0031));
                int rise = Has(ref source, tile, east, 0, z + 21, band) ? 21 : 20;
                for (int distance = 1; distance <= MaxStoneSeparation; ++distance)
                {
                    int step = leading ? distance : -distance;
                    if (Has(ref source, tile, east, step, z, mate))
                    {
                        opening = new ArchOpeningInfo(east, leading ? 0 : distance * Tile, distance,
                            court ? ArchSection.CourtStone : ArchSection.Fieldstone, false, rise);
                        return true;
                    }
                    if (!Has(ref source, tile, east, step, z + rise, band) || HasWall(ref source, tile, east, step, z, 0))
                    {
                        break;
                    }
                }
                return false;
            }

            if (shortHalf != 0)
            {
                bool firstHalf = (shortHalf & 1) != 0;
                int other = firstHalf ? shortHalf + 1 : shortHalf - 1;
                int delta = firstHalf ? 1 : -1;
                var probe = new ShortHalfProbe(z, other);
                if (!Scan(ref source, Along(tile, east, delta, true), Along(tile, east, delta, false), ref probe))
                {
                    return false;
                }
                int bearing = firstHalf ? 1 : 0;
                bool carved = (firstHalf ? g : probe.Graphic) == 0x018E;
                bool column = carved && Has(ref source, tile, east, bearing, z - course20, 0x0194);
                // Trinsic ends its carved arcade on a square post with the same capital footprint
                // as the neighbouring shafts.
                bool endPost = carved && Has(ref source, tile, east, bearing, z - course20, 0x0161)
                    && Has(ref source, tile, east, bearing - 2, z - course20, 0x0194);
                opening = new ArchOpeningInfo(east, firstHalf ? 0 : Tile, 1,
                    column || endPost ? ArchSection.ColumnSandstone : ArchSection.ShortSandstone);
                return true;
            }

            if (brickWall != 0)
            {
                int slot = g == 0x0047 || g == 0x0049 ? 0 : 2;
                if (!HasBrickPair(ref source, tile, east, slot, z, brickEnabled)) { return false; }
                opening = new ArchOpeningInfo(east, slot * Tile, 2, ArchSection.Brick);
                return true;
            }

            ushort left = plaster ? (east ? (ushort)0x0140 : (ushort)0x013E) : (east ? (ushort)0x016F : (ushort)0x0170);
            ushort right = plaster ? (east ? (ushort)0x013D : (ushort)0x013F) : (east ? (ushort)0x016E : (ushort)0x016D);
            if (center || IsSandstoneEnd(g))
            {
                int slot = center ? 1 : g == left ? 0 : 2;
                ushort middle = east ? (ushort)0x0171 : (ushort)0x0172;
                // An authored sandstone center takes precedence over any inferred span.
                if ((slot == 0 || Has(ref source, tile, east, -slot, z, left))
                    && (slot == 1 || Has(ref source, tile, east, 1 - slot, z, middle))
                    && (slot == 2 || Has(ref source, tile, east, 2 - slot, z, right)))
                {
                    opening = new ArchOpeningInfo(east, slot * Tile, 2, ArchSection.RoofSandstone, true);
                    return true;
                }
                if (center) { return false; }
            }

            if (plaster)
            {
                int from = g == left ? 0 : 1;
                int to = g == left ? 0 : MaxPlasterSeparation;
                for (int slot = from; slot <= to; slot++)
                {
                    if (!Has(ref source, tile, east, -slot, z, left)) { continue; }
                    for (int step = 1; step <= MaxPlasterSeparation; step++)
                    {
                        int delta = step - slot;
                        if (Has(ref source, tile, east, delta, z, right))
                        {
                            if (slot == 0 || slot == step)
                            {
                                opening = new ArchOpeningInfo(east, slot * Tile, step, ArchSection.Plaster);
                                return true;
                            }
                            break;
                        }
                        // Span empty columns only where a drawn wall course above shows that these
                        // pieces belong to the same entrance.
                        if (HasWall(ref source, tile, east, delta, z, 0)
                            || !HasWall(ref source, tile, east, delta, z + course20, 0))
                        {
                            break;
                        }
                    }
                }
                return false;
            }

            ushort gable = east ? (ushort)0x019A : (ushort)0x0199;
            ushort lintel = east ? (ushort)0x0166 : (ushort)0x0165;
            int baseZ = course ? z - course20 : z;
            int maxSlot = course || g == right ? MaxSandstoneSeparation : 0;
            int first = g == right ? 2 : 0;
            for (int slot = first; slot <= maxSlot; slot++)
            {
                if (!Has(ref source, tile, east, -slot, baseZ, left)) { continue; }
                int bandZ = baseZ + course20;
                ushort band = Has(ref source, tile, east, -slot, bandZ, lintel) ? lintel : gable;
                if (course && g != band) { continue; }
                // The thin gable courses only cover the three-tile form. Wider openings need the
                // taller sandstone course to contain the crown.
                int limit = band == gable ? MaxGableSeparation : MaxSandstoneSeparation;
                for (int step = 0; step <= limit; step++)
                {
                    int delta = step - slot;
                    if (!Has(ref source, tile, east, delta, bandZ, band)) { break; }
                    if (step == 0) { continue; }
                    if (Has(ref source, tile, east, delta, baseZ, right))
                    {
                        if (step >= 2 && slot <= step && (course || g == left || slot == step))
                        {
                            opening = new ArchOpeningInfo(east, slot * Tile, step,
                                step == 2 ? ArchSection.RoofSandstone : ArchSection.Sandstone);
                            return true;
                        }
                        break;
                    }
                    if (HasWall(ref source, tile, east, delta, baseZ, 0)) { break; }
                }
            }

            // Open colonnades and covered walks can have no masonry course. The two ends own the
            // spandrel and meet at an existing tile seam.
            if (!course)
            {
                bool firstHalf = g == left;
                int direction = firstHalf ? 1 : -1;
                int bandZ = baseZ + course20;
                for (int step = 1; step <= MaxColonnadeSeparation; step++)
                {
                    int delta = step * direction;
                    if (Has(ref source, tile, east, delta, baseZ, firstHalf ? right : left))
                    {
                        // An interrupted or mixed masonry band is authored separately and must keep
                        // its original footprint.
                        if (step >= 2 && !HasWall(ref source, tile, east, 0, bandZ, ColonnadeBandHeight)
                            && !HasWall(ref source, tile, east, delta, bandZ, ColonnadeBandHeight))
                        {
                            opening = new ArchOpeningInfo(east, firstHalf ? 0 : step * Tile, step, ArchSection.RoofSandstone);
                            return true;
                        }
                        break;
                    }
                    if (HasWall(ref source, tile, east, delta, baseZ, 0)
                        || HasWall(ref source, tile, east, delta, bandZ, ColonnadeBandHeight))
                    {
                        break;
                    }
                }
            }
            return false;
        }

        /// <summary>
        ///     A brick arch pair one storey (20) below <paramref name="wall" />, in any of its three slots:
        ///     the upper spandrel bricks (BrickSpandrelMaterial) then take the plain wall.
        /// </summary>
        public static bool HasBrickPairBelow<TSource>(ref TSource source, in PlacedTile wall, bool east, bool brickEnabled)
            where TSource : struct, IColumnSource
        {
            int z = wall.Z - (int)CourseBase;
            for (int slot = 0; slot <= 2; slot++)
            {
                if (HasBrickPair(ref source, wall, east, slot, z, brickEnabled)) { return true; }
            }
            return false;
        }

        /// <summary>
        ///     A short brick course (0x0053/0x0054) overlapping a joined brick crown and the storey above
        ///     it is replaced (drawn empty). Freestanding coping keeps its own art.
        /// </summary>
        public static bool ReplacesBrickCourse<TSource>(ref TSource source, in PlacedTile course, bool brickEnabled)
            where TSource : struct, IColumnSource
        {
            if (!IsBrickCourse(course.Graphic)) { return false; }
            bool east = course.Graphic == 0x0054;
            var probe = new BrickCoverProbe(course.Z + 1, BrickMaterial(course.Graphic));
            return Scan(ref source, course.X, course.Y, ref probe)
                && HasBrickPair(ref source, course, east, 1, course.Z - 19, brickEnabled);
        }

        /// <summary>
        ///     The two-tile brick pair through slot <paramref name="slot" /> (0 start, 1 the clear
        ///     midpoint, 2 end) of an opening whose pieces stand at <paramref name="z" />: start and end
        ///     halves in place and no wall or door in the middle.
        /// </summary>
        public static bool HasBrickPair<TSource>(ref TSource source, in PlacedTile tile, bool east, int slot, int z,
            bool brickEnabled) where TSource : struct, IColumnSource
        {
            if (!brickEnabled) { return false; }
            ushort start = east ? (ushort)0x0049 : (ushort)0x0047;
            ushort end = east ? (ushort)0x0046 : (ushort)0x0048;
            return Has(ref source, tile, east, -slot, z, start) && Has(ref source, tile, east, 2 - slot, z, end)
                && !HasWall(ref source, tile, east, 1 - slot, z, 0);
        }

        /// <summary>
        ///     Whether a classic sandstone end or center draws its original sprite. For WhileCourseDrawn,
        ///     <paramref name="course" /> is the gable/lintel course above the opening's middle tile.
        /// </summary>
        public static ArchSpriteUse ResolveSpriteUse<TSource>(ref TSource source, in PlacedTile tile, bool brickEnabled,
            out PlacedTile course) where TSource : struct, IColumnSource
        {
            course = default(PlacedTile);
            ushort g = tile.Graphic;
            if (IsSandstoneCenter(g)) { return ArchSpriteUse.Classic; }
            if (!IsSandstoneEnd(g)) { return ArchSpriteUse.Model; }
            ArchOpeningInfo arch;
            if (!TryResolveArch(ref source, tile, brickEnabled, out arch)) { return ArchSpriteUse.Classic; }
            if (!arch.StoreySandstone) { return ArchSpriteUse.Model; }
            if (!arch.OwnsSpandrel) { return ArchSpriteUse.Classic; }
            // With the upper course drawn, the two original sprites and the course make the authored
            // silhouette. When it is lifted, the arch needs the stone over its opening.
            int middle = arch.Offset == 0 ? 1 : -1;
            int x = tile.X + (arch.AlongY ? 0 : middle), y = tile.Y + (arch.AlongY ? middle : 0);
            var probe = new CourseProbe(tile.Z + (int)CourseBase, arch.AlongY ? (ushort)0x0166 : (ushort)0x0165,
                arch.AlongY ? (ushort)0x019A : (ushort)0x0199);
            if (!Scan(ref source, x, y, ref probe)) { return ArchSpriteUse.Classic; }
            course = new PlacedTile(x, y, probe.Z, probe.Graphic, probe.Flags);
            return ArchSpriteUse.WhileCourseDrawn;
        }

        // ------------------------------------------------------------------ bridges

        /// <summary>Ilshenar bridge arch pieces whose terminal half builders used as a whole narrow bay.</summary>
        public static bool IsBridgeArch(ushort graphic)
        {
            return graphic == 0x01D7 || graphic == 0x01D9 || graphic == 0x01DD || graphic == 0x01DF;
        }

        public static bool BridgeAlongY(ushort graphic)
        {
            return graphic == 0x01D9 || graphic == 0x01DD;
        }

        /// <summary>The leading halves of authored two-part bridge openings.</summary>
        public static bool IsBridgeArchStart(ushort graphic)
        {
            return graphic == 0x01D6 || graphic == 0x01D8 || graphic == 0x01DC || graphic == 0x01DE;
        }

        /// <summary>
        ///     A bridge arch piece after a post or a matching-axis arch is a narrow BridgeStone bay.
        ///     One that only precedes another starts a repeated row: its hook becomes a post, unless it
        ///     ends an authored pair. Everything else keeps its model.
        /// </summary>
        public static BridgePlacement ResolveBridgeArch<TSource>(ref TSource source, in PlacedTile tile)
            where TSource : struct, IColumnSource
        {
            bool alongY = BridgeAlongY(tile.Graphic);
            if (!IsBridgeArch(tile.Graphic)) { return BridgePlacement.Source(alongY); }
            var before = new BridgeProbe(tile.Z, alongY, true);
            if (Scan(ref source, Along(tile, alongY, -1, true), Along(tile, alongY, -1, false), ref before))
            {
                return new BridgePlacement(BridgeArchKind.Arch, alongY, alongY ? (ushort)0x01D1 : (ushort)0x01D0,
                    new ArchOpeningInfo(alongY, 0, 0, ArchSection.BridgeStone));
            }
            var after = new BridgeProbe(tile.Z, alongY, false);
            if (Scan(ref source, Along(tile, alongY, 1, true), Along(tile, alongY, 1, false), ref after))
            {
                // Drop only the unsupported hook. Do not replace the end of an authored pair.
                var pair = new BridgeStartProbe(tile.Z);
                if (Scan(ref source, Along(tile, alongY, -1, true), Along(tile, alongY, -1, false), ref pair))
                {
                    return BridgePlacement.Source(alongY);
                }
                return new BridgePlacement(BridgeArchKind.Post, alongY, BridgePost, default(ArchOpeningInfo));
            }
            return BridgePlacement.Source(alongY);
        }

        /// <summary>The bridge rails beside a flight whose missing ramp tile can be repaired, with all eight mappings.</summary>
        public static bool TryGetRampBorder(ushort graphic, out RampBorder border)
        {
            switch (graphic)
            {
                case 0x087E: border = new RampBorder(0x087A, 0, -1, 1, 0, -5); return true;
                case 0x087F: border = new RampBorder(0x087A, 0, 1, 1, 0, -5); return true;
                case 0x0882: border = new RampBorder(0x087C, 0, 1, 1, 0, 5); return true;
                case 0x0883: border = new RampBorder(0x087C, 0, -1, 1, 0, 5); return true;
                case 0x0884: border = new RampBorder(0x087B, -1, 0, 0, 1, -5); return true;
                case 0x0885: border = new RampBorder(0x087B, 1, 0, 0, 1, -5); return true;
                case 0x0888: border = new RampBorder(0x087D, 1, 0, 0, 1, 5); return true;
                case 0x0889: border = new RampBorder(0x087D, -1, 0, 0, 1, 5); return true;
                default: border = default(RampBorder); return false;
            }
        }

        /// <summary>A missing ramp is repaired only on a loaded, empty cell with an inward ramp and a continuing one.</summary>
        public static bool CanFillRamp(bool loaded, bool empty, bool inward, bool continuation)
        {
            return loaded && empty && inward && continuation;
        }

        /// <summary>
        ///     Whether <paramref name="rail" /> borders a missing ramp cell to repair: the cell beside it
        ///     (rail + Cross) has land and no static, multi or item; the next cell inward holds the ramp
        ///     at the rail's Z; and the run holds the ramp one grade down or up. The repair copies the
        ///     ramp's model offset by (CrossX, CrossY) tiles from the rail.
        /// </summary>
        public static bool TryResolveRampFill<TSource>(ref TSource source, in PlacedTile rail, out RampBorder border)
            where TSource : struct, IColumnSource
        {
            if (!TryGetRampBorder(rail.Graphic, out border)) { return false; }
            int x = rail.X + border.CrossX, y = rail.Y + border.CrossY;
            TileColumn head;
            if (!source.TryGetColumn(x, y, out head)) { return false; }
            var occupied = new OccupiedProbe();
            source.Visit(head, ColumnPass.Placement, ref occupied);
            bool inward = HasAt(ref source, x + border.CrossX, y + border.CrossY, rail.Z, border.Ramp);
            bool continuation = HasAt(ref source, x - border.RunX, y - border.RunY, rail.Z - border.Grade, border.Ramp)
                || HasAt(ref source, x + border.RunX, y + border.RunY, rail.Z + border.Grade, border.Ramp);
            return CanFillRamp(head.HasLand, !occupied.Found, inward, continuation);
        }

        /// <summary>
        ///     The model-space Z at which a support placed at <paramref name="supportZ" />, whose model
        ///     reaches <paramref name="top" />, is cut under a floor at <paramref name="floorZ" />; false
        ///     when the floor is not on it.
        /// </summary>
        public static bool TryDeckCut(int supportZ, float top, int floorZ, out float cut)
        {
            float under = floorZ - supportZ - DeckDepth;
            cut = under;
            if (floorZ > supportZ && top > under && top - (floorZ - supportZ) <= DeckReach) { return true; }
            cut = 0;
            return false;
        }

        /// <summary>
        ///     A bridge support (Bridge, not Wall) cut at the underside of the lowest deck it carries:
        ///     a thin (height 3 or less) surface on its tile that is no bridge, wall or roof. Statics,
        ///     multi components and ground items count; <paramref name="top" /> is the model's highest Z.
        /// </summary>
        public static bool TryResolveSupportCut<TSource>(ref TSource source, in PlacedTile support, float top, out float cut)
            where TSource : struct, IColumnSource
        {
            cut = 0;
            if ((support.Flags & TileItemFlags.Bridge) == 0 || (support.Flags & TileItemFlags.Wall) != 0) { return false; }
            var probe = new DeckProbe(support.Z, top);
            if (!Scan(ref source, support.X, support.Y, ref probe)) { return false; }
            cut = probe.Cut;
            return true;
        }

        // ------------------------------------------------------------------ course bearings

        /// <summary>The short courses (0x0197..0x019A, 0x01B1..0x01B4) aligned to the wall below them.</summary>
        public static bool IsAlignedCourse(ushort graphic)
        {
            return graphic >= 0x0197 && graphic <= 0x019A || graphic >= 0x01B1 && graphic <= 0x01B4;
        }

        public static bool CourseFacesSouth(ushort graphic)
        {
            return graphic == 0x0197 || graphic == 0x0199 || graphic == 0x01B1 || graphic == 0x01B3;
        }

        /// <summary>
        ///     The wall or window a short course rests on: within 2 tiles along its run (nearest ring
        ///     first), below it, at least 10 high, with a vertical gap of 0..24, the smallest gap in the
        ///     first ring that has one. <paramref name="filter" /> checks the candidate's model section.
        /// </summary>
        public static bool TryFindCourseBearing<TSource, TFilter>(ref TSource source, in PlacedTile course, ref TFilter filter,
            out CourseBearing bearing) where TSource : struct, IColumnSource where TFilter : struct, IBearingModelFilter
        {
            bool south = CourseFacesSouth(course.Graphic);
            var probe = new BearingProbe<TFilter>(course.Z, south, filter);
            for (int radius = 0; radius <= BearingRadius && !probe.Found; radius++)
            {
                for (int step = -radius; step <= radius; step++)
                {
                    if (Math.Abs(step) != radius) { continue; }
                    probe.X = course.X + (south ? step : 0);
                    probe.Y = course.Y + (south ? 0 : step);
                    TileColumn column;
                    if (source.TryGetColumn(probe.X, probe.Y, out column))
                    {
                        source.Visit(column, ColumnPass.Placement, ref probe);
                    }
                }
            }
            filter = probe.Filter;
            bearing = probe.Found ? new CourseBearing(probe.BestX, probe.BestY, probe.BestZ, probe.BestGraphic, probe.Best)
                : default(CourseBearing);
            return probe.Found;
        }

        /// <summary>A bearing model's cross-section is 4..12 thick and runs at least 20.</summary>
        public static bool IsBearingSection(float crossLo, float crossHi, float runLo, float runHi)
        {
            return crossHi - crossLo >= 4 && crossHi - crossLo <= 12 && runHi - runLo >= 20;
        }

        /// <summary>How far a course moves across its run onto its bearing; false for under 0.001 or over 22.</summary>
        public static bool TryBearingShift(float sourceCrossLo, float bearingCrossLo, out float delta)
        {
            delta = bearingCrossLo - sourceCrossLo;
            if (Math.Abs(delta) < .001f || Math.Abs(delta) > 22) { delta = 0; return false; }
            return true;
        }

        // ------------------------------------------------------------------ scanning

        private static bool IsMasonry(in TileItemSample s)
        {
            return !s.IsIgnored && (s.Kind == TileItemKind.Static || s.Kind == TileItemKind.Multi);
        }

        private static int Along(in PlacedTile tile, bool alongY, int delta, bool x)
        {
            return x ? tile.X + (alongY ? 0 : delta) : tile.Y + (alongY ? delta : 0);
        }

        private static bool Scan<TSource, TProbe>(ref TSource source, int x, int y, ref TProbe probe)
            where TSource : struct, IColumnSource where TProbe : struct, ITileVisitor, IFound
        {
            TileColumn column;
            if (!source.TryGetColumn(x, y, out column)) { return false; }
            source.Visit(column, ColumnPass.Placement, ref probe);
            return probe.Found;
        }

        private static bool Has<TSource>(ref TSource source, in PlacedTile tile, bool east, int delta, int z, ushort graphic)
            where TSource : struct, IColumnSource
        {
            return HasAt(ref source, Along(tile, east, delta, true), Along(tile, east, delta, false), z, graphic);
        }

        private static bool HasAt<TSource>(ref TSource source, int x, int y, int z, ushort graphic)
            where TSource : struct, IColumnSource
        {
            var probe = new GraphicProbe(z, graphic);
            return Scan(ref source, x, y, ref probe);
        }

        private static bool HasWall<TSource>(ref TSource source, in PlacedTile tile, bool east, int delta, int z, int minimumHeight)
            where TSource : struct, IColumnSource
        {
            var probe = new WallProbe(z, minimumHeight);
            return Scan(ref source, Along(tile, east, delta, true), Along(tile, east, delta, false), ref probe);
        }

        private interface IFound
        {
            bool Found { get; }
        }

        private struct GraphicProbe : ITileVisitor, IFound
        {
            private readonly int _z, _graphic;
            public bool Found { get; private set; }

            public GraphicProbe(int z, int graphic) : this()
            {
                _z = z;
                _graphic = graphic;
            }

            public bool Visit(in TileItemSample s)
            {
                if (IsMasonry(s) && s.BaseZ == _z && s.Graphic == _graphic) { Found = true; return false; }
                return true;
            }
        }

        // A door, or a wall at least the given tiledata height.
        private struct WallProbe : ITileVisitor, IFound
        {
            private readonly int _z, _minimumHeight;
            public bool Found { get; private set; }

            public WallProbe(int z, int minimumHeight) : this()
            {
                _z = z;
                _minimumHeight = minimumHeight;
            }

            public bool Visit(in TileItemSample s)
            {
                if (IsMasonry(s) && s.BaseZ == _z && (s.IsDoor || s.IsWall && s.RawHeight >= _minimumHeight))
                {
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        private struct ShortHalfProbe : ITileVisitor, IFound
        {
            private readonly int _z, _half;
            public ushort Graphic;
            public bool Found { get; private set; }

            public ShortHalfProbe(int z, int half) : this()
            {
                _z = z;
                _half = half;
            }

            public bool Visit(in TileItemSample s)
            {
                if (IsMasonry(s) && s.BaseZ == _z && s.Graphic >= 0 && s.Graphic <= ushort.MaxValue
                    && ShortSandstoneHalf((ushort)s.Graphic) == _half)
                {
                    Graphic = (ushort)s.Graphic;
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        private struct BrickCoverProbe : ITileVisitor, IFound
        {
            private readonly int _z;
            private readonly ushort _material;
            public bool Found { get; private set; }

            public BrickCoverProbe(int z, ushort material) : this()
            {
                _z = z;
                _material = material;
            }

            public bool Visit(in TileItemSample s)
            {
                if (IsMasonry(s) && s.BaseZ == _z && s.Graphic >= 0 && s.Graphic <= ushort.MaxValue
                    && (s.Graphic == _material || BrickSpandrelMaterial((ushort)s.Graphic) == _material))
                {
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        private struct CourseProbe : ITileVisitor, IFound
        {
            private readonly ushort _band, _gable;
            public int Z;
            public ushort Graphic;
            public TileItemFlags Flags;
            public bool Found { get; private set; }

            public CourseProbe(int z, ushort band, ushort gable) : this()
            {
                Z = z;
                _band = band;
                _gable = gable;
            }

            public bool Visit(in TileItemSample s)
            {
                if (IsMasonry(s) && s.BaseZ == Z && (s.Graphic == _band || s.Graphic == _gable))
                {
                    Graphic = (ushort)s.Graphic;
                    Flags = s.Flags;
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        private struct BridgeProbe : ITileVisitor, IFound
        {
            private readonly int _z;
            private readonly bool _alongY, _allowPost;
            public bool Found { get; private set; }

            public BridgeProbe(int z, bool alongY, bool allowPost) : this()
            {
                _z = z;
                _alongY = alongY;
                _allowPost = allowPost;
            }

            public bool Visit(in TileItemSample s)
            {
                if (!IsMasonry(s) || s.BaseZ != _z || s.Graphic < 0 || s.Graphic > ushort.MaxValue) { return true; }
                ushort g = (ushort)s.Graphic;
                if (_allowPost && g == BridgePost || IsBridgeArch(g) && BridgeAlongY(g) == _alongY)
                {
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        private struct BridgeStartProbe : ITileVisitor, IFound
        {
            private readonly int _z;
            public bool Found { get; private set; }

            public BridgeStartProbe(int z) : this()
            {
                _z = z;
            }

            public bool Visit(in TileItemSample s)
            {
                if (IsMasonry(s) && s.BaseZ == _z && s.Graphic >= 0 && s.Graphic <= ushort.MaxValue
                    && IsBridgeArchStart((ushort)s.Graphic))
                {
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        // Any static, multi component or item (not a mobile) makes a ramp cell occupied.
        private struct OccupiedProbe : ITileVisitor, IFound
        {
            public bool Found { get; private set; }

            public bool Visit(in TileItemSample s)
            {
                if (!s.Destroyed && s.Kind != TileItemKind.Mobile && (s.Flags & TileItemFlags.Ignored) == 0)
                {
                    Found = true;
                    return false;
                }
                return true;
            }
        }

        private struct DeckProbe : ITileVisitor, IFound
        {
            private readonly int _supportZ;
            private readonly float _top;
            public float Cut;
            public bool Found { get; private set; }

            public DeckProbe(int supportZ, float top) : this()
            {
                _supportZ = supportZ;
                _top = top;
            }

            public bool Visit(in TileItemSample s)
            {
                if (s.IsIgnored || (s.Flags & TileItemFlags.OutOfRange) != 0) { return true; }
                bool placed = s.Kind == TileItemKind.Static || s.Kind == TileItemKind.Multi
                    || s.Kind == TileItemKind.Item && (s.Flags & (TileItemFlags.Parented | TileItemFlags.MultiRoot)) == 0;
                if (!placed || !s.IsSurface || s.IsBridge || s.IsWall || s.IsRoof || s.RawHeight > 3) { return true; }
                float c;
                if (TryDeckCut(_supportZ, _top, s.BaseZ, out c) && (!Found || c < Cut))
                {
                    Cut = c;
                    Found = true;
                }
                return true;
            }
        }

        private struct BearingProbe<TFilter> : ITileVisitor where TFilter : struct, IBearingModelFilter
        {
            private readonly int _z;
            private readonly bool _south;
            public TFilter Filter;
            public int X, Y;
            public int Best, BestX, BestY, BestZ, BestGraphic;
            public bool Found;

            public BearingProbe(int z, bool south, TFilter filter) : this()
            {
                _z = z;
                _south = south;
                Filter = filter;
                Best = int.MaxValue;
            }

            public bool Visit(in TileItemSample s)
            {
                if (s.IsIgnored || s.BaseZ >= _z) { return true; }
                int gap = _z - s.BaseZ - s.RawHeight;
                if (!(s.IsWall || s.Has(TileItemFlags.Window)) || s.RawHeight < BearingMinHeight
                    || gap < 0 || gap > BearingMaxGap || gap >= Best)
                {
                    return true;
                }
                if (!Filter.IsBearing(s.Graphic, _south)) { return true; }
                Best = gap;
                BestX = X;
                BestY = Y;
                BestZ = s.BaseZ;
                BestGraphic = s.Graphic;
                Found = true;
                return true;
            }
        }
    }
}
