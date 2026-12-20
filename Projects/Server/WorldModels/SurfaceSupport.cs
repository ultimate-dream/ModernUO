// SPDX-License-Identifier: BSD-2-Clause
// Where a figure rests on a surface: tile walking heights, drawn stair treads and chair seats.
// Pure C# 7.3, no dependencies; values match ClassicUO's Mobile.StairSupport,
// MobileSupportDepth, DimetricArt.TryStairSupport and FurnitureSittingBounds.
using System;

namespace Uohd.WorldModels
{
    /// <summary>
    ///     A stair item a figure may stand on: how far its logical walking height is from the feet,
    ///     and how far the drawn tread at the figure's sub-position is above them (the visual lift).
    /// </summary>
    public readonly struct StairContact
    {
        public readonly bool Found;
        public readonly float LogicalDistance, Lift;

        public StairContact(bool found, float logicalDistance, float lift)
        {
            Found = found;
            LogicalDistance = logicalDistance;
            Lift = lift;
        }

        public static StairContact None
        {
            get { return new StairContact(false, float.PositiveInfinity, 0f); }
        }

        /// <summary>
        ///     The contact of feet at height <paramref name="feet" /> with an item at
        ///     <paramref name="baseZ" /> whose walking height is <paramref name="walkingHeight" /> and whose
        ///     tread is <paramref name="localTop" /> above its base; None when the feet are not on its
        ///     walking surface (SurfaceSupport.IsOnWalkingSurface) or the tread is undefined (NaN).
        /// </summary>
        public static StairContact Create(float feet, int baseZ, int walkingHeight, float localTop)
        {
            if (float.IsNaN(localTop) || !SurfaceSupport.IsOnWalkingSurface(feet, baseZ, walkingHeight))
            {
                return None;
            }

            return new StairContact(true, Math.Abs(baseZ + walkingHeight - feet), baseZ + localTop - feet);
        }
    }

    /// <summary>
    ///     Upward-facing seat samples of a chair model, accumulated vertex by vertex
    ///     (SurfaceSupport.ResolveSeat). Immutable: Add returns the extended set.
    /// </summary>
    public readonly struct SeatSamples
    {
        public readonly float MinSubX, MaxSubX, MinSubY, MaxSubY, SumZ;
        public readonly int Count;

        public SeatSamples(float minSubX, float maxSubX, float minSubY, float maxSubY, float sumZ, int count)
        {
            MinSubX = minSubX;
            MaxSubX = maxSubX;
            MinSubY = minSubY;
            MaxSubY = maxSubY;
            SumZ = sumZ;
            Count = count;
        }

        public static SeatSamples Empty
        {
            get { return new SeatSamples(float.MaxValue, float.MinValue, float.MaxValue, float.MinValue, 0f, 0); }
        }

        /// <summary>
        ///     Adds a model vertex (tile-local X/Y 0..22, Z in UO units) if it is part of a seat:
        ///     normal Z of at least 0.65 and height 2..8.5.
        /// </summary>
        public SeatSamples Add(float x, float y, float z, float normalZ)
        {
            if (!(normalZ >= SurfaceSupport.SeatNormalZ && z >= SurfaceSupport.SeatMinZ && z <= SurfaceSupport.SeatMaxZ))
            {
                return this;
            }

            float subX = x - SurfaceSupport.TileHalf, subY = y - SurfaceSupport.TileHalf;
            return new SeatSamples(Math.Min(MinSubX, subX), Math.Max(MaxSubX, subX), Math.Min(MinSubY, subY),
                Math.Max(MaxSubY, subY), SumZ + z, Count + 1);
        }
    }

    /// <summary>A chair seat in signed sub-tile units around its tile centre, and its height.</summary>
    public readonly struct SeatBounds
    {
        public readonly float MinSubX, MaxSubX, MinSubY, MaxSubY, SeatHeight, CenterSubX, CenterSubY;
        public readonly bool HasModel;

        public SeatBounds(float minSubX, float maxSubX, float minSubY, float maxSubY, float seatHeight,
            float centerSubX, float centerSubY, bool hasModel)
        {
            MinSubX = minSubX;
            MaxSubX = maxSubX;
            MinSubY = minSubY;
            MaxSubY = maxSubY;
            SeatHeight = seatHeight;
            CenterSubX = centerSubX;
            CenterSubY = centerSubY;
            HasModel = hasModel;
        }
    }

    public static class SurfaceSupport
    {
        public const float TileHalf = 11f;
        public const float TileEdge = 11f;
        /// <summary>Feet within this of an item's walking height stand on it.</summary>
        public const float WalkingSurfaceTolerance = 1.01f;
        public const float SeatNormalZ = 0.65f;
        public const float SeatMinZ = 2f;
        public const float SeatMaxZ = 8.5f;
        public const int SeatMinSamples = 4;
        /// <summary>The measured seat is clipped to this core, away from the outer chamfer.</summary>
        public const float SeatCoreLimit = 7f;
        public const float FallbackSeatHalf = 6f;
        public const float FallbackSeatHeight = 4f;
        public const float ModelSeatTolerance = 1f;
        /// <summary>The seat grows this far toward its tile's edges (not past them) to catch a sitter.</summary>
        public const float SeatCatchMargin = 22f;

        /// <summary>Tile data walking height: a bridge's is half its height.</summary>
        public static int CalculatedHeight(int height, bool bridge)
        {
            return bridge ? height / 2 : height;
        }

        /// <summary>The stair height field coordinate of a sub-position (sample at the fine cell's centre).</summary>
        public static float StairSampleCoordinate(int sub)
        {
            return sub + 11.5f;
        }

        public static bool IsOnWalkingSurface(float feet, int baseZ, int walkingHeight)
        {
            return Math.Abs(feet - baseZ - walkingHeight) <= WalkingSurfaceTolerance;
        }

        /// <summary>A visual lift in UO Z as the quarter-unit draw offset, rounding midpoints to even.</summary>
        public static int StairLift(float delta)
        {
            return (int)Math.Round(delta * 4, MidpointRounding.ToEven);
        }

        /// <summary>
        ///     Whether <paramref name="candidate" /> replaces <paramref name="current" />: the nearest
        ///     logical walking height first, then the smallest absolute visual lift; the earlier item
        ///     keeps a full tie.
        /// </summary>
        public static bool PreferStair(in StairContact candidate, in StairContact current)
        {
            if (!candidate.Found)
            {
                return false;
            }

            if (!current.Found)
            {
                return true;
            }

            return candidate.LogicalDistance < current.LogicalDistance ||
                candidate.LogicalDistance == current.LogicalDistance && Math.Abs(candidate.Lift) < Math.Abs(current.Lift);
        }

        /// <summary>
        ///     The seat of a model from its samples: with at least four, their extent clipped to the
        ///     +/-7 core at their mean height; otherwise the central 12x12 cells at height 4.
        /// </summary>
        public static SeatBounds ResolveSeat(in SeatSamples samples)
        {
            if (samples.Count < SeatMinSamples)
            {
                return new SeatBounds(-FallbackSeatHalf, FallbackSeatHalf, -FallbackSeatHalf, FallbackSeatHalf,
                    FallbackSeatHeight, 0f, 0f, false);
            }

            float minX = Math.Max(samples.MinSubX, -SeatCoreLimit);
            float maxX = Math.Min(samples.MaxSubX, SeatCoreLimit);
            float minY = Math.Max(samples.MinSubY, -SeatCoreLimit);
            float maxY = Math.Min(samples.MaxSubY, SeatCoreLimit);
            return new SeatBounds(minX, maxX, minY, maxY, samples.SumZ / samples.Count,
                (minX + maxX) * 0.5f, (minY + maxY) * 0.5f, true);
        }

        /// <summary>Whether a sub-position is on the seat: within one unit of a modelled seat, exactly on a fallback one.</summary>
        public static bool IsOnSeat(in SeatBounds bounds, float x, float y)
        {
            float tolerance = bounds.HasModel ? ModelSeatTolerance : 0f;
            return x >= bounds.MinSubX - tolerance && x <= bounds.MaxSubX + tolerance &&
                y >= bounds.MinSubY - tolerance && y <= bounds.MaxSubY + tolerance;
        }

        /// <summary>Whether stepping to a sub-position sits down: the seat grown by 22 units, clipped to its tile.</summary>
        public static bool IsWithinSeatCatch(in SeatBounds bounds, float x, float y)
        {
            return x >= Math.Max(bounds.MinSubX - SeatCatchMargin, -TileEdge) &&
                x <= Math.Min(bounds.MaxSubX + SeatCatchMargin, TileEdge) &&
                y >= Math.Max(bounds.MinSubY - SeatCatchMargin, -TileEdge) &&
                y <= Math.Min(bounds.MaxSubY + SeatCatchMargin, TileEdge);
        }
    }
}
