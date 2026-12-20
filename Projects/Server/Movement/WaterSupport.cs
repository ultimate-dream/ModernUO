using System;
using Uohd.World;
using Uohd.WorldModels;

namespace Uohd.Movement
{
    public readonly struct SwimCapabilities
    {
        public readonly bool NativeSwimming, IsPlayer, Alive, IsHuman, Mounted, Flying, DrivingBoat, ClientAnimEligible;

        public SwimCapabilities(bool nativeSwimming, bool isPlayer, bool alive, bool isHuman,
            bool mounted, bool flying, bool drivingBoat = false, bool clientAnimEligible = false)
        {
            NativeSwimming = nativeSwimming;
            IsPlayer = isPlayer;
            Alive = alive;
            IsHuman = isHuman;
            Mounted = mounted;
            Flying = flying;
            DrivingBoat = drivingBoat;
            ClientAnimEligible = clientAnimEligible;
        }
    }

    public readonly struct SwimState
    {
        public readonly bool CanTraverseWet, PlayerSwimming, SweepAsSwimming, UseSwimPace;

        public SwimState(bool canTraverseWet, bool playerSwimming, bool sweepAsSwimming, bool useSwimPace)
        {
            CanTraverseWet = canTraverseWet;
            PlayerSwimming = playerSwimming;
            SweepAsSwimming = sweepAsSwimming;
            UseSwimPace = useSwimPace;
        }
    }

    public static class WaterSupport
    {
        public static SwimState Resolve(in SwimCapabilities capabilities, bool exactWetSupport, bool landingJumpIsWet)
        {
            // ClassicUO also computes swimming for human mobiles during playback.
            // The animation option must never gate the local player's movement.
            bool eligible = (capabilities.IsPlayer || capabilities.ClientAnimEligible) && capabilities.Alive &&
                capabilities.IsHuman && !capabilities.Mounted && !capabilities.Flying && !capabilities.DrivingBoat;
            bool playerSwimming = !capabilities.NativeSwimming && eligible && (exactWetSupport || landingJumpIsWet);
            bool standing = eligible && exactWetSupport;
            return new SwimState(capabilities.NativeSwimming || playerSwimming, playerSwimming,
                capabilities.NativeSwimming || standing, standing);
        }

        private static bool WetLand(in TileColumn column)
        {
            return column.HasLand && !column.IsIgnored && column.IsWet;
        }

        private static bool WetPlane(in TileItemSample item)
        {
            // Wet statics need not have the Surface bit. Loose items never establish water.
            return !item.IsIgnored && item.IsWet &&
                (item.Kind == TileItemKind.Static || item.Kind == TileItemKind.Multi);
        }

        private static bool WorldItem(in TileItemSample item)
        {
            return (item.Flags & (TileItemFlags.Parented | TileItemFlags.MultiRoot | TileItemFlags.OutOfRange)) == 0;
        }

        private struct SupportVisitor : ITileVisitor
        {
            public int Z;
            public bool Dry, Wet;

            public bool Visit(in TileItemSample sample)
            {
                if (sample.IsIgnored || sample.Kind == TileItemKind.Mobile || sample.BaseZ + sample.CalcHeight != Z)
                {
                    return true;
                }
                if (WetPlane(sample)) { Wet = true; }
                if (!sample.IsWet && sample.IsSurface && !sample.IsImpassable &&
                    (sample.Kind != TileItemKind.Item || (sample.IsVisible && WorldItem(sample))))
                {
                    Dry = true;
                    return false;
                }
                return true;
            }
        }

        private static SupportVisitor SupportAt<TSource>(ref TSource source, in TileColumn column, int z)
            where TSource : struct, IColumnSource
        {
            var visitor = new SupportVisitor
            {
                Z = z,
                Wet = WetLand(column) && column.RawZ == z,
                Dry = column.HasLand && !column.IsIgnored && !column.IsWet &&
                    !column.IsImpassable && column.AverageZ == z
            };
            if (!visitor.Dry) { source.Visit(column, ColumnPass.WaterSupport, ref visitor); }
            return visitor;
        }

        public static bool HasDrySupportAt<TSource>(ref TSource source, int x, int y, int z)
            where TSource : struct, IColumnSource
        {
            TileColumn column;
            return source.TryGetColumn(x, y, out column) && column.IsAvailable && SupportAt(ref source, column, z).Dry;
        }

        public static bool IsWetSupportAt<TSource>(ref TSource source, int x, int y, int z)
            where TSource : struct, IColumnSource
        {
            TileColumn column;
            if (!source.TryGetColumn(x, y, out column) || !column.IsAvailable) { return false; }
            SupportVisitor support = SupportAt(ref source, column, z);
            return support.Wet && !support.Dry;
        }

        private struct NearestVisitor<TSource> : ITileVisitor where TSource : struct, IColumnSource
        {
            public TSource Source;
            public TileColumn Column;
            public int NearZ, WetZ;
            public long Distance;

            public void Consider(int z)
            {
                long distance = Math.Abs((long)z - NearZ);
                if (distance < Distance && !SupportAt(ref Source, Column, z).Dry)
                {
                    WetZ = z;
                    Distance = distance;
                }
            }

            public bool Visit(in TileItemSample sample)
            {
                if (WetPlane(sample)) { Consider(sample.BaseZ + sample.CalcHeight); }
                return Distance != 0;
            }
        }

        public static bool TryGetWetSupportZ<TSource>(ref TSource source, int x, int y, int nearZ, out int wetZ)
            where TSource : struct, IColumnSource
        {
            wetZ = 0;
            TileColumn column;
            if (!source.TryGetColumn(x, y, out column) || !column.IsAvailable) { return false; }

            var nearest = new NearestVisitor<TSource>
            {
                Source = source, Column = column, NearZ = nearZ, Distance = long.MaxValue
            };
            if (WetLand(column)) { nearest.Consider(column.RawZ); }
            if (nearest.Distance != 0) { source.Visit(column, ColumnPass.WaterSupport, ref nearest); }
            wetZ = nearest.WetZ;
            return nearest.Distance != long.MaxValue;
        }

        private struct LandingVisitor : ITileVisitor
        {
            public int Feet, Head;
            public bool Blocked;

            public bool Visit(in TileItemSample sample)
            {
                if (sample.IsIgnored || sample.BaseZ >= Head) { return true; }
                if (sample.Kind == TileItemKind.Mobile)
                {
                    Blocked = !sample.Has(TileItemFlags.IgnoreMobile) && sample.BaseZ + Shapes.PersonHeight > Feet;
                }
                else
                {
                    bool item = sample.Kind == TileItemKind.Item;
                    // Invisible world items can still block fit. Visibility only gates dry support.
                    Blocked = (!item || WorldItem(sample)) && sample.BaseZ + sample.CalcHeight > Feet &&
                        (sample.IsSurface || sample.IsImpassable || (item && sample.Has(TileItemFlags.BlocksFit)));
                }
                return !Blocked;
            }
        }

        public static bool CanFitWetLanding<TSource>(ref TSource source, int x, int y, int z, int height)
            where TSource : struct, IColumnSource
        {
            TileColumn column;
            if (!source.TryGetColumn(x, y, out column) || !column.IsAvailable ||
                (column.HasLand && column.IsImpassable && z < column.LowZ)) { return false; }

            SupportVisitor support = SupportAt(ref source, column, z);
            if (!support.Wet || support.Dry) { return false; }
            var landing = new LandingVisitor { Feet = z, Head = z + height };
            source.Visit(column, ColumnPass.WetLanding, ref landing);
            return !landing.Blocked;
        }
    }
}
