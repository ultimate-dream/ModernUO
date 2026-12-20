// SPDX-License-Identifier: BSD-2-Clause
using System;
using Uohd.WorldModels;

namespace Uohd.Movement
{
    // Half-open world rectangle and the house editor's active floor (player Z).
    public readonly struct ClientHouseBounds
    {
        public readonly bool Enabled;
        public readonly int Left, Top, Right, Bottom, FloorZ;

        public ClientHouseBounds(int left, int top, int right, int bottom, int floorZ)
        {
            Enabled = true;
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
            FloorZ = floorZ;
        }

        public bool Contains(int x, int y) =>
            !Enabled || (x >= Left && x < Right && y >= Top && y < Bottom);
    }

    [Flags]
    internal enum SurfaceFlags : byte
    {
        None = 0, Boundary = 1, Surface = 2, Bridge = 4, NoDiagonal = 8, Land = 16, WaterPlane = 32, Bank = 64
    }

    internal readonly struct ClientSurfaceRecord
    {
        public readonly int BaseZ, AverageZ, Height;
        public readonly SurfaceFlags Flags;

        public ClientSurfaceRecord(int baseZ, int averageZ, int height, SurfaceFlags flags)
        {
            BaseZ = baseZ;
            AverageZ = averageZ;
            Height = height;
            Flags = flags;
        }

        public bool Has(SurfaceFlags flags) => (Flags & flags) != 0;
    }

    // One per synchronous caller. Each nesting depth retains its own pair of buffers.
    // maxRetained limits storage between queries only. Larger columns are always scanned in full.
    public sealed class ClientSurfaceWorkspace
    {
        private readonly int _maxRetained;
        private ClientSurfaceWorkspace _nested;
        private bool _inUse;
        internal ClientSurfaceRecord[] Current = Array.Empty<ClientSurfaceRecord>();
        internal ClientSurfaceRecord[] Target = Array.Empty<ClientSurfaceRecord>();
        public int CurrentCapacity => Current.Length;
        public int TargetCapacity => Target.Length;

        // Use int.MaxValue to retain even unusually large columns between calls.
        public ClientSurfaceWorkspace(int maxRetained = 256)
        {
            if (maxRetained < 0) { throw new ArgumentOutOfRangeException(nameof(maxRetained)); }
            _maxRetained = maxRetained;
        }

        internal ClientSurfaceWorkspace Acquire()
        {
            if (!_inUse)
            {
                _inUse = true;
                return this;
            }
            if (_nested == null) { _nested = new ClientSurfaceWorkspace(_maxRetained); }
            return _nested.Acquire();
        }

        internal void Release()
        {
            if (Current.Length > _maxRetained) { Current = Array.Empty<ClientSurfaceRecord>(); }
            if (Target.Length > _maxRetained) { Target = Array.Empty<ClientSurfaceRecord>(); }
            _inUse = false;
        }
    }

    public static class ClientSurfaceSolver
    {
        private const int Bottom = -128;
        private const int Ceiling = 128;
        private const SurfaceFlags Walkable = SurfaceFlags.Surface | SurfaceFlags.Bridge;

        private struct ListVisitor<TFootprints> : ITileVisitor where TFootprints : struct, IFootprintSource
        {
            public TFootprints Footprints;
            public WalkerCapabilities Caps;
            public TileColumn Column;
            public FineTarget Target;
            public ClientSurfaceRecord[] Records;
            public int Count, HighestWet;
            public bool Mobiles;

            public bool Flying => !Caps.IsDeadOrGhost && Caps.IsFlying;
            public bool SeaHorse => !Caps.IsDeadOrGhost && !Flying && Caps.OnSeaHorse;
            public bool Swimming => !Caps.IsDeadOrGhost && !Flying && !SeaHorse && Caps.CanSwim;

            private void Add(int low, int average, int height, SurfaceFlags flags)
            {
                if (Count == Records.Length) { Array.Resize(ref Records, Math.Max(8, Count * 2)); }
                Records[Count++] = new ClientSurfaceRecord(low, average, height, flags);
            }

            public void AddLand()
            {
                int graphic = Column.Graphic;
                if (!Column.HasLand || Column.IsIgnored || graphic == 2 || graphic == 0x1DB ||
                    (graphic >= 0x1AE && graphic <= 0x1B5) ||
                    (Caps.House.Enabled && Column.RawZ < Caps.House.FloorZ)) { return; }

                bool water = Swimming && Column.IsWet;
                int low = water ? Column.RawZ : Column.LowZ;
                int average = water ? Column.RawZ : Column.AverageZ;
                SurfaceFlags flags = SurfaceFlags.Land | SurfaceFlags.Boundary;
                if (SeaHorse ? Column.IsWet : !Column.IsImpassable || water) { flags |= Walkable; }
                if (water) { flags |= SurfaceFlags.WaterPlane; }
                if (Swimming && Caps.PlayerSwimming && !Column.IsWet && !Column.IsImpassable)
                {
                    flags |= SurfaceFlags.Bank;
                }
                if (Flying && Column.IsNoDiagonal) { flags |= SurfaceFlags.NoDiagonal; }
                Add(low, average, average - low, flags);
            }

            public bool Visit(in TileItemSample item)
            {
                if (item.IsIgnored || (Caps.House.Enabled && item.BaseZ < Caps.House.FloorZ)) { return true; }
                if (Mobiles)
                {
                    if (item.Kind == TileItemKind.Mobile && !item.Has(TileItemFlags.IgnoreMobile))
                    {
                        Add(item.BaseZ, item.BaseZ + Caps.PersonHeight, Caps.PersonHeight, SurfaceFlags.Boundary);
                    }
                    return true;
                }
                if (!TileMovementSolver.Eligible(item, Caps)) { return true; }

                SurfaceFlags flags = SurfaceFlags.None;
                if (SeaHorse)
                {
                    if (item.IsWet) { flags = Walkable; }
                }
                else if (Swimming && item.IsWet)
                {
                    flags = SurfaceFlags.Boundary | SurfaceFlags.Surface;
                    if (item.IsBridge) { flags |= SurfaceFlags.Bridge; }
                    HighestWet = Math.Max(HighestWet, item.BaseZ + item.CalcHeight);
                }
                else
                {
                    if (item.IsImpassable || item.IsSurface) { flags |= SurfaceFlags.Boundary; }
                    if (!item.IsImpassable)
                    {
                        if (item.IsSurface) { flags |= SurfaceFlags.Surface; }
                        if (item.IsBridge) { flags |= SurfaceFlags.Bridge; }
                    }
                    if (DropBoundary(item)) { flags &= ~SurfaceFlags.Boundary; }
                    if (Flying && item.Has(TileItemFlags.NoDiagonal)) { flags |= SurfaceFlags.NoDiagonal; }
                    if (!SubTileWalker.ItemBlocks(ref Footprints, item, Target, Column.X, Column.Y)) { return true; }
                }
                if (flags != SurfaceFlags.None)
                {
                    Add(item.BaseZ, item.BaseZ + item.CalcHeight, item.RawHeight, flags);
                }
                return true;
            }

            private bool DropBoundary(in TileItemSample item)
            {
                if (item.Has(TileItemFlags.AccessDenied)) { return false; }
                if (item.Has(TileItemFlags.PassableDoor)) { return true; }
                bool doorGraphic = TileMovementSolver.IsDoorGraphic(item.Graphic);
                if (Caps.IsDeadOrGhost && doorGraphic) { return true; }
                return item.Kind == TileItemKind.Item &&
                    (TileMovementSolver.IsIgnoredSpellField(item.Graphic, Caps) ||
                     (item.IsDoor && (Caps.SmoothDoors || Caps.IsDeadOrGhost)) ||
                     (Caps.IgnoreDoors && (item.IsDoor || doorGraphic)));
            }
        }

        private static int CreateItemList<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in TileColumn column, in WalkerCapabilities caps, in FineTarget target, ref ClientSurfaceRecord[] records)
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            var scan = new ListVisitor<TFootprints>
            {
                Footprints = footprints, Caps = caps, Target = target, Column = column,
                Records = records, HighestWet = int.MinValue
            };
            scan.AddLand();
            source.Visit(column, ColumnPass.Support, ref scan);
            if (caps.CheckMobiles)
            {
                scan.Mobiles = true;
                source.Visit(column, ColumnPass.MobileBlocking, ref scan);
            }
            footprints = scan.Footprints;
            records = scan.Records;
            // A wet static can cover a sloping, impassable seabed even below its average.
            if (scan.Count > 0 && records[0].Has(SurfaceFlags.Land) && column.IsImpassable &&
                !column.IsWet && scan.HighestWet >= column.LowZ)
            {
                --scan.Count;
                Array.Copy(records, 1, records, 0, scan.Count);
            }
            return scan.Count;
        }

        // Low is the gap floor, Top already includes the step allowance, Center is the
        // original feet. An empty source retains the native [-128, currentZ] range.
        public static StartSupport CalculateMinMaxZ<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in MoveRequest request, in WalkerCapabilities capabilities)
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            int z = request.StartZ, min = Bottom, max = z;
            TileColumn column;
            if (request.ClientScratch == null ||
                !source.TryGetColumn(request.StartX, request.StartY, out column) || !column.IsAvailable)
            {
                return new StartSupport(min, max, z, false, false);
            }

            ClientSurfaceWorkspace scratch = request.ClientScratch.Acquire();
            try
            {
                int count = CreateItemList(ref source, ref footprints, column, capabilities, FineTarget.None,
                    ref scratch.Current);
                if (count == 0) { return new StartSupport(min, max, z, false); }
                for (int i = 0; i < count; ++i)
                {
                    ClientSurfaceRecord item = scratch.Current[i];
                    if (item.AverageZ > z) { continue; }
                    if (item.Has(SurfaceFlags.Land) && column.IsStretched && !item.Has(SurfaceFlags.WaterPlane))
                    {
                        int edge = column.DirectionalZ(request.Direction);
                        min = Math.Max(min, edge);
                        max = Math.Max(max, edge);
                        continue;
                    }
                    if (item.Has(SurfaceFlags.Boundary)) { min = Math.Max(min, item.AverageZ); }
                    if (item.Has(SurfaceFlags.Bridge) && z == item.AverageZ)
                    {
                        max = Math.Max(max, item.BaseZ + item.Height);
                        min = Math.Min(min, item.BaseZ);
                    }
                }
                return new StartSupport(min, max + capabilities.StepHeight, z);
            }
            finally { scratch.Release(); }
        }

        // Columns are usually short and already close to sorted. Equal keys retain engine order.
        private static void Sort(ClientSurfaceRecord[] items, int count)
        {
            for (int i = 1; i < count; ++i)
            {
                ClientSurfaceRecord value = items[i];
                int j = i;
                while (j > 0 && (items[j - 1].BaseZ > value.BaseZ ||
                    (items[j - 1].BaseZ == value.BaseZ && items[j - 1].Height > value.Height)))
                {
                    items[j] = items[j - 1];
                    --j;
                }
                items[j] = value;
            }
        }

        private static int ScanGaps(ClientSurfaceRecord[] items, int count, in StartSupport start,
            in WalkerCapabilities caps)
        {
            int min = start.Low, z = Math.Max(start.Center, min);
            int result = Bottom, floor = Bottom, distance = int.MaxValue;
            // The synthetic ceiling is visited last, without consuming a slot in a full buffer.
            for (int i = 0; i <= count; ++i)
            {
                ClientSurfaceRecord boundary = i == count
                    ? new ClientSurfaceRecord(Ceiling, Ceiling, Ceiling, SurfaceFlags.Boundary) : items[i];
                if (boundary.Has(SurfaceFlags.NoDiagonal) && Math.Abs(boundary.AverageZ - z) <= 25)
                {
                    return boundary.AverageZ == Bottom ? floor : boundary.AverageZ;
                }
                if (!boundary.Has(SurfaceFlags.Boundary)) { continue; }
                if (boundary.BaseZ - min >= caps.PersonHeight)
                {
                    for (int j = i - 1; j >= 0; --j)
                    {
                        ClientSurfaceRecord candidate = items[j];
                        int landing = candidate.AverageZ;
                        if (!candidate.Has(Walkable) || landing < floor ||
                            boundary.BaseZ - landing < caps.PersonHeight) { continue; }

                        bool bank = candidate.Has(SurfaceFlags.Bank) && SwimPace.CanClimbBank(start.Center, landing);
                        if (!bank && !(candidate.Has(SurfaceFlags.Surface) && landing <= start.Top) &&
                            !(candidate.Has(SurfaceFlags.Bridge) && candidate.BaseZ <= start.Top)) { continue; }

                        int delta = Math.Abs(z - landing);
                        if (delta < distance)
                        {
                            distance = delta;
                            result = landing;
                        }
                    }
                }
                min = Math.Max(min, boundary.AverageZ);
                floor = Math.Max(floor, boundary.AverageZ);
            }
            return result;
        }

        // Evaluate one target with an already computed directional source range.
        public static MoveEvalResult CalculateNewZ<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in MoveRequest request, in StartSupport start, in WalkerCapabilities capabilities)
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            FineDelta offset = request.Offset;
            int x = request.StartX + offset.X, y = request.StartY + offset.Y, dir = request.Direction;
            if (request.ClientScratch == null)
            {
                return new MoveEvalResult(x, y, request.StartZ, dir, MoveFailureReason.MissingClientScratch);
            }
            TileColumn column;
            if (!capabilities.House.Contains(x, y) || !source.TryGetColumn(x, y, out column) || !column.IsAvailable)
            {
                return new MoveEvalResult(x, y, request.StartZ, dir, MoveFailureReason.OutOfBounds);
            }
            ClientSurfaceWorkspace scratch = request.ClientScratch.Acquire();
            try
            {
                int count = CreateItemList(ref source, ref footprints, column, capabilities, request.FineTarget,
                    ref scratch.Target);
                Sort(scratch.Target, count);
                int z = count == 0 ? Bottom : ScanGaps(scratch.Target, count, start, capabilities);
                return z == Bottom
                    ? new MoveEvalResult(x, y, request.StartZ, dir, MoveFailureReason.NoDestination)
                    : new MoveEvalResult(x, y, z, dir);
            }
            finally { scratch.Release(); }
        }

        public static MoveEvalResult EvaluateStep<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in MoveRequest request, in WalkerCapabilities capabilities)
            where TSource : struct, IColumnSource where TFootprints : struct, IFootprintSource
        {
            StartSupport start = CalculateMinMaxZ(ref source, ref footprints, request, capabilities);
            return CalculateNewZ(ref source, ref footprints, request, start, capabilities);
        }
    }
}
