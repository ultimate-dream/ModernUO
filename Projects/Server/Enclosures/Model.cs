// Canonical shared implementation. C# 7.3, no dependencies; task shared:sync distributes it.
using System;
using System.Collections.Generic;

namespace Uohd.Enclosures
{
    public static class EnclosureConstants
    {
        public const int RoomClearance = 16;
        public const int ExteriorStepUp = Uohd.World.Shapes.KneeHeight;
        public const int CapClearance = 10, LinkOverlap = 10, AtriumFloorDelta = 14;
        public const int SolidStack = 15, StackFoot = 5, LowWallHeight = 8;
        public const double SeeThroughOpacity = 0.7;
        public const int BlockAbove = 15, BlockBelow = 2, CutawayClearance = 18;
        public const int ChunkSize = 16, Cells = 22, LightMargin = 6, LocalPeelRadius = 7;
        public const int Below = -32768, Sky = 32767;
        public static int ChunkOf(int tile) { return tile >= 0 ? tile / ChunkSize : (tile + 1) / ChunkSize - 1; }
    }

    public enum IntervalKind : byte { Solid, Air, Opening, LowWall, SeeThrough }
    public enum VolumeType : byte { Outdoor, EnclosedRoom, AtriumOrMezzanine, ArcadeOrPorch, Underpass }
    public enum RoofNormal : byte { Flat, TiltN, TiltS, TiltE, TiltW, GableRidge, Valley }
    public enum PieceClass : byte { None, Wall, LowWall, Opening, SeeThrough, Floor, Roof, Block, Fire, Light, Door }
    public enum Facing : byte { None, North, East, South, West }

    public sealed class Aperture
    {
        public int Start, End, Sill, Lintel; // along footprint's long axis, [start,end), relative heights
        public bool Passable;
    }

    public sealed class StructuralShape
    {
        public PieceClass Class;
        public int Top, ArtTop;
        public Facing Facing;
        public Aperture[] Apertures = new Aperture[0];
        public uint[] Footprint; // 22 rows, independent of existing movement/light footprints
        public Uohd.World.ShapeGeometry Geometry;
        // Room height bands follow the gameplay support/cap plane of placed floors
        // and roofs; finite geometry still supplies their horizontal coverage.
        public bool GameplaySurface;
    }

    public struct LandSurface
    {
        public int NorthWest, NorthEast, SouthEast, SouthWest;
        // Same diagonal as UO's land triangulation: preserve all four corners.
        public int HeightAt(double x, double y)
        {
            if (Math.Abs(NorthWest - SouthEast) > Math.Abs(NorthEast - SouthWest))
            {
                return (int)Math.Floor(x + y <= 22 ? NorthWest + ((NorthEast - NorthWest) * x + (SouthWest - NorthWest) * y) / 22
                    : SouthEast + ((SouthWest - SouthEast) * (22 - x) + (NorthEast - SouthEast) * (22 - y)) / 22);
            }
            return (int)Math.Floor(x >= y ? NorthWest + ((NorthEast - NorthWest) * x + (SouthEast - NorthEast) * y) / 22
                : NorthWest + ((SouthEast - SouthWest) * x + (SouthWest - NorthWest) * y) / 22);
        }
    }

    public sealed class StructuralPiece
    {
        public int Graphic, X, Y, Z, Height;
        public bool Bridge, Roof, Surface, Wall, Door, Open;
        public int SubX, SubY;
        public StructuralShape Shape;
        public int Top { get { return Z + (Shape != null ? Shape.Top : Bridge ? Height / 2 : Height); } }
    }

    public sealed class ColumnInput
    {
        public int X, Y;
        public LandSurface? Land;
        public readonly List<StructuralPiece> Pieces = new List<StructuralPiece>();
    }

    public struct ColumnInterval
    {
        public int Bottom, Top;
        public IntervalKind Kind;
        public bool Support; // top surface can support a walking body
        public bool Passable; // Opening only: arch versus movement-blocking window
        public ColumnInterval(int bottom, int top, IntervalKind kind, bool passable = false, bool support = false) { Bottom = bottom; Top = top; Kind = kind; Passable = passable; Support = support; }
    }

    public sealed class AirSpan
    {
        public int Floor, Cap;
        public ulong VolumeId, WingId;
        public VolumeType Type;
        public int SkyDist = -1; // shortest air-link graph distance; -1 means no path to known sky
        public bool Supported; // floor comes from land or an explicitly supporting surface
        public bool Boundary; // region stops before enclosure can be proved
    }

    public sealed class CellRegion
    {
        public int X0, Y0, X1, Y1; // tile-local fine cells, exclusive max
        public ColumnInterval[] Intervals = new ColumnInterval[0];
        public AirSpan[] Air = new AirSpan[0];
    }

    public sealed class RoofSurface
    {
        public int Z, Top, Graphic;
        public RoofNormal Normal;
    }

    public struct WallPiece
    {
        public Facing Facing; public PieceClass Class; public int Bottom, Top;
    }

    public sealed class EnclosureColumn
    {
        public int X, Y;
        public LandSurface? Land;
        public CellRegion[] Regions = new CellRegion[0];
        public RoofSurface[] Roofs = new RoofSurface[0];
        public RoofSurface[] Slabs = new RoofSurface[0]; // floors and roofs: horizontal ceiling ownership
        public WallPiece[] Walls = new WallPiece[0]; // tall wall-class pieces: doorway (threshold) detection; not serialized
        public CellRegion At(int cellX, int cellY)
        {
            foreach (var r in Regions)
            {
                if (cellX >= r.X0 && cellX < r.X1 && cellY >= r.Y0 && cellY < r.Y1) { return r; }
            }
            return null;
        }
    }

    public sealed class EdgeBarrier
    {
        // Plane at X (vertical=true) or Y; Along0..Along1 is the other fine axis.
        public int X, Y, Along0, Along1, Bottom, Top;
        public bool Vertical;
        public IntervalKind Kind;
    }

    public struct SpatialStamp
    {
        public ulong VolumeId, WingId;
        public int Floor, Cap;
        public VolumeType Type;
        public bool OnRoofTop, Known;
    }

    public struct ChunkKey : IEquatable<ChunkKey>
    {
        public int Map, X, Y;
        public ChunkKey(int map, int x, int y) { Map = map; X = x; Y = y; }
        public bool Equals(ChunkKey b) { return Map == b.Map && X == b.X && Y == b.Y; }
        public override bool Equals(object b) { return b is ChunkKey && Equals((ChunkKey)b); }
        public override int GetHashCode() { return (Map * 397 ^ X) * 397 ^ Y; }
        public override string ToString() { return Map + "/" + X + "_" + Y; }
    }
}
