// SPDX-License-Identifier: BSD-2-Clause
// Placement of modular furniture models (beds, spinning wheels) and the bed edge a figure sits on.
// Pure C# 7.3, no dependencies. Bed metadata (axis, centre offsets, foot pieces) comes from the
// caller as plain values; this file does not reference Uohd.BedPose. Values match ClassicUO's
// WorldModelFurnitureJoins, WorldModelBedPlacement, WorldModelWheelPlacement and Mobile.BedPose.
using System;

namespace Uohd.WorldModels
{
    /// <summary>An axis-aligned box in model space (fine units in X/Y, UO Z). Immutable.</summary>
    public readonly struct Bounds3
    {
        public readonly float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        public Bounds3(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
        {
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
        }

        public static Bounds3 Empty
        {
            get
            {
                return new Bounds3(float.MaxValue, float.MaxValue, float.MaxValue,
                    float.MinValue, float.MinValue, float.MinValue);
            }
        }

        public bool IsEmpty
        {
            get { return MaxX < MinX || MaxY < MinY || MaxZ < MinZ; }
        }

        /// <summary>A placed object's long axis: X when its X extent exceeds its Y extent.</summary>
        public bool AlongX
        {
            get { return MaxX - MinX > MaxY - MinY; }
        }

        public Bounds3 Include(float x, float y, float z)
        {
            return new Bounds3(Math.Min(MinX, x), Math.Min(MinY, y), Math.Min(MinZ, z),
                Math.Max(MaxX, x), Math.Max(MaxY, y), Math.Max(MaxZ, z));
        }
    }

    /// <summary>
    ///     Room along one axis. Start..End is the object's own extent (beds measure it from their
    ///     seam, so it begins at 0..0); Near..Far is where walls leave it room (+/- infinity when open).
    /// </summary>
    public readonly struct ClearanceInterval
    {
        public readonly float Start, End, Near, Far;

        public ClearanceInterval(float start, float end, float near, float far)
        {
            Start = start;
            End = end;
            Near = near;
            Far = far;
        }

        public static ClearanceInterval Open
        {
            get { return new ClearanceInterval(0f, 0f, float.NegativeInfinity, float.PositiveInfinity); }
        }

        /// <summary>Extends the object's extent by one model vertex coordinate along the axis.</summary>
        public ClearanceInterval IncludeExtent(float at)
        {
            return new ClearanceInterval(Math.Min(Start, at), Math.Max(End, at), Near, Far);
        }

        /// <summary>
        ///     A bed's end wall vertex, relative to the bed's centre: beyond the head (below -11) it
        ///     limits Near to the nearest such vertex, beyond the foot (above 11) Far.
        /// </summary>
        public ClearanceInterval WithBedWall(float at)
        {
            float near = at < -FurniturePlacement.HalfTile ? Math.Max(Near, at) : Near;
            float far = at > FurniturePlacement.HalfTile ? Math.Min(Far, at) : Far;
            return new ClearanceInterval(Start, End, near, far);
        }

        /// <summary>
        ///     A wall spanning <paramref name="min" />..<paramref name="max" /> along a wheel's axis,
        ///     relative to its tile start: its inside face, half a unit of trim away, bounds the wheel.
        ///     A wall on the positive edge of the wheel's own tile counts.
        /// </summary>
        public ClearanceInterval WithWheelWall(float min, float max)
        {
            float near = max <= FurniturePlacement.HalfTile ? Math.Max(Near, max + FurniturePlacement.Gap) : Near;
            float far = min >= FurniturePlacement.HalfTile ? Math.Min(Far, min - FurniturePlacement.Gap) : Far;
            return new ClearanceInterval(Start, End, near, far);
        }

        /// <summary>A wheel on the next tile: each keeps its own tile, independent of draw order.</summary>
        public ClearanceInterval WithAdjacentWheel(int subOffset)
        {
            return new ClearanceInterval(Start, End,
                Math.Max(Near, FurniturePlacement.Gap - subOffset),
                Math.Min(Far, FurniturePlacement.Tile - FurniturePlacement.Gap - subOffset));
        }
    }

    /// <summary>A uniform scale then an offset applied to every vertex of a placed model.</summary>
    public readonly struct PlacementFit
    {
        public readonly float Scale, OffsetX, OffsetY, OffsetZ;

        public PlacementFit(float scale, float offsetX, float offsetY, float offsetZ)
        {
            Scale = scale;
            OffsetX = offsetX;
            OffsetY = offsetY;
            OffsetZ = offsetZ;
        }

        public static PlacementFit Identity
        {
            get { return new PlacementFit(1f, 0f, 0f, 0f); }
        }

        public bool IsIdentity
        {
            get { return Scale == 1f && OffsetX == 0f && OffsetY == 0f && OffsetZ == 0f; }
        }
    }

    /// <summary>
    ///     A body near one bed component. Dx/Dy: fine offset of the body from the component's tile
    ///     centre (<c>(X - bedX) * 22 + SubX - bedSubX</c>); Dz: body Z minus bed Z. AlongX and
    ///     IsFootPiece describe the component (BedDefinition). Pressed: the component's footprint is
    ///     within FurniturePlacement.BodyContactRadius of the body. PieceOnNegativeSide /
    ///     PieceOnPositiveSide: another component of the same axis within 1 Z on the neighbouring
    ///     tile across the bed toward -/+.
    /// </summary>
    public readonly struct BedContactInput
    {
        public readonly int Dx, Dy, Dz;
        public readonly bool AlongX, IsFootPiece;
        public readonly byte Heading;
        public readonly bool Pressed, PieceOnNegativeSide, PieceOnPositiveSide;

        public BedContactInput(int dx, int dy, int dz, bool alongX, bool isFootPiece, byte heading, bool pressed,
            bool pieceOnNegativeSide, bool pieceOnPositiveSide)
        {
            Dx = dx;
            Dy = dy;
            Dz = dz;
            AlongX = alongX;
            IsFootPiece = isFootPiece;
            Heading = heading;
            Pressed = pressed;
            PieceOnNegativeSide = pieceOnNegativeSide;
            PieceOnPositiveSide = pieceOnPositiveSide;
        }
    }

    public enum BedContactKind : byte
    {
        None = 0,
        Side = 1,
        Foot = 2
    }

    /// <summary>Where a body sits on a bed edge: the edge, the seated facing (away from the bed) and the side sign.</summary>
    public readonly struct BedContact
    {
        public readonly BedContactKind Kind;
        public readonly byte Facing;
        public readonly int Side;

        public BedContact(BedContactKind kind, byte facing, int side)
        {
            Kind = kind;
            Facing = facing;
            Side = side;
        }

        public static BedContact None
        {
            get { return new BedContact(BedContactKind.None, 0, 0); }
        }

        public bool IsSitting
        {
            get { return Kind != BedContactKind.None; }
        }

        public bool OnFoot
        {
            get { return Kind == BedContactKind.Foot; }
        }
    }

    public static class FurniturePlacement
    {
        public const int Tile = 22;
        public const int HalfTile = 11;
        /// <summary>Half a fine unit of trim left between a placed model and a wall.</summary>
        public const float Gap = 0.5f;
        /// <summary>Body radius 6 plus one ordinary 6-unit step: the next step toward the bed would collide.</summary>
        public const int BodyContactRadius = 12;
        /// <summary>A body is clear of a bed with no bed cell within 10.5 units: 11 or more.</summary>
        public const int ClearanceRadius = 10;
        public const int SideThreshold = 11;
        public const int FootThreshold = 11;
        /// <summary>Within 67.5 degrees: a body that walked into the bed, not one passing alongside it.</summary>
        public const int FacingTolerance = 3;
        public const int VerticalTolerance = 4;
        public const float BedCenterTolerance = 0.15f;
        public const int BedHeightTolerance = 1;
        public const float SeatAboveOrigin = 3.4f;
        public const float SeatLengthRange = 4f;

        // ------------------------------------------------------------------ bed pieces

        /// <summary>
        ///     The two bed pairs sharing original sprites (0x0A5A/0x0A5B, 0x0A64/0x0A65): the mate
        ///     graphic and the X step toward it. False for every other graphic.
        /// </summary>
        public static bool TryGetAmbiguousBedMate(ushort graphic, out ushort mate, out int step)
        {
            switch (graphic)
            {
                case 0x0A5A: mate = 0x0A5B; step = -1; return true;
                case 0x0A5B: mate = 0x0A5A; step = 1; return true;
                case 0x0A64: mate = 0x0A65; step = 1; return true;
                case 0x0A65: mate = 0x0A64; step = -1; return true;
                default: mate = 0; step = 0; return false;
            }
        }

        /// <summary>
        ///     Whether an ambiguous bed piece is laid out along X and its model must be transposed:
        ///     only for unambiguous X evidence, its mate at (x + step, y) at the same Z
        ///     (<paramref name="xNeighbor" />) and none at (x, y + step) (<paramref name="yNeighbor" />).
        /// </summary>
        public static bool ShouldTransposeBed(ushort graphic, bool xNeighbor, bool yNeighbor)
        {
            return ShouldTransposeBed(graphic, xNeighbor, yNeighbor, false);
        }

        /// <summary>
        ///     As above; <paramref name="xMateClaimed" />: the same graphic at (x + step, y - step),
        ///     which pairs the X mate along Y instead.
        /// </summary>
        public static bool ShouldTransposeBed(ushort graphic, bool xNeighbor, bool yNeighbor, bool xMateClaimed)
        {
            ushort mate;
            int step;
            return TryGetAmbiguousBedMate(graphic, out mate, out step) && xNeighbor && !yNeighbor && !xMateClaimed;
        }

        /// <summary>
        ///     The pillowless four-poster head (0x0A7B) is one Z above its other slices. A piece one Z
        ///     below it contributes this bit: 0x0A7C 1, 0x0A79 2, 0x0A78 4 (0 otherwise).
        /// </summary>
        public static int LowerMateBit(ushort bedGraphic, int bedZ, ushort pieceGraphic, int pieceZ)
        {
            if (bedGraphic != 0x0A7B || pieceZ != bedZ - 1)
            {
                return 0;
            }

            switch (pieceGraphic)
            {
                case 0x0A7C: return 1;
                case 0x0A79: return 2;
                case 0x0A78: return 4;
                default: return 0;
            }
        }

        /// <summary>The head is lowered one Z only when the complete lower frame is present.</summary>
        public static int LowerMateDrop(int lowerMates)
        {
            return lowerMates == 7 ? -1 : 0;
        }

        /// <summary>
        ///     The 0x0A7B quilt is 6.608 Z at its seam; shift it by (0, -0.08, -0.048) to match the
        ///     other slices (6.560) and keep its cap inside the skirt.
        /// </summary>
        public static bool TryGetQuiltSeamCorrection(ushort graphic, out float dy, out float dz)
        {
            if (graphic != 0x0A7B)
            {
                dy = dz = 0f;
                return false;
            }

            dy = -0.08f;
            dz = -0.048f;
            return true;
        }

        /// <summary>A bed component's centre in tiles: its tile plus (sub + centre offset) / 22.</summary>
        public static void BedCenter(int tileX, int tileY, int subX, int subY, int centerOffsetX, int centerOffsetY,
            out float centerX, out float centerY)
        {
            centerX = tileX + (subX + centerOffsetX) / 22f;
            centerY = tileY + (subY + centerOffsetY) / 22f;
        }

        /// <summary>Two components of the same axis belong to one bed: centres within 0.15 tiles and Z within 1.</summary>
        public static bool SameBed(float centerX, float centerY, int z, float otherX, float otherY, int otherZ)
        {
            return Math.Abs(otherX - centerX) <= BedCenterTolerance && Math.Abs(otherY - centerY) <= BedCenterTolerance &&
                Math.Abs(otherZ - z) <= BedHeightTolerance;
        }

        // ------------------------------------------------------------------ placement fits

        /// <summary>Whether a wall between <paramref name="baseZ" /> and baseZ + shapeTop overlaps minZ..maxZ.</summary>
        public static bool BlocksVertically(int baseZ, int shapeTop, float minZ, float maxZ)
        {
            return !(baseZ >= maxZ || baseZ + shapeTop <= minZ);
        }

        /// <summary>
        ///     The shift along the bed's axis that keeps the assembled frame (Start..End from its
        ///     seam) between its end walls, leaving half a unit for trim where possible. In a room too
        ///     short for both ends it balances them, independent of draw order. 0 when it already fits.
        /// </summary>
        public static float BedShift(in ClearanceInterval clearance)
        {
            float min = clearance.Near - clearance.Start;
            float max = clearance.Far - clearance.End;
            if (min <= 0 && max >= 0)
            {
                return 0f;
            }

            return max - min < 2 * Gap ? (min + max) / 2 : Clamp(0f, min + Gap, max - Gap);
        }

        /// <summary>
        ///     Fits a spinning wheel's whole sweep along its long axis between Near..Far (already
        ///     including the trim). It is moved, or scaled down uniformly about its feet when the room
        ///     is too short, never enlarged; a scaled model is centred across its tile.
        /// </summary>
        public static PlacementFit WheelFit(in Bounds3 bounds, in ClearanceInterval clearance)
        {
            bool alongX = bounds.AlongX;
            float start = alongX ? bounds.MinX : bounds.MinY, end = alongX ? bounds.MaxX : bounds.MaxY;
            float space = clearance.Far - clearance.Near;
            if (space <= 0 || end <= start)
            {
                return PlacementFit.Identity;
            }

            float scale = Math.Min(1f, space / (end - start));
            float shift = scale < 1 ? clearance.Near - start * scale : Clamp(0f, clearance.Near - start, clearance.Far - end);
            float cross = (1 - scale) * Tile / 2;
            return alongX ? new PlacementFit(scale, shift, cross, 0f) : new PlacementFit(scale, cross, shift, 0f);
        }

        // ------------------------------------------------------------------ bed edges

        /// <summary>Beside a long side: within the component's span along the bed, off its tile across it.</summary>
        public static bool IsBesideBed(int length, int side)
        {
            return Math.Abs(length) <= SideThreshold && Math.Abs(side) >= SideThreshold;
        }

        /// <summary>At the foot: past the end of a foot component, within its width.</summary>
        public static bool IsAtBedFoot(int length, int side, bool isFootPiece)
        {
            return isFootPiece && length >= FootThreshold && Math.Abs(side) <= FootThreshold;
        }

        /// <summary>
        ///     The fine facing from a sitter toward the bed (0 north, 4 east, 8 south, 12 west). Every
        ///     bed's foot is toward +X or +Y, so from the foot the bed lies toward -X or -Y.
        /// </summary>
        public static byte BedwardFacing(bool alongX, bool atFoot, int side)
        {
            if (atFoot)
            {
                return alongX ? (byte)12 : (byte)0;
            }

            return alongX ? (side < 0 ? (byte)8 : (byte)0) : (side < 0 ? (byte)4 : (byte)12);
        }

        public static bool FacesToward(byte facing, byte target)
        {
            int diff = (facing - target) & 15;
            if (diff > 8)
            {
                diff = 16 - diff;
            }

            return diff <= FacingTolerance;
        }

        /// <summary>
        ///     Whether and where a body sits on the bed component it is pressed against and faces:
        ///     a long side (unless another component continues the bed there, an internal seam) or the
        ///     foot of a foot component. The seated facing points away from the bed.
        /// </summary>
        public static BedContact ResolveBedContact(in BedContactInput input)
        {
            if (Math.Abs(input.Dz) > VerticalTolerance || !input.Pressed)
            {
                return BedContact.None;
            }

            int length = input.AlongX ? input.Dx : input.Dy, side = input.AlongX ? input.Dy : input.Dx;
            bool onSide = IsBesideBed(length, side) &&
                FacesToward(input.Heading, BedwardFacing(input.AlongX, false, side));
            bool onFoot = !onSide && IsAtBedFoot(length, side, input.IsFootPiece) &&
                FacesToward(input.Heading, BedwardFacing(input.AlongX, true, side));
            if (!onSide && !onFoot)
            {
                return BedContact.None;
            }

            if (onSide && (side < 0 ? input.PieceOnNegativeSide : input.PieceOnPositiveSide))
            {
                return BedContact.None;
            }

            byte facing = (byte)((BedwardFacing(input.AlongX, onFoot, side) + 8) & 15);
            return new BedContact(onFoot ? BedContactKind.Foot : BedContactKind.Side, facing, Math.Sign(side));
        }

        /// <summary>The seated clip's anchor height above the bed base: the floor under low mattresses.</summary>
        public static float SitAnchorHeight(float mattress)
        {
            return Math.Max(mattress - SeatAboveOrigin, 0f);
        }

        /// <summary>Along a rail, follow the approach within 4 units of the bed's middle.</summary>
        public static float BedSeatLength(float center, float approach)
        {
            return center + Clamp(approach - center, -SeatLengthRange, SeatLengthRange);
        }

        /// <summary>
        ///     The hips of a figure seated on a bed edge, in fine units from the component's tile
        ///     centre. At the foot they keep 4 units inside the foot edge (4.5..10) on the clicked
        ///     half; on a side they follow the approach along the rail, 5.5 units out less half the
        ///     pillow inset.
        /// </summary>
        public static void SeatHip(bool alongX, bool onFoot, int side, int centerOffsetX, int centerOffsetY, int approach,
            float footEdge, float pillowInset, out float hipX, out float hipY)
        {
            float hipLength = onFoot ? Clamp(footEdge - 4f, 4.5f, 10f) : BedSeatLength(alongX ? centerOffsetX : centerOffsetY, approach);
            float hipSide = onFoot ? Math.Sign(alongX ? centerOffsetY : centerOffsetX) * pillowInset :
                Math.Sign(side) * (5.5f - pillowInset * .5f);
            hipX = alongX ? hipLength : hipSide;
            hipY = alongX ? hipSide : hipLength;
        }

        private static float Clamp(float value, float min, float max)
        {
            return value < min ? min : value > max ? max : value;
        }
    }
}
