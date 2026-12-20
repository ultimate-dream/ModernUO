// Engine adapters supply tile facts and pass-specific eligibility, never live engine objects.
using System;

namespace Uohd.WorldModels
{
    public enum ColumnPass
    {
        CollisionFloor, CollisionBlockers, Support, Clearance, WaterSupport, WetLanding, Placement, MobileBlocking
    }

    public enum TileItemKind
    {
        Static, Multi, Item, Mobile
    }

    [Flags]
    public enum TileItemFlags
    {
        None = 0,
        Surface = 1 << 0,
        Impassable = 1 << 1,
        Bridge = 1 << 2,
        Wet = 1 << 3,
        Wall = 1 << 4,
        Door = 1 << 5,
        Movable = 1 << 6,
        Visible = 1 << 7,
        Parented = 1 << 8,
        MultiRoot = 1 << 9, // dynamic multi owner, distinct from Multi components
        BlocksFit = 1 << 10,
        HiddenContainer = 1 << 11,
        NoDiagonal = 1 << 12,
        Hover = 1 << 13,
        AccessDenied = 1 << 14,
        OutOfRange = 1 << 15, // graphic outside the engine's item table
        Ignored = 1 << 16,    // excluded by the adapter for this pass
        SpellField = 1 << 17,
        Stair = 1 << 18,
        Roof = 1 << 19,
        Foliage = 1 << 20,
        Window = 1 << 21,
        Destroyed = 1 << 22,
        PassableDoor = 1 << 23,
        IgnoreMobile = 1 << 24 // e.g. hidden staff during wet landing checks
    }

    [Flags]
    public enum LandFlags
    {
        None = 0,
        Available = 1 << 0, // a column can be available without a land tile
        HasLand = 1 << 1,
        Ignored = 1 << 2,
        Stretched = 1 << 3,
        Impassable = 1 << 4,
        Wet = 1 << 5,
        Surface = 1 << 6,
        NoDiagonal = 1 << 7
    }

    public readonly struct TileColumn
    {
        public readonly int X, Y, Graphic, RawZ, LowZ, AverageZ, TopZ;
        // ClassicUO's four corners in UO Z units are RawZ, RightZ, BottomZ, LeftZ.
        // TopZ is the maximum elevation, not a corner.
        public readonly int RightZ, BottomZ, LeftZ;
        public readonly LandFlags Flags;

        public TileColumn(int x, int y, LandFlags flags = LandFlags.Available, int graphic = 0,
            int rawZ = 0, int lowZ = 0, int averageZ = 0, int topZ = 0,
            int rightZ = 0, int bottomZ = 0, int leftZ = 0)
        {
            X = x;
            Y = y;
            Flags = flags;
            Graphic = graphic;
            RawZ = rawZ;
            LowZ = lowZ;
            AverageZ = averageZ;
            TopZ = topZ;
            RightZ = rightZ;
            BottomZ = bottomZ;
            LeftZ = leftZ;
        }

        public bool IsAvailable => (Flags & LandFlags.Available) != 0;
        public bool HasLand => (Flags & LandFlags.HasLand) != 0;
        public bool IsIgnored => (Flags & LandFlags.Ignored) != 0;
        public bool IsStretched => (Flags & LandFlags.Stretched) != 0;
        public bool IsImpassable => (Flags & LandFlags.Impassable) != 0;
        public bool IsWet => (Flags & LandFlags.Wet) != 0;
        public bool IsSurface => (Flags & LandFlags.Surface) != 0;
        public bool IsNoDiagonal => (Flags & LandFlags.NoDiagonal) != 0;

        private int Corner(int index)
        {
            switch (index & 3)
            {
                case 1: return RightZ;
                case 2: return BottomZ;
                case 3: return LeftZ;
                default: return RawZ;
            }
        }

        public int DirectionalZ(int direction)
        {
            if (!IsStretched) { return AverageZ; }
            int index = direction >> 1;
            int next = Corner(index + 1);
            return (direction & 1) != 0 ? next : (Corner(index) + next) >> 1;
        }
    }

    public readonly struct TileItemSample
    {
        public readonly TileItemKind Kind;
        public readonly int Graphic, BaseZ, RawHeight, CalcHeight;
        public readonly sbyte SubX, SubY;
        public readonly TileItemFlags Flags;
        public readonly ushort Hue;
        public readonly uint Serial;

        public TileItemSample(TileItemKind kind, int graphic, int baseZ, int rawHeight,
            TileItemFlags flags, sbyte subX = 0, sbyte subY = 0, ushort hue = 0, uint serial = 0)
        {
            Kind = kind;
            Graphic = graphic;
            BaseZ = baseZ;
            RawHeight = rawHeight;
            CalcHeight = (flags & TileItemFlags.Bridge) != 0 ? rawHeight / 2 : rawHeight;
            Flags = flags;
            SubX = subX;
            SubY = subY;
            Hue = hue;
            Serial = serial;
        }

        public bool Has(TileItemFlags flags) => (Flags & flags) == flags;
        public bool IsSurface => Has(TileItemFlags.Surface);
        public bool IsImpassable => Has(TileItemFlags.Impassable);
        public bool IsBridge => Has(TileItemFlags.Bridge);
        public bool IsWet => Has(TileItemFlags.Wet);
        public bool IsWall => Has(TileItemFlags.Wall);
        public bool IsDoor => Has(TileItemFlags.Door);
        public bool IsMovable => Has(TileItemFlags.Movable);
        public bool IsVisible => Has(TileItemFlags.Visible);
        public bool IsRoof => Has(TileItemFlags.Roof);
        public bool IsStair => Has(TileItemFlags.Stair);
        public bool Destroyed => Has(TileItemFlags.Destroyed);
        public bool IsIgnored => (Flags & (TileItemFlags.Ignored | TileItemFlags.Destroyed)) != 0;
    }

    public readonly struct FineTarget
    {
        public readonly bool Valid;
        public readonly int X, Y;
        public static readonly FineTarget None = default(FineTarget);

        public FineTarget(int x, int y)
        {
            Valid = true;
            X = x;
            Y = y;
        }

        // Only call after a successful fine sweep. Turns, jumps and ordinary steps use None.
        public static FineTarget ForCrossing(in FineBody body, int destinationX, int destinationY)
        {
            return body.Radius > 0 && (body.TileX != destinationX || body.TileY != destinationY)
                ? new FineTarget(destinationX, destinationY) : None;
        }
    }

    public readonly struct FineBody
    {
        public readonly int TileX, TileY, Z, Radius;
        public readonly sbyte SubX, SubY;
        public readonly bool Swimming;

        public FineBody(int tileX, int tileY, int z, sbyte subX, sbyte subY, int radius, bool swimming = false)
        {
            TileX = tileX;
            TileY = tileY;
            Z = z;
            SubX = subX;
            SubY = subY;
            Radius = radius;
            Swimming = swimming;
        }
    }

    public interface ITileVisitor
    {
        // Return false to stop this scan immediately.
        bool Visit(in TileItemSample sample);
    }

    public interface IColumnSource
    {
        bool TryGetColumn(int x, int y, out TileColumn column);

        // Preserve engine order. Stop immediately when visitor.Visit returns false.
        // Each call owns its cursor and any pooled resources. A visitor may perform
        // independent nested scans of the same column, even with the same pass.
        void Visit<TVisitor>(in TileColumn column, ColumnPass pass, ref TVisitor visitor)
            where TVisitor : struct, ITileVisitor;
    }

    public interface IFootprintSource
    {
        int WalkOverhangTiles { get; }
        bool ModelsLoaded { get; }
        bool TryGetModel(int graphic, out CompiledWorldModel model);

        // Borrowed read-only 22-row mask, never allocated per query. Null means no
        // footprint. An all-zero mask is an explicit, empty footprint.
        uint[] GetCollisionRows(int graphic);
    }
}
