// Canonical deterministic 3D world/prop model collision queries (walk column spans,
// swept-box vs triangle SAT, and support height). Pure C# 7.3 with zero external dependencies.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Uohd.WorldModels
{
    public struct WorldModelHit
    {
        public long Fraction;
        public long NormalX;
        public long NormalY;
        public long NormalZ;
        public byte Role;
    }

    public struct ModelTriangle
    {
        public int AX, AY, AZ;
        public int BX, BY, BZ;
        public int CX, CY, CZ;
        public int MinX, MinY, MinZ;
        public int MaxX, MaxY, MaxZ;
        public long NX, NY, NZ;
        public int IsoNX, IsoNY, IsoNZ;
        public byte Role;
        public byte Flags;
    }

    public struct ZSpan
    {
        public int Bot;
        public int Top;

        public ZSpan(int bot, int top)
        {
            Bot = bot;
            Top = top;
        }
    }

    public static class WorldModelCollision
    {
        public const long FractionOne = 1048576;
        public const long TrigOne = 65536;

        private sealed class State
        {
            public readonly WorldModelData Data;
            public readonly CompiledWorldModel[] Compiled;
            public readonly string Path;

            public State(WorldModelData data, string path)
            {
                Data = data;
                Compiled = new CompiledWorldModel[data.Graphics.Length];
                Path = path;
            }
        }

        private static readonly object _compileLock = new object();
        private static readonly object _loadLock = new object();
        private static readonly Func<object, string, Stream> _open = OpenPack;
        private static ModelLoadState _loadState;
        private static State _state;

        public static bool Loaded
        {
            get { return Volatile.Read(ref _state) != null; }
        }

        public static int Count
        {
            get
            {
                State s = Volatile.Read(ref _state);
                return s == null ? 0 : s.Data.Graphics.Length;
            }
        }

        public static int WalkOverhangTiles
        {
            get
            {
                State s = Volatile.Read(ref _state);
                return s == null ? 0 : s.Data.WalkOverhangTiles;
            }
        }

        public static int ProjectileOverhangTiles
        {
            get
            {
                State s = Volatile.Read(ref _state);
                return s == null ? 0 : s.Data.ProjectileOverhangTiles;
            }
        }

        public static int MaxOverhangTiles
        {
            get { return WalkOverhangTiles; }
        }

        public static int RawWalkOverhangTiles
        {
            get
            {
                State s = Volatile.Read(ref _state);
                return s == null ? 0 : s.Data.RawWalkOverhangTiles;
            }
        }

        public static int RawProjectileOverhangTiles
        {
            get
            {
                State s = Volatile.Read(ref _state);
                return s == null ? 0 : s.Data.RawProjectileOverhangTiles;
            }
        }

        public static string LoadedPath
        {
            get
            {
                State s = Volatile.Read(ref _state);
                return s == null ? null : s.Path;
            }
        }

        private static Stream OpenPack(object unused, string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        // Adapter entry point for cached searches. Explicit Load/Clear calls reset
        // search history, and a missing search never evicts an injected test model.
        public static ModelLoadResult Ensure(in ModelSearch search)
        {
            lock (_loadLock)
            {
                ModelLoadResult result = WorldModelLoader.Ensure(search, _loadState, null, _open);
                if (result.Data != _loadState.Data)
                {
                    string path = result.State.FromDisk ? Path.GetFullPath(result.State.Path) : null;
                    Volatile.Write(ref _state, result.Data == null ? null : new State(result.Data, path));
                }
                _loadState = result.State;
                return result;
            }
        }

        public static bool Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                Clear();
                return false;
            }

            string fullPath = Path.GetFullPath(path);
            WorldModelData data;
            using (Stream fs = OpenPack(null, fullPath))
            {
                data = WorldModelData.Load(fs);
            }

            lock (_loadLock)
            {
                _loadState = new ModelLoadState(null, fullPath, ModelLoadStatus.None, true, data);
                Volatile.Write(ref _state, new State(data, fullPath));
            }
            return true;
        }

        public static void Load(WorldModelData data)
        {
            if (data == null)
            {
                Clear();
                return;
            }

            lock (_loadLock)
            {
                _loadState = ModelLoadState.InMemory(data);
                Volatile.Write(ref _state, new State(data, null));
            }
        }

        public static void Clear()
        {
            lock (_loadLock)
            {
                _loadState = default(ModelLoadState);
                Volatile.Write(ref _state, null);
            }
        }

        public static bool HasModel(int graphic)
        {
            State s = Volatile.Read(ref _state);
            return s != null && graphic >= 0 && graphic < s.Data.GraphicIndexById.Length && s.Data.GraphicIndexById[graphic] >= 0;
        }

        public static bool HasWalkFootprint(int graphic)
        {
            CompiledWorldModel model;
            return TryGetModel(graphic, out model) && model.HasWalkVolume;
        }

        public static bool TryGetModel(int graphic, out CompiledWorldModel model)
        {
            State s = Volatile.Read(ref _state);
            if (s == null || graphic < 0 || graphic >= s.Data.GraphicIndexById.Length)
            {
                model = null;
                return false;
            }

            int idx = s.Data.GraphicIndexById[graphic];
            if (idx < 0)
            {
                model = null;
                return false;
            }

            CompiledWorldModel cached = Volatile.Read(ref s.Compiled[idx]);
            if (cached != null)
            {
                model = cached;
                return true;
            }

            lock (_compileLock)
            {
                cached = s.Compiled[idx];
                if (cached == null)
                {
                    cached = CompiledWorldModel.Build(s.Data, s.Data.Graphics[idx]);
                    Volatile.Write(ref s.Compiled[idx], cached);
                }
            }

            model = cached;
            return true;
        }

        internal static long FloorDiv(long a, long b)
        {
            long q = a / b;
            if ((a % b != 0) && ((a < 0) != (b < 0)))
            {
                q--;
            }

            return q;
        }

        internal static long Isqrt(long n)
        {
            if (n <= 0)
            {
                return 0;
            }

            long x = (long)Math.Sqrt(n);
            if (x <= 0)
            {
                x = 1;
            }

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

        public static void ToIsotropicNormal(long nx, long ny, long nz, out int isoX, out int isoY, out int isoZ)
        {
            // Covector transform from (fine XY, UO Z) to isotropic space (70*x, 70*y, 198*z):
            // multiply by inverse transpose -> (198*nx, 198*ny, 70*nz).
            if (nx == 0 && ny == 0 && nz == 0)
            {
                isoX = 0;
                isoY = 0;
                isoZ = (int)TrigOne;
                return;
            }

            // Pure integer shift into [-(1<<20), 1<<20] handles long.MinValue safely and guarantees
            // 3 * (198 * 2^20)^2 < 2^57, avoiding overflow and any floating-point divergence.
            const long limit = 1L << 20;
            long ax = nx;
            long ay = ny;
            long az = nz;
            while (ax > limit || ax < -limit || ay > limit || ay < -limit || az > limit || az < -limit)
            {
                ax >>= 1;
                ay >>= 1;
                az >>= 1;
            }

            long inx = 198L * ax;
            long iny = 198L * ay;
            long inz = 70L * az;
            long len = Isqrt(inx * inx + iny * iny + inz * inz);
            if (len == 0)
            {
                isoX = 0;
                isoY = 0;
                isoZ = (int)TrigOne;
                return;
            }

            isoX = (int)(inx * TrigOne / len);
            isoY = (int)(iny * TrigOne / len);
            isoZ = (int)(inz * TrigOne / len);
        }
    }

    public sealed class CompiledWorldModel
    {
        private const int MinCellBound = -44;
        private const int MaxCellBound = 66;
        private const int MinSub = -11;

        public readonly ushort Id;
        public readonly int MinX, MinY, MinZ;
        public readonly int MaxX, MaxY, MaxZ;
        public readonly int OverhangTiles;
        public readonly bool HasWalkVolume;
        public readonly ModelTriangle[] Triangles;

        private readonly int _cellX0;
        private readonly int _cellY0;
        private readonly int _cellX1;
        private readonly int _cellY1;
        private readonly int[] _cellOffsets;
        private readonly ZSpan[] _spans;

        private struct ZHit : IComparable<ZHit>
        {
            public int Z;
            public bool FacingUp;

            public int CompareTo(ZHit other)
            {
                int cmp = Z.CompareTo(other.Z);
                if (cmp != 0)
                {
                    return cmp;
                }

                // Enter (!FacingUp) before exit (FacingUp) at identical Z.
                if (FacingUp == other.FacingUp)
                {
                    return 0;
                }

                return FacingUp ? 1 : -1;
            }
        }

        private CompiledWorldModel(
            ushort id,
            int minX, int minY, int minZ,
            int maxX, int maxY, int maxZ,
            int overhangTiles,
            bool hasWalkVolume,
            ModelTriangle[] triangles,
            int cellX0, int cellY0, int cellX1, int cellY1,
            int[] cellOffsets,
            ZSpan[] spans)
        {
            Id = id;
            MinX = minX;
            MinY = minY;
            MinZ = minZ;
            MaxX = maxX;
            MaxY = maxY;
            MaxZ = maxZ;
            OverhangTiles = overhangTiles;
            HasWalkVolume = hasWalkVolume;
            Triangles = triangles;
            _cellX0 = cellX0;
            _cellY0 = cellY0;
            _cellX1 = cellX1;
            _cellY1 = cellY1;
            _cellOffsets = cellOffsets;
            _spans = spans;
        }

        internal static CompiledWorldModel Build(WorldModelData data, PackedGraphic g)
        {
            int triCap = g.IndexCount / 3;
            List<ModelTriangle> triList = new List<ModelTriangle>(triCap);
            int turns = g.QuarterTurns;

            int minX = int.MaxValue;
            int minY = int.MaxValue;
            int minZ = int.MaxValue;
            int maxX = int.MinValue;
            int maxY = int.MinValue;
            int maxZ = int.MinValue;

            for (int i = 0; i + 2 < g.IndexCount; i += 3)
            {
                int ia = g.FirstVertex + data.Indices[g.FirstIndex + i];
                int ib = g.FirstVertex + data.Indices[g.FirstIndex + i + 1];
                int ic = g.FirstVertex + data.Indices[g.FirstIndex + i + 2];

                int ax = data.VertexX[ia], ay = data.VertexY[ia], az = data.VertexZ[ia];
                int bx = data.VertexX[ib], by = data.VertexY[ib], bz = data.VertexZ[ib];
                int cx = data.VertexX[ic], cy = data.VertexY[ic], cz = data.VertexZ[ic];

                if (turns != 0)
                {
                    WorldModelData.RotateQuarterTurns(ref ax, ref ay, turns);
                    WorldModelData.RotateQuarterTurns(ref bx, ref by, turns);
                    WorldModelData.RotateQuarterTurns(ref cx, ref cy, turns);
                }

                long ux = bx - ax, uy = by - ay, uz = bz - az;
                long vx = cx - ax, vy = cy - ay, vz = cz - az;
                long nx = uy * vz - uz * vy;
                long ny = uz * vx - ux * vz;
                long nz = ux * vy - uy * vx;
                if (nx == 0 && ny == 0 && nz == 0)
                {
                    continue;
                }

                int tMinX = Math.Min(ax, Math.Min(bx, cx));
                int tMinY = Math.Min(ay, Math.Min(by, cy));
                int tMinZ = Math.Min(az, Math.Min(bz, cz));
                int tMaxX = Math.Max(ax, Math.Max(bx, cx));
                int tMaxY = Math.Max(ay, Math.Max(by, cy));
                int tMaxZ = Math.Max(az, Math.Max(bz, cz));

                int isoX, isoY, isoZ;
                WorldModelCollision.ToIsotropicNormal(nx, ny, nz, out isoX, out isoY, out isoZ);

                byte role = data.VertexRole[ia];
                if (data.VertexRole[ib] == WorldModelPack.RoleCloth || data.VertexRole[ic] == WorldModelPack.RoleCloth)
                {
                    role = WorldModelPack.RoleCloth;
                }

                byte flags = (byte)(data.VertexFlags[ia] | data.VertexFlags[ib] | data.VertexFlags[ic]);

                ModelTriangle tri = new ModelTriangle
                {
                    AX = ax, AY = ay, AZ = az,
                    BX = bx, BY = by, BZ = bz,
                    CX = cx, CY = cy, CZ = cz,
                    MinX = tMinX, MinY = tMinY, MinZ = tMinZ,
                    MaxX = tMaxX, MaxY = tMaxY, MaxZ = tMaxZ,
                    NX = nx, NY = ny, NZ = nz,
                    IsoNX = isoX, IsoNY = isoY, IsoNZ = isoZ,
                    Role = role,
                    Flags = flags
                };
                triList.Add(tri);

                if (tMinX < minX) { minX = tMinX; }
                if (tMinY < minY) { minY = tMinY; }
                if (tMinZ < minZ) { minZ = tMinZ; }
                if (tMaxX > maxX) { maxX = tMaxX; }
                if (tMaxY > maxY) { maxY = tMaxY; }
                if (tMaxZ > maxZ) { maxZ = tMaxZ; }
            }

            if (triList.Count == 0)
            {
                return new CompiledWorldModel(
                    g.Id, 0, 0, 0, 0, 0, 0, 0, false,
                    new ModelTriangle[0], 0, 0, 0, 0, new int[1], new ZSpan[0]);
            }

            ModelTriangle[] triangles = triList.ToArray();
            int outside = Math.Max(Math.Max(-minX, -minY), Math.Max(maxX - WorldModelPack.TileUnits, maxY - WorldModelPack.TileUnits));
            int overhang = outside > 0 ? (outside + WorldModelPack.TileUnits - 1) / WorldModelPack.TileUnits : 0;

            int cellX0 = (int)WorldModelCollision.FloorDiv(minX, WorldModelPack.Scale);
            int cellY0 = (int)WorldModelCollision.FloorDiv(minY, WorldModelPack.Scale);
            int cellX1 = (int)WorldModelCollision.FloorDiv(maxX + WorldModelPack.Scale - 1, WorldModelPack.Scale);
            int cellY1 = (int)WorldModelCollision.FloorDiv(maxY + WorldModelPack.Scale - 1, WorldModelPack.Scale);

            if (cellX1 <= cellX0) { cellX1 = cellX0 + 1; }
            if (cellY1 <= cellY0) { cellY1 = cellY0 + 1; }

            if (cellX0 < MinCellBound) { cellX0 = MinCellBound; }
            if (cellY0 < MinCellBound) { cellY0 = MinCellBound; }
            if (cellX1 > MaxCellBound) { cellX1 = MaxCellBound; }
            if (cellY1 > MaxCellBound) { cellY1 = MaxCellBound; }

            if (cellX1 <= cellX0 || cellY1 <= cellY0)
            {
                return new CompiledWorldModel(
                    g.Id, minX, minY, minZ, maxX, maxY, maxZ, overhang, false,
                    triangles, 0, 0, 0, 0, new int[1], new ZSpan[0]);
            }

            int width = cellX1 - cellX0;
            int height = cellY1 - cellY0;
            int cellCount = width * height;
            int[] offsets = new int[cellCount + 1];
            List<ZSpan> allSpans = new List<ZSpan>();
            List<ZHit> hits = new List<ZHit>();
            List<ZSpan> cellSpans = new List<ZSpan>();
            bool hasVolume = false;

            // Pre-identify steep/thin non-cloth triangles to avoid scanning unrelated flats per cell.
            List<int> solidTriIndices = new List<int>(triangles.Length);
            bool[] isSteepOrThin = new bool[triangles.Length];
            for (int ti = 0; ti < triangles.Length; ti++)
            {
                ModelTriangle t = triangles[ti];
                if (t.Role == WorldModelPack.RoleCloth)
                {
                    continue;
                }

                solidTriIndices.Add(ti);
                long absNZ = t.NZ < 0 ? -t.NZ : t.NZ;
                long absNX = t.NX < 0 ? -t.NX : t.NX;
                long absNY = t.NY < 0 ? -t.NY : t.NY;
                int spanX = t.MaxX - t.MinX;
                int spanY = t.MaxY - t.MinY;
                isSteepOrThin[ti] = absNZ * 4L <= absNX + absNY || spanX < WorldModelPack.Scale || spanY < WorldModelPack.Scale;
            }

            // Build per-cell Z spans strictly from non-cloth triangles.
            for (int cy = cellY0; cy < cellY1; cy++)
            {
                int y0 = cy * WorldModelPack.Scale;
                int y1 = y0 + WorldModelPack.Scale;
                int py = y0 + WorldModelPack.Scale / 2;
                int rowOffset = (cy - cellY0) * width;

                for (int cx = cellX0; cx < cellX1; cx++)
                {
                    int x0 = cx * WorldModelPack.Scale;
                    int x1 = x0 + WorldModelPack.Scale;
                    int px = x0 + WorldModelPack.Scale / 2;
                    int ci = rowOffset + (cx - cellX0);
                    offsets[ci] = allSpans.Count;

                    hits.Clear();
                    cellSpans.Clear();

                    for (int s = 0; s < solidTriIndices.Count; s++)
                    {
                        int ti = solidTriIndices[s];
                        ModelTriangle t = triangles[ti];

                        // Coarse AABB cull against cell square.
                        if (t.MaxX < x0 || t.MinX > x1 || t.MaxY < y0 || t.MinY > y1)
                        {
                            continue;
                        }

                        if (t.NZ != 0 && px >= t.MinX && px <= t.MaxX && py >= t.MinY && py <= t.MaxY)
                        {
                            int z64;
                            if (TryIntersectVerticalRay(ref t, px, py, out z64))
                            {
                                hits.Add(new ZHit { Z = z64, FacingUp = t.NZ > 0 });
                            }
                        }

                        if (isSteepOrThin[ti] && TriangleOverlapsCell(ref t, x0, y0, x1, y1))
                        {
                            int bot = t.MinZ;
                            int top = t.MaxZ > bot ? t.MaxZ : bot + 1;
                            cellSpans.Add(new ZSpan(bot, top));
                        }
                    }

                    if (hits.Count > 0)
                    {
                        hits.Sort();
                        int depth = 0;
                        int openZ = 0;
                        for (int h = 0; h < hits.Count; h++)
                        {
                            ZHit hit = hits[h];
                            if (!hit.FacingUp)
                            {
                                if (depth == 0)
                                {
                                    openZ = hit.Z;
                                }

                                depth++;
                            }
                            else
                            {
                                if (depth > 0)
                                {
                                    depth--;
                                    if (depth == 0)
                                    {
                                        int top = hit.Z > openZ ? hit.Z : openZ + 1;
                                        cellSpans.Add(new ZSpan(openZ, top));
                                    }
                                }
                                else if (h == 0)
                                {
                                    // Unpaired lowest upward-facing hit (e.g., open-bottom mesh): close to model MinZ.
                                    int bot = minZ;
                                    int top = hit.Z > bot ? hit.Z : bot + 1;
                                    cellSpans.Add(new ZSpan(bot, top));
                                }
                                else
                                {
                                    int bot = hit.Z - 1;
                                    cellSpans.Add(new ZSpan(bot, hit.Z));
                                }
                            }
                        }

                        if (depth > 0)
                        {
                            int top = maxZ > openZ ? maxZ : openZ + 1;
                            cellSpans.Add(new ZSpan(openZ, top));
                        }
                    }

                    if (cellSpans.Count > 0)
                    {
                        cellSpans.Sort(CompareSpans);
                        int curBot = cellSpans[0].Bot;
                        int curTop = cellSpans[0].Top;
                        for (int k = 1; k < cellSpans.Count; k++)
                        {
                            if (cellSpans[k].Bot <= curTop)
                            {
                                if (cellSpans[k].Top > curTop)
                                {
                                    curTop = cellSpans[k].Top;
                                }
                            }
                            else
                            {
                                if (curTop > 0) { hasVolume = true; }
                                allSpans.Add(new ZSpan(curBot, curTop));
                                curBot = cellSpans[k].Bot;
                                curTop = cellSpans[k].Top;
                            }
                        }

                        if (curTop > 0) { hasVolume = true; }
                        allSpans.Add(new ZSpan(curBot, curTop));
                    }
                }
            }

            offsets[cellCount] = allSpans.Count;
            if (maxZ <= 0)
            {
                hasVolume = false;
            }

            return new CompiledWorldModel(
                g.Id, minX, minY, minZ, maxX, maxY, maxZ, overhang, hasVolume,
                triangles, cellX0, cellY0, cellX1, cellY1, offsets, allSpans.ToArray());
        }

        private static int CompareSpans(ZSpan a, ZSpan b)
        {
            int cmp = a.Bot.CompareTo(b.Bot);
            return cmp != 0 ? cmp : a.Top.CompareTo(b.Top);
        }

        private static bool OwnsEdge(long ex, long ey, bool positiveArea)
        {
            if (positiveArea)
            {
                return ey > 0 || (ey == 0 && ex < 0);
            }

            return ey < 0 || (ey == 0 && ex > 0);
        }

        private static bool TryIntersectVerticalRay(ref ModelTriangle t, int px, int py, out int z64)
        {
            long e0 = (long)(t.BX - t.AX) * (py - t.AY) - (long)(t.BY - t.AY) * (px - t.AX);
            long e1 = (long)(t.CX - t.BX) * (py - t.BY) - (long)(t.CY - t.BY) * (px - t.BX);
            long e2 = (long)(t.AX - t.CX) * (py - t.CY) - (long)(t.AY - t.CY) * (px - t.CX);

            if (t.NZ > 0)
            {
                if (e0 < 0 || e1 < 0 || e2 < 0) { z64 = 0; return false; }
                if (e0 == 0 && !OwnsEdge(t.BX - t.AX, t.BY - t.AY, true)) { z64 = 0; return false; }
                if (e1 == 0 && !OwnsEdge(t.CX - t.BX, t.CY - t.BY, true)) { z64 = 0; return false; }
                if (e2 == 0 && !OwnsEdge(t.AX - t.CX, t.AY - t.CY, true)) { z64 = 0; return false; }
            }
            else
            {
                if (e0 > 0 || e1 > 0 || e2 > 0) { z64 = 0; return false; }
                if (e0 == 0 && !OwnsEdge(t.BX - t.AX, t.BY - t.AY, false)) { z64 = 0; return false; }
                if (e1 == 0 && !OwnsEdge(t.CX - t.BX, t.CY - t.BY, false)) { z64 = 0; return false; }
                if (e2 == 0 && !OwnsEdge(t.AX - t.CX, t.AY - t.CY, false)) { z64 = 0; return false; }
            }

            long num = t.NX * (px - t.AX) + t.NY * (py - t.AY);
            z64 = t.AZ - (int)WorldModelCollision.FloorDiv(num, t.NZ);
            return true;
        }

        private static bool TriangleOverlapsCell(ref ModelTriangle t, int x0, int y0, int x1, int y1)
        {
            if (t.MinX == t.MaxX)
            {
                if (t.MinX < x0 || t.MinX >= x1) { return false; }
            }
            else if (t.MaxX <= x0 || t.MinX >= x1)
            {
                return false;
            }

            if (t.MinY == t.MaxY)
            {
                if (t.MinY < y0 || t.MinY >= y1) { return false; }
            }
            else if (t.MaxY <= y0 || t.MinY >= y1)
            {
                return false;
            }

            if (!EdgeSeparates(t.BX - t.AX, t.BY - t.AY, ref t, x0, y0, x1, y1))
            {
                if (!EdgeSeparates(t.CX - t.BX, t.CY - t.BY, ref t, x0, y0, x1, y1))
                {
                    if (!EdgeSeparates(t.AX - t.CX, t.AY - t.CY, ref t, x0, y0, x1, y1))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool EdgeSeparates(int dx, int dy, ref ModelTriangle t, int x0, int y0, int x1, int y1)
        {
            long nx = -dy;
            long ny = dx;
            if (nx == 0 && ny == 0)
            {
                return false;
            }

            long p0 = nx * t.AX + ny * t.AY;
            long p1 = nx * t.BX + ny * t.BY;
            long p2 = nx * t.CX + ny * t.CY;
            long tMin = Math.Min(p0, Math.Min(p1, p2));
            long tMax = Math.Max(p0, Math.Max(p1, p2));

            long rx0 = nx >= 0 ? nx * x0 : nx * x1;
            long rx1 = nx >= 0 ? nx * x1 : nx * x0;
            long ry0 = ny >= 0 ? ny * y0 : ny * y1;
            long ry1 = ny >= 0 ? ny * y1 : ny * y0;
            long cMin = rx0 + ry0;
            long cMax = rx1 + ry1;

            return cMax < tMin || cMin > tMax;
        }

        public int OverlapWalkBody(int relSubX, int relSubY, int radius, int bodyMinZ64, int bodyMaxZ64, int floorZ64)
        {
            if (!HasWalkVolume || bodyMaxZ64 <= MinZ || bodyMinZ64 >= MaxZ)
            {
                return 0;
            }

            int cx0 = relSubX - MinSub;
            int cy0 = relSubY - MinSub;

            int minX = cx0 - radius;
            int maxX = cx0 + radius;
            int minY = cy0 - radius;
            int maxY = cy0 + radius;

            if (maxX < _cellX0 || minX >= _cellX1 || maxY < _cellY0 || minY >= _cellY1)
            {
                return 0;
            }

            if (minX < _cellX0) { minX = _cellX0; }
            if (maxX >= _cellX1) { maxX = _cellX1 - 1; }
            if (minY < _cellY0) { minY = _cellY0; }
            if (maxY >= _cellY1) { maxY = _cellY1 - 1; }

            int limit = radius * (radius + 1);
            int width = _cellX1 - _cellX0;
            int count = 0;

            for (int y = minY; y <= maxY; y++)
            {
                int dy = y - cy0;
                int dySq = dy * dy;
                int rowOffset = (y - _cellY0) * width;

                for (int x = minX; x <= maxX; x++)
                {
                    int dx = x - cx0;
                    if (dx * dx + dySq > limit)
                    {
                        continue;
                    }

                    int ci = rowOffset + (x - _cellX0);
                    int sStart = _cellOffsets[ci];
                    int sEnd = _cellOffsets[ci + 1];
                    for (int s = sStart; s < sEnd; s++)
                    {
                        ZSpan span = _spans[s];
                        if (span.Top > bodyMinZ64 && span.Top > floorZ64 && span.Bot < bodyMaxZ64)
                        {
                            count++;
                            break;
                        }
                    }
                }
            }

            return count;
        }

        public bool TryGetSupportZ(int localX64, int localY64, int maxZ64, out int supportZ64)
        {
            supportZ64 = 0;
            if (localX64 < MinX || localX64 > MaxX || localY64 < MinY || localY64 > MaxY || maxZ64 < MinZ)
            {
                return false;
            }

            bool found = false;
            int best = int.MinValue;
            for (int i = 0; i < Triangles.Length; i++)
            {
                ModelTriangle t = Triangles[i];
                if (t.Role == WorldModelPack.RoleCloth || t.NZ <= 0)
                {
                    continue;
                }

                if (localX64 < t.MinX || localX64 > t.MaxX || localY64 < t.MinY || localY64 > t.MaxY)
                {
                    continue;
                }

                int z64;
                if (TryIntersectVerticalRay(ref t, localX64, localY64, out z64) && z64 <= maxZ64)
                {
                    if (!found || z64 > best)
                    {
                        found = true;
                        best = z64;
                    }
                }
            }

            if (found)
            {
                supportZ64 = best;
            }

            return found;
        }

        // Exact rational parameter time num/den (den > 0).
        private struct Time
        {
            public long N;
            public long D;

            public Time(long n, long d)
            {
                if (d < 0)
                {
                    n = -n;
                    d = -d;
                }

                N = n;
                D = d;
            }

            public int Compare(Time b)
            {
                if (N != long.MinValue && b.N != long.MinValue)
                {
                    long absN = N < 0 ? -N : N;
                    long absBN = b.N < 0 ? -b.N : b.N;
                    if (absN <= long.MaxValue / b.D && absBN <= long.MaxValue / D)
                    {
                        return (N * b.D).CompareTo(b.N * D);
                    }
                }

                return ((decimal)N * b.D).CompareTo((decimal)b.N * D);
            }
        }

        public bool SweepBox(
            long fromX64, long fromY64, long fromZ64,
            long toX64, long toY64, long toZ64,
            long halfX64, long halfY64, long height64,
            bool ignoreCloth,
            out WorldModelHit hit)
        {
            hit = new WorldModelHit();
            if (Triangles.Length == 0)
            {
                return false;
            }

            const long maxCoord = 1L << 24;
            if (fromX64 < -maxCoord || fromX64 > maxCoord || toX64 < -maxCoord || toX64 > maxCoord ||
                fromY64 < -maxCoord || fromY64 > maxCoord || toY64 < -maxCoord || toY64 > maxCoord ||
                fromZ64 < -maxCoord || fromZ64 > maxCoord || toZ64 < -maxCoord || toZ64 > maxCoord ||
                halfX64 < 0 || halfX64 > maxCoord || halfY64 < 0 || halfY64 > maxCoord ||
                height64 < 0 || height64 > maxCoord)
            {
                return false;
            }

            long sMinX = Math.Min(fromX64, toX64) - halfX64;
            long sMaxX = Math.Max(fromX64, toX64) + halfX64;
            long sMinY = Math.Min(fromY64, toY64) - halfY64;
            long sMaxY = Math.Max(fromY64, toY64) + halfY64;
            long sMinZ = Math.Min(fromZ64, toZ64);
            long sMaxZ = Math.Max(fromZ64, toZ64) + height64;

            if (sMaxX < MinX || sMinX > MaxX || sMaxY < MinY || sMinY > MaxY || sMaxZ < MinZ || sMinZ > MaxZ)
            {
                return false;
            }

            // Doubled coordinates preserve exact half-height center for odd height64.
            long c0x = fromX64 * 2L;
            long c0y = fromY64 * 2L;
            long c0z = fromZ64 * 2L + height64;
            long vx = (toX64 - fromX64) * 2L;
            long vy = (toY64 - fromY64) * 2L;
            long vz = (toZ64 - fromZ64) * 2L;
            long ex = halfX64 * 2L;
            long ey = halfY64 * 2L;
            long ez = height64;

            bool found = false;
            Time bestLo = new Time(1, 1);
            long bestNX = 0, bestNY = 0, bestNZ = 0;
            byte bestRole = 0;

            for (int i = 0; i < Triangles.Length; i++)
            {
                ModelTriangle t = Triangles[i];
                if (ignoreCloth && t.Role == WorldModelPack.RoleCloth)
                {
                    continue;
                }

                if (sMaxX < t.MinX || sMinX > t.MaxX || sMaxY < t.MinY || sMinY > t.MaxY || sMaxZ < t.MinZ || sMinZ > t.MaxZ)
                {
                    continue;
                }

                long ax = t.AX * 2L, ay = t.AY * 2L, az = t.AZ * 2L;
                long bx = t.BX * 2L, by = t.BY * 2L, bz = t.BZ * 2L;
                long cx = t.CX * 2L, cy = t.CY * 2L, cz = t.CZ * 2L;

                long e0x = bx - ax, e0y = by - ay, e0z = bz - az;
                long e1x = cx - bx, e1y = cy - by, e1z = cz - bz;
                long e2x = ax - cx, e2y = ay - cy, e2z = az - cz;

                Time lo = new Time(0, 1);
                Time hi = new Time(1, 1);
                long enterX = 0, enterY = 0, enterZ = 0;

                // 3 AABB face axes.
                if (!TestAxis(1, 0, 0, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(0, 1, 0, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(0, 0, 1, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ))
                {
                    continue;
                }

                // Triangle normal axis.
                if (!TestAxis(t.NX, t.NY, t.NZ, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ))
                {
                    continue;
                }

                // 9 edge-cross axes: box axes (X, Y, Z) x triangle edges (e0, e1, e2).
                if (!TestAxis(0, -e0z, e0y, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(e0z, 0, -e0x, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(-e0y, e0x, 0, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(0, -e1z, e1y, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(e1z, 0, -e1x, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(-e1y, e1x, 0, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(0, -e2z, e2y, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(e2z, 0, -e2x, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ) ||
                    !TestAxis(-e2y, e2x, 0, ax, ay, az, bx, by, bz, cx, cy, cz, c0x, c0y, c0z, vx, vy, vz, ex, ey, ez, ref lo, ref hi, ref enterX, ref enterY, ref enterZ))
                {
                    continue;
                }

                // Ignore grazing tangency or already-overlapping outward/parallel motion.
                if (lo.Compare(hi) == 0)
                {
                    continue;
                }

                if (enterX == 0 && enterY == 0 && enterZ == 0)
                {
                    continue;
                }

                if (found && lo.Compare(bestLo) >= 0)
                {
                    continue;
                }

                found = true;
                bestLo = lo;
                bestNX = enterX;
                bestNY = enterY;
                bestNZ = enterZ;
                bestRole = t.Role;
            }

            if (!found)
            {
                return false;
            }

            int isoX, isoY, isoZ;
            WorldModelCollision.ToIsotropicNormal(bestNX, bestNY, bestNZ, out isoX, out isoY, out isoZ);
            // Guarantee hit normal opposes incoming isotropic velocity (70*vx, 70*vy, 198*vz).
            bool flip;
            if (Math.Abs(vx) <= (1L << 24) && Math.Abs(vy) <= (1L << 24) && Math.Abs(vz) <= (1L << 24))
            {
                flip = (70L * vx * isoX + 70L * vy * isoY + 198L * vz * isoZ) > 0L;
            }
            else
            {
                flip = (70m * vx * isoX + 70m * vy * isoY + 198m * vz * isoZ) > 0m;
            }

            if (flip)
            {
                isoX = -isoX;
                isoY = -isoY;
                isoZ = -isoZ;
            }

            hit = new WorldModelHit
            {
                Fraction = (long)((decimal)bestLo.N * WorldModelCollision.FractionOne / bestLo.D),
                NormalX = isoX,
                NormalY = isoY,
                NormalZ = isoZ,
                Role = bestRole
            };
            return true;
        }

        private static bool TestAxis(
            long nx, long ny, long nz,
            long ax, long ay, long az,
            long bx, long by, long bz,
            long cx, long cy, long cz,
            long c0x, long c0y, long c0z,
            long vx, long vy, long vz,
            long ex, long ey, long ez,
            ref Time lo, ref Time hi,
            ref long enterX, ref long enterY, ref long enterZ)
        {
            if (nx == 0 && ny == 0 && nz == 0)
            {
                return true;
            }

            long pA = nx * ax + ny * ay + nz * az;
            long pB = nx * bx + ny * by + nz * bz;
            long pC = nx * cx + ny * cy + nz * cz;
            long tMin = Math.Min(pA, Math.Min(pB, pC));
            long tMax = Math.Max(pA, Math.Max(pB, pC));

            long absX = nx < 0 ? -nx : nx;
            long absY = ny < 0 ? -ny : ny;
            long absZ = nz < 0 ? -nz : nz;
            long r = absX * ex + absY * ey + absZ * ez;

            long s0 = nx * c0x + ny * c0y + nz * c0z;
            long sv = nx * vx + ny * vy + nz * vz;

            long lowBound = tMin - r - s0;
            long highBound = tMax + r - s0;

            if (sv == 0)
            {
                return lowBound <= 0 && highBound >= 0;
            }

            Time tIn;
            Time tOut;
            long enX, enY, enZ;
            if (sv > 0)
            {
                tIn = new Time(lowBound, sv);
                tOut = new Time(highBound, sv);
                enX = -nx;
                enY = -ny;
                enZ = -nz;
            }
            else
            {
                tIn = new Time(-highBound, -sv);
                tOut = new Time(-lowBound, -sv);
                enX = nx;
                enY = ny;
                enZ = nz;
            }

            if (tIn.Compare(lo) > 0)
            {
                lo = tIn;
                enterX = enX;
                enterY = enY;
                enterZ = enZ;
            }
            else if (tIn.N == 0 && tIn.Compare(lo) == 0 && enterX == 0 && enterY == 0 && enterZ == 0)
            {
                // Resting flush contact moving inward along this axis.
                enterX = enX;
                enterY = enY;
                enterZ = enZ;
            }

            if (tOut.Compare(hi) < 0)
            {
                hi = tOut;
            }

            return lo.Compare(hi) <= 0;
        }
    }
}
