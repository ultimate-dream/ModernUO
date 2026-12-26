// uohd shared rigid-body physics. CANONICAL COPY: shared/physics/SpherePhysics.cs in the uohd
// workspace. `task physics:sync` copies it into the client and both servers; edit it there and
// re-sync, never one of the copies.
//
// The same simulation runs on the server (authoritative) and the client (prediction), so it is
// written to be bit-for-bit deterministic on every runtime (.NET Framework/Mono and .NET 10):
// integer fixed-point only, a baked integer sine table, no floating point in any result. It is
// also C# 7.3, the language version ServUO builds with.
//
// Units: horizontal and vertical lengths are fixed-point tiles, One = 90112 per tile edge
// (22 * 4096, so a uohd fine unit, 1/22 tile, is exactly 4096); time is ticks of TickMs; angles
// are binary (65536 = one turn), measured from +X (east) toward +Y (south), with sines and
// cosines scaled by TrigOne (65536).
// A position's integer tile is the one whose center is nearest, matching the uohd fine grid: a
// tile's center is at T * One, and the signed fine sub-position (-11..+10, PROTOCOL.md) is the
// offset from the center in FineUnits, rounded down.
// Heights convert from UO z units by the rendering scale (a tile edge is 31.11 px, a z unit 4 px),
// i.e. 70 z units per 9 tiles.
//
// Bodies roll or slide with a shape-dependent footprint. The body terrain adapters include
// static art, multis and stationary props. Moving items contact one another in StepWorld.

namespace Uohd.Physics
{
    public enum BodyShape : byte
    {
        Sphere = 0,
        Box = 1,
        Barrel = 2,
        Firework = 3,
        Spark = 4,
        Flash = 5,
        SparkFlash = 6,
        GiftCube = 7,
        GiftLong = 8,
        GiftTall = 9
    }

    public struct BodyState
    {
        public BodyShape Shape;
        public long X, Y, Z;    // Z is the bottom of the body
        public long VX, VY, VZ; // per tick
        public int Yaw;         // facing (box) or axis direction (lying barrel), binary angle
        public int YawRate;     // per tick
        public bool Grounded;
        public bool Asleep;     // at rest; not simulated until disturbed
        public bool Upright;    // barrel standing on its end
    }

    public struct SphereStatic
    {
        public int Z, Height, Graphic;
        public sbyte SubX, SubY;
        public bool Roof;
        public bool Impassable, Surface, Bridge, Wet, Wall;
    }

    public interface ISphereTerrain
    {
        /// <summary>Land tile at (x, y). False if unknown (e.g. not loaded); treated as flat.</summary>
        bool GetLand(int x, int y, out int z, out bool impassable);

        /// <summary>Static tiles at (x, y), written to buffer; returns how many.</summary>
        int GetStatics(int x, int y, SphereStatic[] buffer);
    }

    public interface IProjectileTerrain : ISphereTerrain
    {
        int GetProjectileStatics(int x, int y, SphereStatic[] buffer);
    }

    public static partial class SpherePhysics
    {
        public const int TickMs = 50;
        public const long One = 90112;
        public const long FineUnit = One / 22;
        public const long TrigOne = 65536;
        public const int Turn = 65536;
        public const int QuarterTurn = Turn / 4;

        // Shape dimensions (tiles).
        public const long SphereRadius = One / 2;
        public const long BoxSide = One * 3 / 4;
        public const long BarrelRadius = One * 3 / 10;
        public const long BarrelLength = One * 8 / 10;

        // Full extents in local coordinates. Length follows the body's yaw.
        public static void GiftDimensions(BodyShape shape, out long length, out long width, out long height)
        {
            switch (shape)
            {
                case BodyShape.GiftCube:
                    length = width = height = BoxSide;
                    return;
                case BodyShape.GiftLong:
                    length = One * 11 / 10;
                    width = One * 3 / 5;
                    height = One * 9 / 20;
                    return;
                case BodyShape.GiftTall:
                    length = width = One * 3 / 5;
                    height = One;
                    return;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(shape));
            }
        }

        // Mobiles kick from this far beyond a body's radius, and only while stepping toward it.
        public const long MobileRadius = One * 15 / 100;

        // 9.8 tiles/s^2 (a tile is about a metre next to a ~1.8-tile human), per tick^2.
        public const long Gravity = One * 98 / 10 / 400;

        // Resistances as fractions of gravity, per tick^2.
        public const long RollFriction = Gravity * 8 / 100;   // sphere
        public const long BarrelRollFriction = Gravity * 6 / 100;
        public const long SlideFriction = Gravity * 35 / 100; // boxes, standing barrels, barrels along their axis

        public const long MaxSpeed = One * 3 / 4;             // 15 tiles/s
        public const long KickWalkSpeed = One * 25 / 10 / 20; // 2.5 tiles/s
        public const long KickRunSpeed = One * 5 / 20;        // 5 tiles/s

        // Restitution as fractions of One.
        public const long GroundRestitution = One * 45 / 100;
        public const long WallRestitution = One * 60 / 100;
        public const long BoxWallRestitution = One * 30 / 100;
        public const long BodyRestitution = One * 50 / 100;

        // Slowest vertical impact that still bounces, per tick (0.6 tiles/s).
        public const long BounceMinSpeed = One * 6 / 10 / 20;

        public const int StepUpZ = 3;  // highest ledge a body rolls up onto, in UO z
        public const int SnapDownZ = 1; // drop it follows without leaving the ground, at rest

        // While moving it also follows ground falling away by up to this much per unit travelled
        // (a fraction of One), so it hugs slopes gentler than 1:2 and only takes off at real drops.
        public const long SnapSlope = One / 2;

        // Spin: yaw decay per tick (fraction of One kept) and the yaw rate an off-centre kick adds per
        // tile of lever and tile/tick of impulse.
        public const long SpinDamping = One * 92 / 100;
        public const long SpinGain = 16384;

        // Horizontal half-span of the slope sample.
        private const long SlopeProbe = One / 4;

        // sin over a quarter turn in 256 steps (scaled by TrigOne), generated once; full-circle values by symmetry.
        private static readonly int[] _sinQuarter =
        {
            0, 402, 804, 1206, 1608, 2010, 2412, 2814, 3216, 3617, 4019, 4420, 4821, 5222, 5623, 6023,
            6424, 6824, 7224, 7623, 8022, 8421, 8820, 9218, 9616, 10014, 10411, 10808, 11204, 11600, 11996, 12391,
            12785, 13180, 13573, 13966, 14359, 14751, 15143, 15534, 15924, 16314, 16703, 17091, 17479, 17867, 18253, 18639,
            19024, 19409, 19792, 20175, 20557, 20939, 21320, 21699, 22078, 22457, 22834, 23210, 23586, 23961, 24335, 24708,
            25080, 25451, 25821, 26190, 26558, 26925, 27291, 27656, 28020, 28383, 28745, 29106, 29466, 29824, 30182, 30538,
            30893, 31248, 31600, 31952, 32303, 32652, 33000, 33347, 33692, 34037, 34380, 34721, 35062, 35401, 35738, 36075,
            36410, 36744, 37076, 37407, 37736, 38064, 38391, 38716, 39040, 39362, 39683, 40002, 40320, 40636, 40951, 41264,
            41576, 41886, 42194, 42501, 42806, 43110, 43412, 43713, 44011, 44308, 44604, 44898, 45190, 45480, 45769, 46056,
            46341, 46624, 46906, 47186, 47464, 47741, 48015, 48288, 48559, 48828, 49095, 49361, 49624, 49886, 50146, 50404,
            50660, 50914, 51166, 51417, 51665, 51911, 52156, 52398, 52639, 52878, 53114, 53349, 53581, 53812, 54040, 54267,
            54491, 54714, 54934, 55152, 55368, 55582, 55794, 56004, 56212, 56418, 56621, 56823, 57022, 57219, 57414, 57607,
            57798, 57986, 58172, 58356, 58538, 58718, 58896, 59071, 59244, 59415, 59583, 59750, 59914, 60075, 60235, 60392,
            60547, 60700, 60851, 60999, 61145, 61288, 61429, 61568, 61705, 61839, 61971, 62101, 62228, 62353, 62476, 62596,
            62714, 62830, 62943, 63054, 63162, 63268, 63372, 63473, 63572, 63668, 63763, 63854, 63944, 64031, 64115, 64197,
            64277, 64354, 64429, 64501, 64571, 64639, 64704, 64766, 64827, 64884, 64940, 64993, 65043, 65091, 65137, 65180,
            65220, 65259, 65294, 65328, 65358, 65387, 65413, 65436, 65457, 65476, 65492, 65505, 65516, 65525, 65531, 65535,
            65536
        };

        [System.ThreadStatic]
        private static SphereStatic[] _statics;

        private struct RoofPlacement
        {
            public Uohd.World.ShapeGeometry Geometry;
            public Uohd.World.Shapes.Structure Wall;
            public int X, Y, Z, Graphic;
        }
        [System.ThreadStatic] private static RoofPlacement[] _roofPieces;
        [System.ThreadStatic] private static RoofPlacement[] _roofWalls;
        [System.ThreadStatic] private static Uohd.World.RoofJointCache _roofJoints;
        [System.ThreadStatic] private static Uohd.World.WallCourseJointCache _courseJoints;
        [System.ThreadStatic] private static Uohd.World.GableFill _gableFill;
        [System.ThreadStatic] private static System.Action<int, int, System.Collections.Generic.List<Uohd.World.FillPiece>> _fillRead;
        [System.ThreadStatic] private static ISphereTerrain _fillTerrain;
        [System.ThreadStatic] private static SphereStatic[] _fillStatics;

        // The gable fill's neighbourhood reads: statics, and the land's height.
        private static void ReadFill(int x, int y, System.Collections.Generic.List<Uohd.World.FillPiece> output)
        {
            int landZ; bool impassable;
            if (_fillTerrain.GetLand(x, y, out landZ, out impassable)) { output.Add(new Uohd.World.FillPiece(Uohd.World.FillPiece.Land, x, y, landZ)); }
            if (_fillStatics == null) { _fillStatics = new SphereStatic[64]; }
            var count = ProjectileStatics(_fillTerrain, x, y, _fillStatics);
            for (var i = 0; i < count; i++) { output.Add(new Uohd.World.FillPiece(_fillStatics[i].Graphic, x, y, _fillStatics[i].Z)); }
        }

        private static void AddRoofPiece(ref RoofPlacement[] buffer, ref int count, RoofPlacement piece)
        {
            if (buffer == null) { buffer = new RoofPlacement[64]; }
            else if (count == buffer.Length) { System.Array.Resize(ref buffer, buffer.Length * 2); }
            buffer[count++] = piece;
        }

        // ---------------------------------------------------------------- units

        public static long ZToQ(int z)
        {
            return (long)z * One * 9 / 70;
        }

        public static int QToZ(long q)
        {
            return (int)FloorDiv(q * 70, One * 9);
        }

        /// <summary>Tile containing a coordinate (the tile whose center is nearest).</summary>
        public static int TileOf(long q)
        {
            return (int)FloorDiv(q + One / 2, One);
        }

        /// <summary>uohd signed fine sub-position (-11..+10, 0 = center) of a coordinate within its tile.</summary>
        public static int SubOf(long q)
        {
            return (int)FloorDiv(q - TileOf(q) * One, FineUnit);
        }

        public static long FromTile(int tile, int sub)
        {
            return tile * One + sub * FineUnit;
        }

        /// <summary>Binary angle of a uohd 16-way facing (0 = north, clockwise).</summary>
        public static int YawOfFineFacing(int fine)
        {
            // North is -Y: a quarter turn counter-clockwise of +X.
            return ((fine & 15) * (Turn / 16) - QuarterTurn) & (Turn - 1);
        }

        /// <summary>Sine of a binary angle (1024 steps per turn), scaled by TrigOne.</summary>
        public static long Sin(int angle)
        {
            var i = (angle >> 6) & 1023;

            if (i < 256)
            {
                return _sinQuarter[i];
            }

            if (i < 512)
            {
                return _sinQuarter[512 - i];
            }

            if (i < 768)
            {
                return -_sinQuarter[i - 512];
            }

            return -_sinQuarter[1024 - i];
        }

        public static long Cos(int angle)
        {
            return Sin(angle + QuarterTurn);
        }

        /// <summary>Binary angle of the direction (x, y), to the nearest 1/1024 turn.</summary>
        public static int Atan2(long y, long x)
        {
            if (x == 0 && y == 0)
            {
                return 0;
            }

            // Best match against the table: exact, and cheap enough at the rate kicks happen.
            var len = Isqrt(x * x + y * y);
            var best = 0;
            var bestDot = long.MinValue;

            for (var i = 0; i < 1024; i++)
            {
                var a = i << 6;
                var dot = Cos(a) * x / len + Sin(a) * y / len;

                if (dot > bestDot)
                {
                    bestDot = dot;
                    best = a;
                }
            }

            return best;
        }

        public static long Isqrt(long n)
        {
            if (n <= 0)
            {
                return 0;
            }

            var x = (long)System.Math.Sqrt(n);
            if (x <= 0)
            {
                x = 1;
            }

            // Correct the float estimate using overflow-free division so the result is exact on every runtime.
            while (x > n / x)
            {
                x--;
            }

            while (x < long.MaxValue && x + 1 <= n / (x + 1))
            {
                x++;
            }

            return x;
        }

        private static long FloorDiv(long a, long b)
        {
            var q = a / b;

            if ((a % b != 0) && ((a < 0) != (b < 0)))
            {
                q--;
            }

            return q;
        }

        private static long Sign(long v)
        {
            return v > 0 ? 1 : v < 0 ? -1 : 0;
        }

        // ---------------------------------------------------------------- shapes

        /// <summary>Largest horizontal extent from the center: the leading edge against terrain.</summary>
        public static long RadiusOf(ref BodyState s)
        {
            switch (s.Shape)
            {
                case BodyShape.GiftLong:
                case BodyShape.GiftTall:
                case BodyShape.GiftCube:
                    GiftDimensions(s.Shape, out long length, out long width, out _);
                    return (length + width) * 28 / 100;
                case BodyShape.Box:
                    return BoxSide * 56 / 100; // between the half side and the half diagonal
                case BodyShape.Barrel:
                    return s.Upright ? BarrelRadius : BarrelLength / 2;
                default:
                    return SphereRadius;
            }
        }

        // Cheap rejection before computing the oriented footprint. Rectangular
        // corners can reach farther than the radius used for terrain sweeps.
        private static long ContactBound(ref BodyState s)
        {
            long radius = RadiusOf(ref s);
            return s.Shape == BodyShape.Sphere ? radius : radius * 3 / 2;
        }

        /// <summary>
        ///     Horizontal extent from the center toward the unit direction (nx, ny) (scaled by One): the support
        ///     of the footprint, a circle for spheres and standing barrels, a square for boxes and a
        ///     rectangle for lying barrels, so contacts happen at their sides rather than a bounding circle.
        /// </summary>
        public static long RadiusToward(ref BodyState s, long nx, long ny)
        {
            long half, halfAcross;

            switch (s.Shape)
            {
                case BodyShape.GiftCube:
                case BodyShape.GiftLong:
                case BodyShape.GiftTall:
                    GiftDimensions(s.Shape, out long length, out long width, out _);
                    half = length / 2;
                    halfAcross = width / 2;
                    break;
                case BodyShape.Box:
                    half = halfAcross = BoxSide / 2;
                    break;
                case BodyShape.Barrel when !s.Upright:
                    half = BarrelLength / 2;
                    halfAcross = BarrelRadius;
                    break;
                default:
                    return RadiusOf(ref s);
            }

            var cos = Cos(s.Yaw);
            var sin = Sin(s.Yaw);
            var along = (nx * cos + ny * sin) / TrigOne;
            var across = (-nx * sin + ny * cos) / TrigOne;

            return (System.Math.Abs(along) * half + System.Math.Abs(across) * halfAcross) / One;
        }

        public static long HeightOf(ref BodyState s)
        {
            switch (s.Shape)
            {
                case BodyShape.GiftCube:
                case BodyShape.GiftLong:
                case BodyShape.GiftTall:
                    GiftDimensions(s.Shape, out _, out _, out long height);
                    return height;
                case BodyShape.Box:
                    return BoxSide;
                case BodyShape.Barrel:
                    return s.Upright ? BarrelLength : BarrelRadius * 2;
                default:
                    return SphereRadius * 2;
            }
        }

        public static long MassOf(ref BodyState s)
        {
            switch (s.Shape)
            {
                case BodyShape.GiftCube:
                case BodyShape.GiftLong:
                case BodyShape.GiftTall:
                    return 3;
                case BodyShape.Box:
                    return 6;
                case BodyShape.Barrel:
                    return 4;
                default:
                    return 2;
            }
        }

        private static bool Rolls(ref BodyState s)
        {
            return s.Shape == BodyShape.Sphere || (s.Shape == BodyShape.Barrel && !s.Upright);
        }

        // ---------------------------------------------------------------- terrain

        private static SphereStatic[] Statics
        {
            get
            {
                if (_statics == null || _statics.Length < 256)
                {
                    _statics = new SphereStatic[256];
                }

                return _statics;
            }
        }

        private static long LandZAtTile(ISphereTerrain terrain, int x, int y, long fallback)
        {
            int z;
            bool impassable;

            return terrain.GetLand(x, y, out z, out impassable) ? ZToQ(z) : fallback;
        }

        /// <summary>
        ///     Ground height under (x, y) for a body whose bottom is at zRef: the land surface,
        ///     interpolated between tile centers, or a walkable static surface that is no higher than
        ///     a step above zRef, whichever is higher.
        /// </summary>
        public static long GroundAt(ISphereTerrain terrain, long x, long y, long zRef, int? walkZ = null,
            int stepUpZ = StepUpZ, bool jumpLanding = false)
        {
            var tx = (int)FloorDiv(x, One);
            var ty = (int)FloorDiv(y, One);
            var fx = x - tx * One;
            var fy = y - ty * One;

            var z00 = LandZAtTile(terrain, tx, ty, zRef);
            var z10 = LandZAtTile(terrain, tx + 1, ty, zRef);
            var z01 = LandZAtTile(terrain, tx, ty + 1, zRef);
            var z11 = LandZAtTile(terrain, tx + 1, ty + 1, zRef);

            var top = z00 + (z10 - z00) * fx / One;
            var bottom = z01 + (z11 - z01) * fx / One;
            var ground = walkZ.HasValue ? ZToQ(walkZ.Value) : top + (bottom - top) * fy / One;

            var buffer = Statics;
            // A jump must see the same deck and plank surfaces as its clearance
            // sweep. Ordinary rigid bodies use only static map geometry.
            var tileX = TileOf(x);
            var tileY = TileOf(y);
            var count = jumpLanding ? ProjectileStatics(terrain, tileX, tileY, buffer)
                                    : terrain.GetStatics(tileX, tileY, buffer);
            var stepLimit = zRef + ZToQ(stepUpZ);

            for (var i = 0; i < count; i++)
            {
                var s = buffer[i];

                if (jumpLanding ? !s.Surface || s.Impassable || s.Wet : !s.Surface && !s.Roof)
                {
                    continue;
                }

                Uohd.WorldModels.CompiledWorldModel model;
                if (!jumpLanding && Uohd.WorldModels.WorldModelCollision.TryGetModel(s.Graphic, out model))
                {
                    var lx64 = (int)ToModelXY64(x, tileX, s.SubX);
                    var ly64 = (int)ToModelXY64(y, tileY, s.SubY);
                    var limit64 = (int)ToModelZ64(stepLimit, s.Z);
                    int supportZ64;
                    if (model.TryGetSupportZ(lx64, ly64, limit64, out supportZ64))
                    {
                        var modelSurface = ZToQ(s.Z) + (long)supportZ64 * One * 9L / (70L * Uohd.WorldModels.WorldModelPack.Scale);
                        if (modelSurface > ground)
                        {
                            ground = modelSurface;
                        }
                        continue;
                    }
                }

                var surface = ZToQ(s.Z + (s.Bridge ? s.Height / 2 : s.Height));

                if (surface <= stepLimit && surface > ground)
                {
                    ground = surface;
                }
            }

            return ground;
        }

        // Sample the actual roof under a fine-grid point. A roof above the
        // flight band, a wall or a neighbouring tile must never attract a flyer.
        // Use 1/64 Z here so each foot can follow a slope between whole Z steps.
        public static bool TryRoofZ64(IJumpTerrain terrain, int x, int y, int minZ, int maxZ, out int z64)
        {
            const int scale = Uohd.WorldModels.WorldModelPack.Scale;
            int tx = TileOf(x * FineUnit), ty = TileOf(y * FineUnit);
            var tiles = Statics;
            int count = ProjectileStatics(terrain, tx, ty, tiles);
            z64 = int.MinValue;
            for (int i = 0; i < count; i++)
            {
                var tile = tiles[i];
                if (!tile.Roof || tile.Wet || tile.Wall || tile.Z > maxZ) continue;
                int u = x - tx * 22 + 11 - tile.SubX, v = y - ty * 22 + 11 - tile.SubY;
                int top;
                Uohd.WorldModels.CompiledWorldModel model;
                if (Uohd.WorldModels.WorldModelCollision.TryGetModel(tile.Graphic, out model) && model.Triangles.Length > 0)
                {
                    if (!model.TryGetSupportZ(u * scale, v * scale, model.MaxZ, out top)) continue;
                }
                else
                {
                    var geometry = Uohd.World.Shapes.GetGeometry(tile.Graphic);
                    if (geometry != null && geometry.Detailed && geometry.Parts.Length > 0)
                    {
                        const int unit = Uohd.World.ShapeGeometry.Unit;
                        top = int.MinValue;
                        foreach (var part in geometry.Parts)
                            if (part.ContainsXY(u * unit, v * unit))
                                top = System.Math.Max(top, part.TopAt(u * unit, v * unit) * scale / unit);
                        if (top == int.MinValue) continue;
                    }
                    else
                    {
                        if ((uint)u >= 22 || (uint)v >= 22) continue;
                        top = System.Math.Max(1, tile.Height) * scale;
                    }
                }
                top += tile.Z * scale;
                if (top >= minZ * scale && top <= maxZ * scale && top > z64) z64 = top;
            }
            return z64 != int.MinValue;
        }

        public static bool TryRoofSupport(IJumpTerrain terrain, JumpPoint point, int low, int high, out int support)
        {
            support = 0;
            if (!TryRoofZ64(terrain, point.X, point.Y, low, high, out int center)) return false;
            int highest = center;
            const int r = Uohd.World.Shapes.BodyRadius;
            for (int dx = -r; dx <= r; dx += 2 * r)
            for (int dy = -r; dy <= r; dy += 2 * r)
            {
                if (TryRoofZ64(terrain, point.X + dx, point.Y + dy, low, high, out int z) &&
                    System.Math.Abs(z - center) <= 4 * 64)
                    highest = System.Math.Max(highest, z);
            }
            support = (int)-FloorDiv(-highest, 64);
            return true;
        }

        /// <summary>
        ///     Whether tile (x, y) blocks a body spanning [zBottom, zBottom + height): impassable land,
        ///     or an impassable static that rises above a step from the body's bottom.
        /// </summary>
        public static bool IsBlocked(ISphereTerrain terrain, int x, int y, long zBottom, long height)
        {
            int landZ;
            bool landImpassable;

            if (terrain.GetLand(x, y, out landZ, out landImpassable) && landImpassable)
            {
                return true;
            }

            var buffer = Statics;
            var count = terrain.GetStatics(x, y, buffer);
            var low = zBottom + ZToQ(StepUpZ);
            var high = zBottom + height;

            for (var i = 0; i < count; i++)
            {
                var s = buffer[i];

                if (!s.Impassable)
                {
                    continue;
                }

                var sz = ZToQ(s.Z);
                var top = ZToQ(s.Z + System.Math.Max(s.Height, 1));

                if (top > low && sz < high)
                {
                    return true;
                }
            }

            return false;
        }

        // Whether moving the body's center to (cx, cy) is blocked: checks unified 3D world/prop
        // collision when available (for future rigid-body items), or falls back to tile blocking.
        private static bool Blocks(ISphereTerrain terrain, ref BodyState s, long ex, long ey, long cx, long cy)
        {
            if (Uohd.WorldModels.WorldModelCollision.Loaded || terrain is IProjectileTerrain)
            {
                var stepLift = ZToQ(StepUpZ);
                var sweepHeight = System.Math.Max(FineUnit, HeightOf(ref s) - stepLift);
                PhysicsHit hit;
                if (SweepWorld(terrain, s.X, s.Y, s.Z + stepLift, cx, cy, s.Z + stepLift,
                    RadiusOf(ref s), sweepHeight, out hit, staticOnly: true))
                {
                    return true;
                }

                return GroundAt(terrain, cx, cy, s.Z) - s.Z > stepLift;
            }

            if (IsBlocked(terrain, TileOf(ex), TileOf(ey), s.Z, HeightOf(ref s)))
            {
                return true;
            }

            return GroundAt(terrain, cx, cy, s.Z) - s.Z > ZToQ(StepUpZ);
        }

        // ---------------------------------------------------------------- simulation

        /// <summary>A body of the given shape resting on the ground at (x, y), near height zRef.</summary>
        public static BodyState Rest(ISphereTerrain terrain, BodyShape shape, long x, long y, long zRef, int yaw)
        {
            var s = new BodyState
            {
                Shape = shape,
                X = x,
                Y = y,
                Yaw = yaw & (Turn - 1),
                Grounded = true,
                Asleep = true,
                Upright = shape == BodyShape.Barrel // barrels are placed standing
            };

            s.Z = GroundAt(terrain, x, y, zRef);
            return s;
        }

        /// <summary>
        ///     Advances every body one tick: each moves on its own, then overlapping pairs collide (in
        ///     array order, so both sides must pass bodies in the same order). notify[i] is set when
        ///     body i changed in a way worth an authoritative snapshot (impact, collision, rest).
        /// </summary>
        public static void StepWorld(BodyState[] bodies, int count, ISphereTerrain terrain, bool[] notify)
        {
            for (var i = 0; i < count; i++)
            {
                notify[i] = Step(ref bodies[i], terrain);
            }

            for (var i = 0; i < count; i++)
            {
                for (var j = i + 1; j < count; j++)
                {
                    if (Collide(ref bodies[i], ref bodies[j], terrain))
                    {
                        notify[i] = true;
                        notify[j] = true;
                    }
                }
            }
        }

        /// <summary>Advances one body one tick on its own. True on an impact or coming to rest.</summary>
        public static bool Step(ref BodyState s, ISphereTerrain terrain)
        {
            if (s.Asleep)
            {
                return false;
            }

            var impact = false;

            if (s.Grounded && GroundMotion(ref s, terrain))
            {
                return true; // came to rest
            }

            ClampSpeed(ref s);

            // The rolling barrel integrates spin together with its directional
            // friction in GroundMotion. Other bodies keep spin until touchdown.
            if (s.YawRate != 0 && !(s.Grounded && s.Shape == BodyShape.Barrel && !s.Upright))
            {
                s.Yaw = (s.Yaw + s.YawRate) & (Turn - 1);
                if (s.Grounded)
                {
                    s.YawRate = (int)Decelerate(s.YawRate * SpinDamping / One, 4);
                }
            }

            // Horizontal motion, one axis at a time; a blocked axis bounces off the wall.
            var radius = RadiusOf(ref s);
            var wallRestitution = s.Shape == BodyShape.Sphere ? WallRestitution : BoxWallRestitution;

            if (s.VX != 0)
            {
                var nx = s.X + s.VX;

                if (Blocks(terrain, ref s, nx + Sign(s.VX) * radius, s.Y, nx, s.Y))
                {
                    s.VX = -s.VX * wallRestitution / One;
                    impact = true;
                }
                else
                {
                    s.X = nx;
                }
            }

            if (s.VY != 0)
            {
                var ny = s.Y + s.VY;

                if (Blocks(terrain, ref s, s.X, ny + Sign(s.VY) * radius, s.X, ny))
                {
                    s.VY = -s.VY * wallRestitution / One;
                    impact = true;
                }
                else
                {
                    s.Y = ny;
                }
            }

            // Vertical: follow the ground while on it, fall and bounce when it drops away.
            var ground = GroundAt(terrain, s.X, s.Y, s.Z, stepUpZ: s.Grounded ? StepUpZ : 0);

            if (s.Grounded)
            {
                var travelled = Isqrt(s.VX * s.VX + s.VY * s.VY);

                if (ground < s.Z - ZToQ(SnapDownZ) - travelled * SnapSlope / One)
                {
                    s.Grounded = false;
                    s.VZ = 0;
                }
                else
                {
                    s.Z = ground;
                    s.VZ = 0;
                }
            }

            if (!s.Grounded)
            {
                s.VZ -= Gravity;
                // Items released during a climb can travel upward for several
                // ticks. Clip that travel to the underside of any ceiling.
                if (s.VZ > 0 && SweepWorld(terrain, s.X, s.Y, s.Z, s.X, s.Y, s.Z + s.VZ,
                    radius, HeightOf(ref s), out var ceiling, staticOnly: true))
                {
                    s.Z += s.VZ * ceiling.Fraction / HitFractionOne;
                    s.VZ = -s.VZ * GroundRestitution / One;
                    return true;
                }
                s.Z += s.VZ;

                if (s.Z <= ground)
                {
                    s.Z = ground;

                    if (-s.VZ > BounceMinSpeed)
                    {
                        // Impact sheds tangential speed too. Otherwise a fast
                        // drop can skate across an entire town before stopping.
                        long loss = System.Math.Min(One / 4, -s.VZ / 2);
                        s.VX = s.VX * (One - loss) / One;
                        s.VY = s.VY * (One - loss) / One;
                        s.VZ = -s.VZ * GroundRestitution / One;
                    }
                    else
                    {
                        s.VZ = 0;
                        s.Grounded = true;
                    }

                    impact = true;
                }
            }

            return impact;
        }

        public static long FireworkRadius(BodyShape shape)
        {
            return shape == BodyShape.Spark ? FineUnit : FineUnit * 2;
        }

        public static bool IsFireworkFlash(BodyShape shape)
        {
            return shape == BodyShape.Flash || shape == BodyShape.SparkFlash;
        }

        private static int ProjectileStatics(ISphereTerrain terrain, int x, int y, SphereStatic[] buffer)
        {
            var projectileTerrain = terrain as IProjectileTerrain;
            return projectileTerrain == null ? terrain.GetStatics(x, y, buffer) : projectileTerrain.GetProjectileStatics(x, y, buffer);
        }

        // Delegates to SweepWorld so projectiles and character jumps share unified 3D world/prop collision.
        private static bool ProjectileBlocked(ISphereTerrain terrain, long fromX, long fromY, long fromZ,
            long x, long y, long z, long radius, long height = 0, int? supportZ = null,
            bool waterLanding = false, int? jumpStartZ = null)
        {
            PhysicsHit hit;
            return SweepWorld(terrain, fromX, fromY, fromZ, x, y, z, radius, height, out hit, supportZ, waterLanding, jumpStartZ);
        }

        public static bool StepFirework(ref BodyState s, ISphereTerrain terrain)
        {
            if (s.Asleep || IsFireworkFlash(s.Shape))
            {
                return false;
            }

            s.VZ -= Gravity;
            var length = System.Math.Max(System.Math.Abs(s.VX), System.Math.Max(System.Math.Abs(s.VY), System.Math.Abs(s.VZ)));
            var steps = (int)System.Math.Max(1, (length + FineUnit - 1) / FineUnit);
            // Bound malformed snapshots without changing normal high-speed trajectories.
            steps = System.Math.Min(steps, 512);
            var impact = false;
            var radius = FireworkRadius(s.Shape);
            for (var i = 0; i < steps; i++)
            {
                var dx = s.VX / steps;
                var dy = s.VY / steps;
                var dz = s.VZ / steps;
                PhysicsHit hit;
                if (SweepWorld(terrain, s.X, s.Y, s.Z, s.X + dx, s.Y + dy, s.Z + dz, radius, radius * 2, out hit))
                {
                    var safeFrac = hit.Fraction > 0 ? hit.Fraction - 1 : 0;
                    s.X += dx * safeFrac / HitFractionOne;
                    s.Y += dy * safeFrac / HitFractionOne;
                    s.Z += dz * safeFrac / HitFractionOne;
                    var restitution = System.Math.Abs(hit.NormalZ) * 2 > System.Math.Abs(hit.NormalX) + System.Math.Abs(hit.NormalY)
                        ? GroundRestitution
                        : WallRestitution;
                    ReflectVelocity(ref s.VX, ref s.VY, ref s.VZ, hit.NormalX, hit.NormalY, hit.NormalZ, restitution);
                    impact = true;
                    break;
                }

                s.X += dx;
                s.Y += dy;
                s.Z += dz;
            }
            return impact;
        }

        /// <summary>Ballistic launch; samples ceilings along the route and shortens flight indoors.</summary>
        public static BodyState LaunchFirework(ISphereTerrain terrain, long x, long y, long z, long targetX, long targetY, long targetZ)
        {
            var radius = FireworkRadius(BodyShape.Firework);
            var apex = System.Math.Max(z, targetZ) + One * 2;
            var buffer = new SphereStatic[256];
            var samples = (int)(System.Math.Max(System.Math.Abs(targetX - x), System.Math.Abs(targetY - y)) / (One / 2)) + 1;
            for (var i = 0; i <= samples; i++)
            {
                var px = x + (targetX - x) * i / samples;
                var py = y + (targetY - y) * i / samples;
                var count = ProjectileStatics(terrain, TileOf(px), TileOf(py), buffer);
                for (var j = 0; j < count; j++)
                {
                    var tile = buffer[j];
                    Uohd.WorldModels.CompiledWorldModel model;
                    var ceiling = Uohd.WorldModels.WorldModelCollision.TryGetModel(tile.Graphic, out model) && model.Triangles.Length > 0
                        ? ZToQ(tile.Z) + (long)model.MinZ * One * 9L / (70L * Uohd.WorldModels.WorldModelPack.Scale)
                        : ZToQ(tile.Z);
                    if ((tile.Surface || tile.Roof || tile.Impassable) && ceiling > System.Math.Max(z, targetZ) + radius * 2)
                    {
                        apex = System.Math.Min(apex, ceiling - radius * 2 - FineUnit);
                    }
                }
            }

            apex = System.Math.Max(apex, System.Math.Max(z, targetZ) + FineUnit);
            // For semi-implicit Euler, z(n) = z0 + n*vz - g*n*(n+1)/2.
            var up = System.Math.Sqrt(2.0 * (apex - z) / Gravity);
            var down = System.Math.Sqrt(2.0 * (apex - targetZ) / Gravity);
            var ticks = System.Math.Max(2, (int)System.Math.Floor(up + down));
            return new BodyState
            {
                Shape = BodyShape.Firework, X = x, Y = y, Z = z,
                VX = (targetX - x) / ticks, VY = (targetY - y) / ticks,
                VZ = (targetZ - z) / ticks + Gravity * (ticks + 1) / 2
            };
        }

        // Slope pull, friction and spin while on the ground. True when the body comes to rest.
        private static bool GroundMotion(ref BodyState s, ISphereTerrain terrain)
        {
            long ax = 0, ay = 0;

            if (Rolls(ref s))
            {
                var gradX = (GroundAt(terrain, s.X + SlopeProbe, s.Y, s.Z) - GroundAt(terrain, s.X - SlopeProbe, s.Y, s.Z)) * One / (2 * SlopeProbe);
                var gradY = (GroundAt(terrain, s.X, s.Y + SlopeProbe, s.Z) - GroundAt(terrain, s.X, s.Y - SlopeProbe, s.Z)) * One / (2 * SlopeProbe);

                // Rolling down a slope: a = k g sin(theta), k = 5/7 for a sphere, 2/3 for a cylinder.
                if (s.Shape == BodyShape.Sphere)
                {
                    ax = -5 * Gravity * gradX / (7 * One);
                    ay = -5 * Gravity * gradY / (7 * One);
                }
                else
                {
                    // A lying barrel only rolls across its axis.
                    var rx = -Sin(s.Yaw);
                    var ry = Cos(s.Yaw);
                    var along = (gradX * rx + gradY * ry) / TrigOne;
                    var a = -2 * Gravity * along / (3 * One);

                    ax = a * rx / TrigOne;
                    ay = a * ry / TrigOne;
                }
            }

            s.VX += ax;
            s.VY += ay;

            if (s.Shape == BodyShape.Barrel && !s.Upright)
            {
                // Spin turns the axis; the barrel keeps rolling across its new axis.
                var cos = Cos(s.Yaw);
                var sin = Sin(s.Yaw);
                var va = (s.VX * cos + s.VY * sin) / TrigOne;   // along the axis
                var vr = (-s.VX * sin + s.VY * cos) / TrigOne;  // across it (rolling)

                s.Yaw = (s.Yaw + s.YawRate) & (Turn - 1);
                s.YawRate = (int)(s.YawRate * SpinDamping / One);

                if (s.YawRate > -4 && s.YawRate < 4)
                {
                    s.YawRate = 0;
                }

                va = Decelerate(va, SlideFriction);
                vr = Decelerate(vr, BarrelRollFriction);

                cos = Cos(s.Yaw);
                sin = Sin(s.Yaw);
                s.VX = (va * cos - vr * sin) / TrigOne;
                s.VY = (va * sin + vr * cos) / TrigOne;
            }
            else
            {
                var friction = s.Shape == BodyShape.Sphere ? RollFriction : SlideFriction;
                var speed = Isqrt(s.VX * s.VX + s.VY * s.VY);

                if (speed <= friction)
                {
                    s.VX = 0;
                    s.VY = 0;
                }
                else
                {
                    s.VX -= s.VX * friction / speed;
                    s.VY -= s.VY * friction / speed;
                }
            }

            if (s.VX == 0 && s.VY == 0 && s.YawRate == 0)
            {
                var pull = Isqrt(ax * ax + ay * ay);
                var friction = s.Shape == BodyShape.Sphere ? RollFriction : BarrelRollFriction;

                if (pull <= friction)
                {
                    s.Asleep = true;
                    return true;
                }
            }

            return false;
        }

        // Reduces a signed speed toward zero by up to `by`.
        private static long Decelerate(long v, long by)
        {
            if (v > by)
            {
                return v - by;
            }

            return v < -by ? v + by : 0;
        }

        // Two bodies as vertical cylinders: push apart if overlapping, and exchange an impulse along
        // the line of centers if approaching. True when an impulse was applied.
        private static bool Collide(ref BodyState a, ref BodyState b, ISphereTerrain terrain)
        {
            if (a.Asleep && b.Asleep)
            {
                return false;
            }

            if (a.Z >= b.Z + HeightOf(ref b) || b.Z >= a.Z + HeightOf(ref a))
            {
                return false;
            }

            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var bound = ContactBound(ref a) + ContactBound(ref b);
            var distSq = dx * dx + dy * dy;

            if (distSq >= bound * bound)
            {
                return false;
            }

            var dist = Isqrt(distSq);
            long nx = One, ny = 0;

            if (dist > 0)
            {
                nx = dx * One / dist;
                ny = dy * One / dist;
            }

            var reach = RadiusToward(ref a, nx, ny) + RadiusToward(ref b, -nx, -ny);

            if (dist >= reach)
            {
                return false;
            }

            var ma = MassOf(ref a);
            var mb = MassOf(ref b);

            // Separate in proportion to the other's mass, unless that would push into terrain.
            var overlap = reach - dist;
            var pushA = overlap * mb / (ma + mb);
            var pushB = overlap - pushA;

            Nudge(ref a, -nx * pushA / One, -ny * pushA / One, terrain);
            Nudge(ref b, nx * pushB / One, ny * pushB / One, terrain);

            var closing = ((b.VX - a.VX) * nx + (b.VY - a.VY) * ny) / One;

            if (closing >= 0)
            {
                return false;
            }

            // Impulse with restitution, split by mass: dv_a = -(1+e) closing mb/(ma+mb) along n.
            var j = -closing * (One + BodyRestitution) / One;
            var dva = j * mb / (ma + mb);
            var dvb = j * ma / (ma + mb);

            a.VX -= dva * nx / One;
            a.VY -= dva * ny / One;
            b.VX += dvb * nx / One;
            b.VY += dvb * ny / One;

            a.Asleep = false;
            b.Asleep = false;
            ClampSpeed(ref a);
            ClampSpeed(ref b);

            return true;
        }

        private static void Nudge(ref BodyState s, long dx, long dy, ISphereTerrain terrain)
        {
            if (dx == 0 && dy == 0)
            {
                return;
            }

            var r = RadiusOf(ref s);
            var nx = s.X + dx;
            var ny = s.Y + dy;

            if (!Blocks(terrain, ref s, nx + Sign(dx) * r, ny + Sign(dy) * r, nx, ny))
            {
                s.X = nx;
                s.Y = ny;
            }
        }

        // ---------------------------------------------------------------- mobiles

        /// <summary>
        ///     Contact from a mobile whose feet are at (mx, my, mz), stepping by (moveX, moveY): if it
        ///     overlaps the body and is moving toward it, kicks the body away from it. Spheres and lying
        ///     barrels roll, boxes and standing barrels are shoved; a running kick knocks a standing
        ///     barrel over, and an off-centre kick spins a lying one. Returns true on a kick.
        /// </summary>
        public static bool TryKick(ref BodyState s, long mx, long my, long mz, long moveX, long moveY, bool running)
        {
            if (mz > s.Z + HeightOf(ref s) || s.Z > mz + SphereRadius * 2)
            {
                return false;
            }

            var dx = s.X - mx;
            var dy = s.Y - my;
            var bound = ContactBound(ref s) + MobileRadius;
            var distSq = dx * dx + dy * dy;

            if (distSq >= bound * bound || moveX * dx + moveY * dy <= 0)
            {
                return false; // out of reach, or stepping past or away from it
            }

            var dist = Isqrt(distSq);

            if (dist == 0)
            {
                return false; // dead center: no direction to push in
            }

            var nx = dx * One / dist;
            var ny = dy * One / dist;

            if (dist >= RadiusToward(ref s, -nx, -ny) + MobileRadius)
            {
                return false;
            }

            var kick = running ? KickRunSpeed : KickWalkSpeed;

            if (s.Shape == BodyShape.Barrel && s.Upright && running)
            {
                // Knocked over: it falls with its axis across the kick, so it rolls away.
                s.Upright = false;
                s.Yaw = (Atan2(ny, nx) + QuarterTurn) & (Turn - 1);
                s.YawRate = 0;
            }

            if (s.Shape == BodyShape.Box || (s.Shape == BodyShape.Barrel && s.Upright))
            {
                kick = running ? kick * 7 / 10 : kick; // heavy and sliding: a shove, not a roll
            }
            else if (s.Shape == BodyShape.Barrel)
            {
                kick = kick * 3 / 4;
            }

            var along = (s.VX * nx + s.VY * ny) / One;

            if (along < kick)
            {
                var add = kick - along;

                s.VX += add * nx / One;
                s.VY += add * ny / One;

                if (s.Shape == BodyShape.Barrel && !s.Upright)
                {
                    // Off-centre along the axis, the push turns the barrel as well as rolling it.
                    var lever = (-dx * Cos(s.Yaw) - dy * Sin(s.Yaw)) / TrigOne;
                    var across = (-add * Sin(s.Yaw) / TrigOne * nx + add * Cos(s.Yaw) / TrigOne * ny) / One;

                    s.YawRate += (int)(lever * across / One * SpinGain / One);
                }
            }

            s.Asleep = false;
            ClampSpeed(ref s);

            return true;
        }

        /// <summary>Position of a mobile's feet from its tile and signed fine sub-position.</summary>
        public static void MobilePosition(int tileX, int tileY, int subX, int subY, int z, out long x, out long y, out long zq)
        {
            x = FromTile(tileX, subX);
            y = FromTile(tileY, subY);
            zq = ZToQ(z);
        }

        private static void ClampSpeed(ref BodyState s)
        {
            var speed = Isqrt(s.VX * s.VX + s.VY * s.VY);

            if (speed > MaxSpeed)
            {
                s.VX = s.VX * MaxSpeed / speed;
                s.VY = s.VY * MaxSpeed / speed;
            }
        }
    }
}

namespace Uohd.Physics
{
    public struct FireworkParticle
    {
        public BodyState Body;
        public int Life, Hue;
    }

    // All random draws, including the palette, happen in this shared fixed-tick state machine.
    public sealed class FireworkBurst
    {
        public const int ParticleCount = 27; // shell, flash, 25 sparks (each slot can finish as a small flash)
        public const int ShellLife = 160;
        public const int SparkLifeMin = 10;
        public const int SparkLifeMax = 100;
        public const int SparkFlashLife = 4;
        public const int MaxTicks = ShellLife + SparkLifeMax + SparkFlashLife;
        public readonly FireworkParticle[] Particles = new FireworkParticle[ParticleCount];
        public readonly uint Seed;
        public readonly BodyState Launch;
        public uint RandomState;
        public int Tick, Palette;
        public bool Finished;
        public static readonly int[][] Palettes =
        {
            new[] { 33, 43, 53 }, new[] { 63, 73, 83 }, new[] { 93, 103, 113 }, new[] { 53, 83, 113, 1153 }
        };

        public FireworkBurst(uint seed, BodyState launch)
        {
            Seed = seed;
            Launch = launch;
            RandomState = seed == 0 ? 0x6D2B79F5u : seed;
            Palette = Next(Palettes.Length);
            Particles[0] = new FireworkParticle { Body = launch, Life = ShellLife, Hue = Palettes[Palette][0] };
        }

        private int Next(int max)
        {
            // Explicit unchecked arithmetic gives identical streams on checked and unchecked builds.
            unchecked
            {
                var x = RandomState;
                x ^= x << 13; x ^= x >> 17; x ^= x << 5;
                RandomState = x;
                return (int)(x % (uint)max);
            }
        }

        public void Step(ISphereTerrain terrain)
        {
            if (Finished)
            {
                return;
            }
            Tick++;
            var alive = false;
            // Reverse order means newly created sparks first move on the following tick.
            for (var i = ParticleCount - 1; i >= 0; i--)
            {
                if (Particles[i].Life <= 0)
                {
                    continue;
                }
                var impact = SpherePhysics.StepFirework(ref Particles[i].Body, terrain);
                Particles[i].Life--;
                if (i == 0 && (Particles[i].Life == 0 || impact && Next(2) == 0))
                {
                    Particles[0].Life = 0;
                    Explode();
                    alive = true;
                }
                else if (Particles[i].Life == 0 && Particles[i].Body.Shape == BodyShape.Spark && Next(4) != 0)
                {
                    // Reuse the spark's slot: secondary flashes produce no further particles.
                    Particles[i].Body.Shape = BodyShape.SparkFlash;
                    Particles[i].Body.Asleep = true;
                    Particles[i].Body.VX = Particles[i].Body.VY = Particles[i].Body.VZ = 0;
                    Particles[i].Life = SparkFlashLife;
                }
                alive |= Particles[i].Life > 0;
            }
            Finished = !alive;
        }

        private void Explode()
        {
            var shell = Particles[0].Body;
            var flash = shell;
            flash.Shape = BodyShape.Flash;
            flash.Asleep = true;
            flash.VX = flash.VY = flash.VZ = 0;
            Particles[1] = new FireworkParticle { Body = flash, Life = 8, Hue = Particles[0].Hue };
            for (var i = 2; i < ParticleCount; i++)
            {
                var angle = Next(SpherePhysics.Turn);
                var speed = SpherePhysics.One * (8 + Next(15)) / 100;
                var spark = shell;
                spark.Shape = BodyShape.Spark;
                spark.VX = SpherePhysics.Cos(angle) * speed / SpherePhysics.TrigOne;
                spark.VY = SpherePhysics.Sin(angle) * speed / SpherePhysics.TrigOne;
                spark.VZ = SpherePhysics.One * (-8 + Next(37)) / 100;
                var hues = Palettes[Palette];
                Particles[i] = new FireworkParticle { Body = spark, Hue = hues[Next(hues.Length)], Life = SparkLifetime() };
            }
        }

        private int SparkLifetime()
        {
            // Inverse CDF of a truncated t^-2 density, quantized to ticks. Integer arithmetic
            // keeps every lifetime identical across runtimes; a finite tail bounds simulation cost.
            const int resolution = 1 << 24;
            const long upper = SparkLifeMax + 1;
            var u = Next(resolution);
            return (int)(SparkLifeMin * upper * resolution /
                (upper * resolution - (long)u * (upper - SparkLifeMin)));
        }

        public uint Checksum()
        {
            unchecked
            {
                uint h = 2166136261;
                h = (h ^ RandomState) * 16777619;
                h = (h ^ (uint)Tick) * 16777619;
                h = (h ^ (uint)Palette) * 16777619;
                for (var i = 0; i < ParticleCount; i++)
                {
                    var p = Particles[i];
                    h = (h ^ (uint)p.Life) * 16777619;
                    if (p.Life <= 0) { continue; }
                    h = (h ^ (uint)p.Hue) * 16777619;
                    h = (h ^ (uint)p.Body.Shape) * 16777619;
                    h = (h ^ (uint)p.Body.X) * 16777619;
                    h = (h ^ (uint)p.Body.Y) * 16777619;
                    h = (h ^ (uint)p.Body.Z) * 16777619;
                    h = (h ^ (uint)p.Body.VX) * 16777619;
                    h = (h ^ (uint)p.Body.VY) * 16777619;
                    h = (h ^ (uint)p.Body.VZ) * 16777619;
                }
                return h;
            }
        }
    }

    // 0xBF/0x78, v2. Normal messages carry only the launch, seed, age and checksum.
    // Full particle state is sent only in response to a client's mismatch/catch-up request.
    public static class FireworkWire
    {
        public const int Subcommand = 0x78;
        public const byte Version = 2;
        public static void Put(byte[] bytes, ref int offset, uint value)
        {
            bytes[offset++] = (byte)(value >> 24); bytes[offset++] = (byte)(value >> 16);
            bytes[offset++] = (byte)(value >> 8); bytes[offset++] = (byte)value;
        }
        public static uint Get(byte[] bytes, ref int offset)
        {
            return unchecked((uint)(bytes[offset++] << 24 | bytes[offset++] << 16 | bytes[offset++] << 8 | bytes[offset++]));
        }
        public static void PutBody(byte[] bytes, ref int offset, BodyState body)
        {
            Put(bytes, ref offset, unchecked((uint)body.X)); Put(bytes, ref offset, unchecked((uint)body.Y)); Put(bytes, ref offset, unchecked((uint)body.Z));
            Put(bytes, ref offset, unchecked((uint)body.VX)); Put(bytes, ref offset, unchecked((uint)body.VY)); Put(bytes, ref offset, unchecked((uint)body.VZ));
        }
        public static BodyState GetBody(byte[] bytes, ref int offset, BodyShape shape)
        {
            return new BodyState { Shape = shape, X = unchecked((int)Get(bytes, ref offset)), Y = unchecked((int)Get(bytes, ref offset)),
                Z = unchecked((int)Get(bytes, ref offset)), VX = unchecked((int)Get(bytes, ref offset)), VY = unchecked((int)Get(bytes, ref offset)), VZ = unchecked((int)Get(bytes, ref offset)) };
        }
        public static byte[] Encode(uint id, FireworkBurst burst, bool correction)
        {
            var bytes = new byte[correction ? 946 : 47];
            bytes[0] = 0xBF; bytes[1] = (byte)(bytes.Length >> 8); bytes[2] = (byte)bytes.Length;
            bytes[3] = 0; bytes[4] = Subcommand;
            bytes[5] = Version; bytes[6] = correction ? (byte)1 : (byte)0;
            var offset = 7;
            Put(bytes, ref offset, id); Put(bytes, ref offset, burst.Seed); Put(bytes, ref offset, (uint)burst.Tick);
            Put(bytes, ref offset, burst.Checksum()); PutBody(bytes, ref offset, burst.Launch);
            if (correction)
            {
                Put(bytes, ref offset, burst.RandomState); Put(bytes, ref offset, (uint)burst.Palette);
                for (var i = 0; i < FireworkBurst.ParticleCount; i++)
                {
                    var p = burst.Particles[i];
                    Put(bytes, ref offset, (uint)p.Life); Put(bytes, ref offset, (uint)p.Hue);
                    bytes[offset++] = (byte)p.Body.Shape;
                    PutBody(bytes, ref offset, p.Body);
                }
            }
            // Exact lengths are derived from the writer, so no padding is interpreted as a packet.
            System.Array.Resize(ref bytes, offset);
            bytes[1] = (byte)(offset >> 8); bytes[2] = (byte)offset;
            return bytes;
        }
    }
}
