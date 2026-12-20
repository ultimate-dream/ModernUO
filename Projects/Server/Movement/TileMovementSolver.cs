// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.WorldModels;

namespace Uohd.Movement
{
    public enum MoveProfile { ServerLive, ServerFast, StaticProbe, ClientPrediction, ClientStock }
    public enum CornerPolicy { BothSides, EitherSide, None }
    public enum MoveFailureReason
    {
        None, OutOfBounds, NoDestination, BlockedByCorner, BlockedByMobile, InvalidStart, MissingClientScratch
    }

    public readonly struct StartSupport
    {
        public readonly int Low, Top, Center;
        // An available, unsupported column still permits movement from the actor's Z.
        public readonly bool Valid, Available;

        public StartSupport(int low, int top, int center, bool valid = true, bool available = true)
        {
            Low = low;
            Top = top;
            Center = center;
            Valid = valid;
            Available = available;
        }
    }

    public readonly struct MoveRequest
    {
        public readonly int StartX, StartY, StartZ, ComparisonZ, Direction;
        public readonly bool ExactCrossing;
        public readonly FineTarget FineTarget;
        public readonly ClientSurfaceWorkspace ClientScratch;

        public MoveRequest(int startX, int startY, int startZ, int direction, bool exactCrossing = false,
            FineTarget fineTarget = default(FineTarget), ClientSurfaceWorkspace clientScratch = null)
            : this(startX, startY, startZ, startZ, direction, exactCrossing, fineTarget, clientScratch) { }

        // ComparisonZ is independent of the pathfinding node's elevation (server mobile.Z).
        public MoveRequest(int startX, int startY, int startZ, int comparisonZ, int direction,
            bool exactCrossing = false, FineTarget fineTarget = default(FineTarget),
            ClientSurfaceWorkspace clientScratch = null)
        {
            StartX = startX;
            StartY = startY;
            StartZ = startZ;
            ComparisonZ = comparisonZ;
            Direction = direction & 7;
            ExactCrossing = exactCrossing;
            FineTarget = fineTarget;
            ClientScratch = clientScratch;
        }

        internal FineDelta Offset => FineDirection.GetDelta(FineDirection.FromLegacy(Direction), 1);
        internal MoveRequest Side(int offset, int comparisonZ) =>
            new MoveRequest(StartX, StartY, StartZ, comparisonZ, Direction + offset, true, FineTarget.None, ClientScratch);
    }

    public readonly struct MoveEvalResult
    {
        public readonly bool Success;
        public readonly int DestX, DestY, StandingZ, Direction;
        public readonly MoveFailureReason Failure;

        public MoveEvalResult(int destX, int destY, int standingZ, int direction,
            MoveFailureReason failure = MoveFailureReason.None)
        {
            DestX = destX;
            DestY = destY;
            StandingZ = standingZ;
            Direction = direction;
            Failure = failure;
            Success = failure == MoveFailureReason.None;
        }
    }

    // The adapter resolves actor, facet and access checks before entering the solver.
    public readonly struct WalkerCapabilities
    {
        public readonly MoveProfile Profile;
        public readonly int StepHeight, PersonHeight;
        public readonly CornerPolicy CornerPolicy;
        public readonly SwimState SwimState;
        public readonly bool CantWalk, IgnoreDoors, IgnoreSpellFields, InFelucca, FilterMovable, CheckMobiles;
        public readonly bool IsFlying, IsDeadOrGhost, OnSeaHorse, NativeSpecialMovement, AllowHover, SmoothDoors;
        public readonly bool IncludeMultis, StrictImpassableWetLand;
        public readonly ClientHouseBounds House;

        public bool CanSwim => SwimState.CanTraverseWet && (Profile != MoveProfile.StaticProbe || !SwimState.PlayerSwimming);
        public bool PlayerSwimming => SwimState.PlayerSwimming && Profile != MoveProfile.StaticProbe;
        public bool ExactSpellFieldIds => Profile != MoveProfile.ClientStock;
        public bool IsClient => Profile == MoveProfile.ClientPrediction || Profile == MoveProfile.ClientStock;

        public WalkerCapabilities(MoveProfile profile, int stepHeight = 2, int personHeight = 16,
            CornerPolicy cornerPolicy = CornerPolicy.BothSides, SwimState swimState = default(SwimState),
            bool cantWalk = false, bool ignoreDoors = false, bool ignoreSpellFields = true,
            bool inFelucca = true, bool filterMovable = false, bool checkMobiles = false,
            bool isFlying = false, bool isDeadOrGhost = false, bool onSeaHorse = false,
            bool nativeSpecialMovement = false, bool allowHover = true, bool smoothDoors = false,
            bool includeMultis = false, ClientHouseBounds house = default(ClientHouseBounds),
            bool strictImpassableWetLand = false)
        {
            Profile = profile;
            StepHeight = stepHeight;
            PersonHeight = personHeight;
            CornerPolicy = profile == MoveProfile.StaticProbe ? CornerPolicy.None : cornerPolicy;
            SwimState = swimState;
            CantWalk = cantWalk;
            IgnoreDoors = ignoreDoors;
            IgnoreSpellFields = ignoreSpellFields;
            InFelucca = inFelucca;
            FilterMovable = filterMovable;
            CheckMobiles = checkMobiles && profile != MoveProfile.StaticProbe && !isDeadOrGhost;
            IsFlying = isFlying;
            IsDeadOrGhost = isDeadOrGhost;
            OnSeaHorse = onSeaHorse;
            NativeSpecialMovement = nativeSpecialMovement;
            AllowHover = allowHover;
            SmoothDoors = smoothDoors;
            IncludeMultis = includeMultis || profile != MoveProfile.StaticProbe;
            House = house;
            StrictImpassableWetLand = strictImpassableWetLand;
        }
    }

    public static class TileMovementSolver
    {
        public static bool IsDoorGraphic(int graphic) =>
            graphic == 0x0692 || graphic == 0x0846 || graphic == 0x0873 || graphic == 0x06F5 || graphic == 0x06F6;

        public static bool IsExactSpellFieldGraphic(int graphic) =>
            graphic == 0x0082 || graphic == 0x3946 || graphic == 0x3956;

        public static bool IsStockSpellFieldGraphic(int graphic) =>
            graphic == 0x0082 || (graphic >= 0x3946 && graphic <= 0x3964);

        public static bool IsIgnoredSpellField(int graphic, in WalkerCapabilities caps) =>
            caps.IgnoreSpellFields && !caps.InFelucca &&
            (caps.ExactSpellFieldIds ? IsExactSpellFieldGraphic(graphic) : IsStockSpellFieldGraphic(graphic));

        internal static bool Eligible(in TileItemSample item, in WalkerCapabilities caps)
        {
            if (item.IsIgnored || item.Kind == TileItemKind.Mobile) { return false; }
            if (item.Kind != TileItemKind.Item) { return true; }
            return caps.Profile != MoveProfile.StaticProbe &&
                (item.Flags & (TileItemFlags.Parented | TileItemFlags.MultiRoot | TileItemFlags.OutOfRange)) == 0 &&
                !(caps.FilterMovable && item.IsMovable &&
                  (item.IsImpassable || (caps.Profile != MoveProfile.ServerFast && item.IsSurface)));
        }

        private static bool LandPassable(in TileColumn land, in WalkerCapabilities caps)
        {
            if (!land.HasLand || land.IsIgnored) { return false; }
            if (land.IsImpassable) { return land.IsWet && caps.CanSwim; }
            return !caps.CantWalk || (!caps.StrictImpassableWetLand && land.IsWet);
        }

        private struct StartVisitor : ITileVisitor
        {
            public WalkerCapabilities Caps;
            public int ActorZ;
            public bool Dynamics;
            public StartSupport Support;

            public bool Visit(in TileItemSample item)
            {
                if ((item.Kind == TileItemKind.Item) != Dynamics || !Eligible(item, Caps) ||
                    (item.Kind == TileItemKind.Multi && !Caps.IncludeMultis) ||
                    (Dynamics && item.IsMovable) || (!item.IsSurface && !(Caps.CanSwim && item.IsWet)) ||
                    (Caps.CantWalk && !item.IsWet)) { return true; }

                int center = item.BaseZ + item.CalcHeight;
                if (center <= ActorZ && (!Support.Valid || center >= Support.Center))
                {
                    int top = Math.Max(Support.Top, item.BaseZ + item.RawHeight);
                    Support = new StartSupport(item.BaseZ, top, center);
                }
                return true;
            }
        }

        // Server source support. Clients use ClientSurfaceSolver.CalculateMinMaxZ per direction.
        public static StartSupport GetStartZ<TSource>(ref TSource source, in MoveRequest request,
            in WalkerCapabilities capabilities) where TSource : struct, IColumnSource
        {
            int z = request.StartZ;
            TileColumn land;
            if (!source.TryGetColumn(request.StartX, request.StartY, out land) || !land.IsAvailable)
            {
                return new StartSupport(z, z, 0, false, false);
            }

            bool water = capabilities.PlayerSwimming && land.IsWet;
            int center = water ? land.RawZ : land.AverageZ;
            var scan = new StartVisitor
            {
                Caps = capabilities, ActorZ = z,
                Support = LandPassable(land, capabilities) && z >= center
                    ? new StartSupport(water ? land.RawZ : land.LowZ, water ? z : Math.Max(z, land.TopZ), center)
                    : new StartSupport(z, z, 0, false)
            };
            source.Visit(land, ColumnPass.Support, ref scan);
            if (capabilities.Profile != MoveProfile.StaticProbe)
            {
                scan.Dynamics = true;
                source.Visit(land, ColumnPass.Support, ref scan);
            }
            return scan.Support;
        }

        private struct WaterVisitor : ITileVisitor
        {
            public int Z;
            public bool Visit(in TileItemSample item)
            {
                if (item.Kind != TileItemKind.Static || item.IsIgnored || !item.IsWet) { return true; }
                Z = item.BaseZ + item.CalcHeight;
                return false;
            }
        }

        // StepProbe uses the first wet static, with wet land taking priority.
        public static int ComputeSwimStandingZ<TSource>(ref TSource source, int x, int y)
            where TSource : struct, IColumnSource
        {
            TileColumn column;
            if (!source.TryGetColumn(x, y, out column) || !column.IsAvailable) { return int.MinValue; }
            if (column.HasLand && !column.IsIgnored && column.IsWet) { return column.AverageZ; }
            var scan = new WaterVisitor { Z = int.MinValue };
            source.Visit(column, ColumnPass.Support, ref scan);
            return scan.Z;
        }

        public static int ClampProbeZ(int z) => Math.Max(-127, Math.Min(127, z));

        private struct ClearanceVisitor<TFootprints> : ITileVisitor where TFootprints : struct, IFootprintSource
        {
            public TFootprints Footprints;
            public WalkerCapabilities Caps;
            public FineTarget Target;
            public int X, Y, Feet, Head;
            public bool Blocked;

            public bool Visit(in TileItemSample item)
            {
                // Probe clearance includes multi components even in the static-only bake.
                if (!Eligible(item, Caps) || (!item.IsSurface && !item.IsImpassable)) { return true; }
                if (item.Kind == TileItemKind.Item)
                {
                    if ((Caps.IgnoreDoors || Caps.IsDeadOrGhost || item.Has(TileItemFlags.PassableDoor)) &&
                        (item.IsDoor || IsDoorGraphic(item.Graphic)))
                    {
                        Blocked = item.Has(TileItemFlags.AccessDenied);
                        return !Blocked;
                    }
                    if (item.Has(TileItemFlags.HiddenContainer) || IsIgnoredSpellField(item.Graphic, Caps))
                    {
                        return true;
                    }
                }

                Blocked = item.BaseZ < Head && item.BaseZ + item.CalcHeight > Feet &&
                    (Caps.Profile == MoveProfile.StaticProbe || SubTileWalker.ItemBlocks(ref Footprints, item, Target, X, Y));
                return !Blocked;
            }
        }

        public static bool IsOk<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in TileColumn column, int standingZ, int clearanceTop, in WalkerCapabilities capabilities,
            in FineTarget target) where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            if (!column.IsAvailable) { return false; }
            var scan = new ClearanceVisitor<TFootprints>
            {
                Footprints = footprints, Caps = capabilities, Target = target,
                X = column.X, Y = column.Y, Feet = standingZ, Head = clearanceTop
            };
            source.Visit(column, ColumnPass.Clearance, ref scan);
            footprints = scan.Footprints;
            return !scan.Blocked;
        }

        private struct MobileVisitor : ITileVisitor
        {
            public int Z;
            public bool Blocked;
            public bool Visit(in TileItemSample item)
            {
                Blocked = item.Kind == TileItemKind.Mobile && !item.IsIgnored &&
                    !item.Has(TileItemFlags.IgnoreMobile) && item.BaseZ + 15 > Z && Z + 15 > item.BaseZ;
                return !Blocked;
            }
        }

        private struct DestinationVisitor<TSource, TFootprints> : ITileVisitor
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            public TSource Source;
            public TFootprints Footprints;
            public WalkerCapabilities Caps;
            public TileColumn Land;
            public FineTarget Target;
            public int StartLow, StepTop, ComparisonZ, LandLow, LandCenter, BestZ;
            public bool Found, Hover, Dynamics;

            public void Consider(int z)
            {
                if (Found)
                {
                    int distance = Math.Abs(z - ComparisonZ);
                    int best = Math.Abs(BestZ - ComparisonZ);
                    if (distance > best || (distance == best && z >= BestZ)) { return; }
                }
                int head = Math.Max(StartLow, z) + Caps.PersonHeight;
                if (IsOk(ref Source, ref Footprints, Land, z, head, Caps, Target))
                {
                    Found = true;
                    BestZ = z;
                }
            }

            public bool Visit(in TileItemSample item)
            {
                if ((item.Kind == TileItemKind.Item) != Dynamics || !Eligible(item, Caps) ||
                    (item.Kind == TileItemKind.Multi && !Caps.IncludeMultis) || (Dynamics && item.IsMovable))
                {
                    return true;
                }
                if (Caps.Profile != MoveProfile.StaticProbe)
                {
                    if (Caps.IsFlying && Caps.AllowHover && item.Has(TileItemFlags.Hover))
                    {
                        Found = Hover = true;
                        BestZ = item.BaseZ;
                        return false;
                    }
                    // Adapter enables the native dragon exception only on its designated facet.
                    if (!Dynamics && Caps.NativeSpecialMovement && DragonRegion(Land.X, Land.Y))
                    {
                        Found = true;
                        BestZ = Math.Max(BestZ, item.BaseZ);
                    }
                }

                if (((!item.IsSurface || item.IsImpassable) && !(Caps.CanSwim && item.IsWet)) ||
                    (Caps.CantWalk && !item.IsWet) || item.BaseZ + (item.IsBridge ? 0 : item.RawHeight) > StepTop)
                {
                    return true;
                }
                int z = item.BaseZ + item.CalcHeight;
                bool seabed = Caps.PlayerSwimming && Land.IsImpassable && !Land.IsWet && item.IsWet && z >= LandLow;
                if (!seabed && Land.HasLand && !Land.IsIgnored &&
                    item.BaseZ + Math.Min(item.RawHeight, Caps.StepHeight) < LandCenter && LandCenter > z &&
                    Math.Max(StartLow, z) + Caps.PersonHeight > LandLow) { return true; }

                Consider(z);
                return true;
            }
        }

        private static bool DragonRegion(int x, int y) =>
            (x >= 307 && x <= 354 && y >= 126 && y <= 192) ||
            (x >= 42 && x <= 89 && ((y >= 333 && y <= 399) || (y >= 531 && y <= 597) || (y >= 739 && y <= 805)));

        // One direction only. Server callers can reuse start across a mask of destinations.
        // Client ranges depend on the direction and are computed by EvaluateStep.
        public static MoveEvalResult EvaluateDestination<TSource, TFootprints>(ref TSource source,
            ref TFootprints footprints, in MoveRequest request, in StartSupport start, in WalkerCapabilities capabilities)
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            if (capabilities.IsClient)
            {
                return ClientSurfaceSolver.EvaluateStep(ref source, ref footprints, request, capabilities);
            }
            FineDelta delta = request.Offset;
            int x = request.StartX + delta.X, y = request.StartY + delta.Y;
            int dir = request.Direction;
            if (!start.Available) { return new MoveEvalResult(x, y, start.Low, dir, MoveFailureReason.InvalidStart); }
            TileColumn land;
            if (!source.TryGetColumn(x, y, out land) || !land.IsAvailable)
            {
                return new MoveEvalResult(x, y, start.Low, dir, MoveFailureReason.OutOfBounds);
            }

            bool probe = capabilities.Profile == MoveProfile.StaticProbe;
            bool water = capabilities.PlayerSwimming && land.IsWet;
            var scan = new DestinationVisitor<TSource, TFootprints>
            {
                Source = source, Footprints = footprints, Caps = capabilities, Land = land, Target = request.FineTarget,
                StartLow = start.Low, StepTop = start.Top + capabilities.StepHeight,
                ComparisonZ = probe ? start.Low : request.ComparisonZ,
                LandLow = water ? land.RawZ : land.LowZ, LandCenter = water ? land.RawZ : land.AverageZ
            };
            source.Visit(land, ColumnPass.Support, ref scan);
            if (!probe && !scan.Hover)
            {
                scan.Dynamics = true;
                source.Visit(land, ColumnPass.Support, ref scan);
            }
            bool bank = capabilities.PlayerSwimming && !land.IsWet &&
                SwimPace.CanClimbBank(request.StartZ, scan.LandCenter);
            if (!scan.Hover && LandPassable(land, capabilities) && (scan.StepTop >= scan.LandLow || bank))
            {
                scan.Consider(scan.LandCenter);
            }
            footprints = scan.Footprints;
            if (!scan.Found) { return new MoveEvalResult(x, y, start.Low, dir, MoveFailureReason.NoDestination); }
            if (capabilities.CheckMobiles && !scan.Hover)
            {
                var mobiles = new MobileVisitor { Z = scan.BestZ };
                source.Visit(land, ColumnPass.MobileBlocking, ref mobiles);
                if (mobiles.Blocked) { return new MoveEvalResult(x, y, start.Low, dir, MoveFailureReason.BlockedByMobile); }
            }
            return new MoveEvalResult(x, y, probe ? ClampProbeZ(scan.BestZ) : scan.BestZ, dir);
        }

        public static MoveEvalResult CheckMovement<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in MoveRequest request, in WalkerCapabilities capabilities)
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            bool client = capabilities.IsClient;
            StartSupport start = client ? default(StartSupport) : GetStartZ(ref source, request, capabilities);
            MoveEvalResult forward = EvaluateDestination(ref source, ref footprints, request, start, capabilities);
            if ((request.Direction & 1) == 0 || forward.Failure == MoveFailureReason.MissingClientScratch) { return forward; }

            bool slide = client && !request.ExactCrossing;
            CornerPolicy policy = capabilities.CornerPolicy;
            if ((forward.Success && policy == CornerPolicy.None) || (!forward.Success && !slide)) { return forward; }

            // Both client and server side probes rank surfaces against the actor's comparison Z (original feet).
            MoveRequest clockwise = request.Side(1, request.ComparisonZ);
            MoveEvalResult right = EvaluateDestination(ref source, ref footprints, clockwise, start, capabilities);
            if (!forward.Success && right.Success) { return right; }
            if (forward.Success && policy == CornerPolicy.EitherSide && right.Success) { return forward; }
            if (right.Success || slide || policy == CornerPolicy.EitherSide)
            {
                MoveRequest counter = request.Side(-1, request.ComparisonZ);
                MoveEvalResult left = EvaluateDestination(ref source, ref footprints, counter, start, capabilities);
                if (forward.Success && left.Success && (right.Success || policy == CornerPolicy.EitherSide))
                {
                    return forward;
                }
                if (slide && (right.Success || left.Success)) { return right.Success ? right : left; }
            }
            return forward.Success
                ? new MoveEvalResult(forward.DestX, forward.DestY, client ? request.StartZ : start.Low,
                    request.Direction, MoveFailureReason.BlockedByCorner)
                : forward;
        }
    }
}
