// Canonical UOWM v1 pack reader and fixed-point quantized model storage.
// Pure C# 7.3 with zero external dependencies (shared by ClassicUO, ServUO and ModernUO).
// Local coordinates are 1/64 fine units in X/Y (0..1408 across a 22-cell tile) and 1/64 UO Z.
using System;
using System.IO;
using System.Text;

namespace Uohd.WorldModels
{
    public static class WorldModelPack
    {
        public const int Scale = 64;
        public const int TileCells = 22;
        public const int TileUnits = TileCells * Scale;
        public const byte RolePane = 10;
        public const byte RoleCloth = 14;
        public const byte FlagTwoSided = 1;
        public const int MaxOverhangLimit = 4;
        public const int MaxWalkOverhangLimit = MaxOverhangLimit;
        public const int MaxProjectileOverhangLimit = MaxOverhangLimit;
        public const int MaxDynamicShift = 11 * Scale;
        public const float MaxVertexCoord = 1024f;
        public const int PersonHeight = 16;

        public const uint Version = 1;
        public const int HeaderSize = 32;
        public const int GraphicRecordSize = 48;
        public const int VertexRecordSize = 32;
        public const int IndexRecordSize = 2;
        public const int BoundaryRecordSize = 28;
        public const int MaxBoundaryPlane = 3;

        /// <summary>
        ///     Reads and validates the 32-byte UOWM header at the stream's current position, leaving
        ///     the stream just after it. The stream must be seekable and hold exactly
        ///     <c>32 + 48 g + 32 v + 2 i + 28 b</c> bytes from that position; every count must fit an int.
        ///     Throws InvalidDataException (or ArgumentNullException) otherwise.
        /// </summary>
        public static WorldModelPackHeader ReadHeader(Stream stream)
        {
            if (stream == null)
            {
                throw new ArgumentNullException("stream");
            }

            if (!stream.CanSeek)
            {
                throw new InvalidDataException("World model pack stream must be seekable.");
            }

            long start = stream.Position;
            long remaining = stream.Length - start;
            if (start < 0 || remaining < HeaderSize)
            {
                throw new InvalidDataException("World model pack header is truncated.");
            }

            byte[] header = new byte[HeaderSize];
            int read = 0;
            while (read < HeaderSize)
            {
                int n = stream.Read(header, read, HeaderSize - read);
                if (n <= 0)
                {
                    throw new InvalidDataException("World model pack header is truncated.");
                }

                read += n;
            }

            if (header[0] != (byte)'U' || header[1] != (byte)'O' || header[2] != (byte)'W' || header[3] != (byte)'M')
            {
                throw new InvalidDataException("Unsupported world model pack magic.");
            }

            if (ReadU32(header, 4) != Version)
            {
                throw new InvalidDataException("Unsupported world model pack version.");
            }

            uint graphics = ReadU32(header, 8);
            uint vertices = ReadU32(header, 12);
            uint indices = ReadU32(header, 16);
            uint pages = ReadU32(header, 20);
            uint boundaries = ReadU32(header, 24);
            uint reserved = ReadU32(header, 28);
            long expected = checked(HeaderSize + (long)GraphicRecordSize * graphics + (long)VertexRecordSize * vertices +
                (long)IndexRecordSize * indices + (long)BoundaryRecordSize * boundaries);
            if (expected != remaining)
            {
                throw new InvalidDataException("Invalid world model pack length.");
            }

            if (graphics > int.MaxValue || vertices > int.MaxValue || indices > int.MaxValue || boundaries > int.MaxValue)
            {
                throw new InvalidDataException("World model pack counts exceed the supported range.");
            }

            return new WorldModelPackHeader(start, graphics, vertices, indices, pages, boundaries, reserved);
        }

        /// <summary>
        ///     Whether a graphic record is valid in its table: ids strictly ascending, an existing
        ///     page, and vertex and index ranges inside the pack (64-bit sums, no overflow).
        /// </summary>
        public static bool IsValidGraphicRecord(in WorldModelPackHeader header, int recordIndex, ushort previousId,
            ushort id, ushort page, uint firstVertex, uint vertexCount, uint firstIndex, uint indexCount)
        {
            return (recordIndex == 0 || previousId < id) &&
                page < header.PageCount &&
                (ulong)firstVertex + vertexCount <= header.VertexCount &&
                (ulong)firstIndex + indexCount <= header.IndexCount;
        }

        /// <summary>Whether every index of a graphic's range is relative to, and inside, its own vertices.</summary>
        public static bool AreValidRelativeIndices(ushort[] indices, uint firstIndex, uint indexCount, uint vertexCount)
        {
            if (indices == null || (ulong)firstIndex + indexCount > (ulong)indices.Length)
            {
                return false;
            }

            long end = (long)firstIndex + indexCount;
            for (long k = firstIndex; k < end; k++)
            {
                if (indices[k] >= vertexCount)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Whether a boundary record names a plane 0..3 and an index range inside its graphic's.</summary>
        public static bool IsValidBoundaryRecord(byte plane, uint firstIndex, uint indexCount, uint graphicIndexCount)
        {
            return plane <= MaxBoundaryPlane && (ulong)firstIndex + indexCount <= graphicIndexCount;
        }

        private static uint ReadU32(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }
    }

    /// <summary>The validated counts of a UOWM v1 pack (all little-endian, unsigned on disk).</summary>
    public readonly struct WorldModelPackHeader
    {
        /// <summary>Stream position of the header's first byte.</summary>
        public readonly long Offset;
        public readonly uint GraphicCount, VertexCount, IndexCount, PageCount, BoundaryCount, Reserved;

        public WorldModelPackHeader(long offset, uint graphicCount, uint vertexCount, uint indexCount, uint pageCount,
            uint boundaryCount, uint reserved)
        {
            Offset = offset;
            GraphicCount = graphicCount;
            VertexCount = vertexCount;
            IndexCount = indexCount;
            PageCount = pageCount;
            BoundaryCount = boundaryCount;
            Reserved = reserved;
        }

        /// <summary>Total pack length in bytes, header included.</summary>
        public long Length
        {
            get
            {
                return WorldModelPack.HeaderSize + (long)WorldModelPack.GraphicRecordSize * GraphicCount +
                    (long)WorldModelPack.VertexRecordSize * VertexCount + (long)WorldModelPack.IndexRecordSize * IndexCount +
                    (long)WorldModelPack.BoundaryRecordSize * BoundaryCount;
            }
        }
    }

    public struct PackedGraphic
    {
        public ushort Id;
        public int FirstVertex;
        public int VertexCount;
        public int FirstIndex;
        public int IndexCount;
        public uint Flags;
        public int MinX;
        public int MinY;
        public int MinZ;
        public int MaxX;
        public int MaxY;
        public int MaxZ;

        public int QuarterTurns
        {
            get { return (int)((Flags >> 3) & 3); }
        }
    }

    public struct RawModelVertex
    {
        public float X;
        public float Y;
        public float Z;
        public byte Role;
        public byte Flags;

        public RawModelVertex(float x, float y, float z, byte role, byte flags)
        {
            X = x;
            Y = y;
            Z = z;
            Role = role;
            Flags = flags;
        }
    }

    public struct RawModelSpec
    {
        public ushort Id;
        public uint Flags;
        public RawModelVertex[] Vertices;
        public ushort[] Indices;

        public RawModelSpec(ushort id, uint flags, RawModelVertex[] vertices, ushort[] indices)
        {
            Id = id;
            Flags = flags;
            Vertices = vertices;
            Indices = indices;
        }
    }

    public sealed class WorldModelData
    {
        public readonly PackedGraphic[] Graphics;
        public readonly int[] GraphicIndexById;
        public readonly int[] VertexX;
        public readonly int[] VertexY;
        public readonly int[] VertexZ;
        public readonly byte[] VertexRole;
        public readonly byte[] VertexFlags;
        public readonly ushort[] Indices;
        public readonly int WalkOverhangTiles;
        public readonly int ProjectileOverhangTiles;
        public readonly int RawWalkOverhangTiles;
        public readonly int RawProjectileOverhangTiles;

        private WorldModelData(
            PackedGraphic[] graphics,
            int[] graphicIndexById,
            int[] vertexX,
            int[] vertexY,
            int[] vertexZ,
            byte[] vertexRole,
            byte[] vertexFlags,
            ushort[] indices,
            int rawWalkOverhangTiles,
            int rawProjectileOverhangTiles)
        {
            Graphics = graphics;
            GraphicIndexById = graphicIndexById;
            VertexX = vertexX;
            VertexY = vertexY;
            VertexZ = vertexZ;
            VertexRole = vertexRole;
            VertexFlags = vertexFlags;
            Indices = indices;
            RawWalkOverhangTiles = rawWalkOverhangTiles;
            RawProjectileOverhangTiles = rawProjectileOverhangTiles;
            WalkOverhangTiles = rawWalkOverhangTiles > WorldModelPack.MaxWalkOverhangLimit
                ? WorldModelPack.MaxWalkOverhangLimit
                : rawWalkOverhangTiles;
            ProjectileOverhangTiles = rawProjectileOverhangTiles > WorldModelPack.MaxProjectileOverhangLimit
                ? WorldModelPack.MaxProjectileOverhangLimit
                : rawProjectileOverhangTiles;
        }

        public static int ToFixed64(float value)
        {
            double d = value;
            if (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d) > WorldModelPack.MaxVertexCoord)
            {
                throw new InvalidDataException("World model vertex coordinate out of valid range.");
            }

            double scaled = d * WorldModelPack.Scale;
            return (int)Math.Floor(scaled + 0.5);
        }

        public static void RotateQuarterTurns(ref int x, ref int y, int quarterTurns)
        {
            int turns = quarterTurns & 3;
            for (int t = 0; t < turns; t++)
            {
                int nx = WorldModelPack.TileUnits - y;
                y = x;
                x = nx;
            }
        }

        public bool TryGetGraphic(int id, out PackedGraphic graphic)
        {
            if (id >= 0 && id < GraphicIndexById.Length)
            {
                int idx = GraphicIndexById[id];
                if (idx >= 0)
                {
                    graphic = Graphics[idx];
                    return true;
                }
            }

            graphic = new PackedGraphic();
            return false;
        }

        public static WorldModelData Load(Stream stream)
        {
            WorldModelPackHeader packHeader = WorldModelPack.ReadHeader(stream);
            uint boundaryCountU = packHeader.BoundaryCount;
            int graphicCount = (int)packHeader.GraphicCount;
            int vertexCount = (int)packHeader.VertexCount;
            int indexCount = (int)packHeader.IndexCount;

            PackedGraphic[] graphics = new PackedGraphic[graphicCount];
            int[] indexById = new int[65536];
            for (int i = 0; i < indexById.Length; i++)
            {
                indexById[i] = -1;
            }

            // Read graphic entries (48 bytes each).
            byte[] buffer = new byte[65536];
            int gRead = 0;
            while (gRead < graphicCount)
            {
                int batch = Math.Min(graphicCount - gRead, buffer.Length / 48);
                ReadExact(stream, buffer, 0, batch * 48);
                for (int i = 0; i < batch; i++)
                {
                    int o = i * 48;
                    ushort id = ReadUInt16LE(buffer, o);
                    ushort page = ReadUInt16LE(buffer, o + 2);
                    uint firstVertex = ReadUInt32LE(buffer, o + 4);
                    uint vCount = ReadUInt32LE(buffer, o + 8);
                    uint firstIndex = ReadUInt32LE(buffer, o + 12);
                    uint iCount = ReadUInt32LE(buffer, o + 16);
                    uint flags = ReadUInt32LE(buffer, o + 44);

                    int gi = gRead + i;
                    if (!WorldModelPack.IsValidGraphicRecord(packHeader, gi, gi > 0 ? graphics[gi - 1].Id : (ushort)0,
                        id, page, firstVertex, vCount, firstIndex, iCount))
                    {
                        throw new InvalidDataException("Invalid world model graphic table.");
                    }

                    PackedGraphic g = new PackedGraphic
                    {
                        Id = id,
                        FirstVertex = checked((int)firstVertex),
                        VertexCount = checked((int)vCount),
                        FirstIndex = checked((int)firstIndex),
                        IndexCount = checked((int)iCount),
                        Flags = flags
                    };
                    graphics[gi] = g;
                    indexById[id] = gi;
                }

                gRead += batch;
            }

            // Read raw unrotated quantized vertices (32 bytes each).
            int[] vx = new int[vertexCount];
            int[] vy = new int[vertexCount];
            int[] vz = new int[vertexCount];
            byte[] vRole = new byte[vertexCount];
            byte[] vFlags = new byte[vertexCount];

            int vRead = 0;
            while (vRead < vertexCount)
            {
                int batch = Math.Min(vertexCount - vRead, buffer.Length / 32);
                ReadExact(stream, buffer, 0, batch * 32);
                for (int i = 0; i < batch; i++)
                {
                    int o = i * 32;
                    int vi = vRead + i;
                    vx[vi] = ToFixed64(ReadSingleLE(buffer, o));
                    vy[vi] = ToFixed64(ReadSingleLE(buffer, o + 4));
                    vz[vi] = ToFixed64(ReadSingleLE(buffer, o + 8));
                    vRole[vi] = buffer[o + 23];
                    vFlags[vi] = buffer[o + 24];
                }

                vRead += batch;
            }

            // Read relative triangle indices (2 bytes each).
            ushort[] indices = new ushort[indexCount];
            int idxRead = 0;
            while (idxRead < indexCount)
            {
                int batch = Math.Min(indexCount - idxRead, buffer.Length / 2);
                ReadExact(stream, buffer, 0, batch * 2);
                for (int i = 0; i < batch; i++)
                {
                    indices[idxRead + i] = ReadUInt16LE(buffer, i * 2);
                }

                idxRead += batch;
            }

            // Validate relative indices and compute per-graphic rotated bounds without mutating shared vertices.
            int rawWalkOverhang;
            int rawProjectileOverhang;
            ComputeRotatedBoundsAndValidate(graphics, vx, vy, vz, indices, out rawWalkOverhang, out rawProjectileOverhang);

            // Boundary table is not required for collision; skip cleanly.
            if (boundaryCountU > 0)
            {
                stream.Seek(28L * boundaryCountU, SeekOrigin.Current);
            }

            return new WorldModelData(graphics, indexById, vx, vy, vz, vRole, vFlags, indices, rawWalkOverhang, rawProjectileOverhang);
        }

        public static WorldModelData FromModels(RawModelSpec[] specs)
        {
            if (specs == null)
            {
                throw new ArgumentNullException("specs");
            }

            RawModelSpec[] sorted = (RawModelSpec[])specs.Clone();
            Array.Sort(sorted, CompareSpecs);

            int totalVertices = 0;
            int totalIndices = 0;
            for (int i = 0; i < sorted.Length; i++)
            {
                if (i > 0 && sorted[i - 1].Id >= sorted[i].Id)
                {
                    throw new ArgumentException("Duplicate model graphic id: " + sorted[i].Id);
                }

                RawModelVertex[] verts = sorted[i].Vertices ?? new RawModelVertex[0];
                ushort[] idx = sorted[i].Indices ?? new ushort[0];
                totalVertices += verts.Length;
                totalIndices += idx.Length;
            }

            PackedGraphic[] graphics = new PackedGraphic[sorted.Length];
            int[] indexById = new int[65536];
            for (int i = 0; i < indexById.Length; i++)
            {
                indexById[i] = -1;
            }

            int[] vx = new int[totalVertices];
            int[] vy = new int[totalVertices];
            int[] vz = new int[totalVertices];
            byte[] vRole = new byte[totalVertices];
            byte[] vFlags = new byte[totalVertices];
            ushort[] indices = new ushort[totalIndices];

            int vCursor = 0;
            int iCursor = 0;
            for (int g = 0; g < sorted.Length; g++)
            {
                RawModelSpec spec = sorted[g];
                RawModelVertex[] verts = spec.Vertices ?? new RawModelVertex[0];
                ushort[] idx = spec.Indices ?? new ushort[0];

                for (int v = 0; v < verts.Length; v++)
                {
                    vx[vCursor + v] = ToFixed64(verts[v].X);
                    vy[vCursor + v] = ToFixed64(verts[v].Y);
                    vz[vCursor + v] = ToFixed64(verts[v].Z);
                    vRole[vCursor + v] = verts[v].Role;
                    vFlags[vCursor + v] = verts[v].Flags;
                }

                for (int k = 0; k < idx.Length; k++)
                {
                    indices[iCursor + k] = idx[k];
                }

                graphics[g] = new PackedGraphic
                {
                    Id = spec.Id,
                    FirstVertex = vCursor,
                    VertexCount = verts.Length,
                    FirstIndex = iCursor,
                    IndexCount = idx.Length,
                    Flags = spec.Flags
                };
                indexById[spec.Id] = g;
                vCursor += verts.Length;
                iCursor += idx.Length;
            }

            int rawWalkOverhang;
            int rawProjectileOverhang;
            ComputeRotatedBoundsAndValidate(graphics, vx, vy, vz, indices, out rawWalkOverhang, out rawProjectileOverhang);
            return new WorldModelData(graphics, indexById, vx, vy, vz, vRole, vFlags, indices, rawWalkOverhang, rawProjectileOverhang);
        }

        private static int CompareSpecs(RawModelSpec a, RawModelSpec b)
        {
            return a.Id.CompareTo(b.Id);
        }

        private static void ComputeRotatedBoundsAndValidate(
            PackedGraphic[] graphics,
            int[] vx,
            int[] vy,
            int[] vz,
            ushort[] indices,
            out int maxWalkOverhang,
            out int maxProjectileOverhang)
        {
            maxWalkOverhang = 0;
            maxProjectileOverhang = 0;
            for (int gi = 0; gi < graphics.Length; gi++)
            {
                PackedGraphic g = graphics[gi];
                if (!WorldModelPack.AreValidRelativeIndices(indices, (uint)g.FirstIndex, (uint)g.IndexCount, (uint)g.VertexCount))
                {
                    throw new InvalidDataException("Invalid relative index in world model graphic.");
                }

                if (g.VertexCount == 0)
                {
                    graphics[gi] = g;
                    continue;
                }

                int minX = int.MaxValue;
                int minY = int.MaxValue;
                int minZ = int.MaxValue;
                int maxX = int.MinValue;
                int maxY = int.MinValue;
                int maxZ = int.MinValue;
                int turns = g.QuarterTurns;
                int endVert = g.FirstVertex + g.VertexCount;
                for (int vi = g.FirstVertex; vi < endVert; vi++)
                {
                    int x = vx[vi];
                    int y = vy[vi];
                    int z = vz[vi];
                    if (turns != 0)
                    {
                        RotateQuarterTurns(ref x, ref y, turns);
                    }

                    if (x < minX) { minX = x; }
                    if (x > maxX) { maxX = x; }
                    if (y < minY) { minY = y; }
                    if (y > maxY) { maxY = y; }
                    if (z < minZ) { minZ = z; }
                    if (z > maxZ) { maxZ = z; }
                }

                g.MinX = minX;
                g.MinY = minY;
                g.MinZ = minZ;
                g.MaxX = maxX;
                g.MaxY = maxY;
                g.MaxZ = maxZ;
                graphics[gi] = g;

                int outside = Math.Max(Math.Max(-minX, -minY), Math.Max(maxX - WorldModelPack.TileUnits, maxY - WorldModelPack.TileUnits));
                if (g.IndexCount > 0)
                {
                    int shiftedOutside = Math.Max(0, outside) + WorldModelPack.MaxDynamicShift;
                    int tiles = (shiftedOutside + WorldModelPack.TileUnits - 1) / WorldModelPack.TileUnits;
                    if (tiles > maxProjectileOverhang)
                    {
                        maxProjectileOverhang = tiles;
                    }

                    if (tiles > maxWalkOverhang)
                    {
                        maxWalkOverhang = tiles;
                    }
                }
            }
        }

        private static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int read = stream.Read(buffer, offset, count);
                if (read <= 0)
                {
                    throw new EndOfStreamException("Unexpected end of world model pack.");
                }

                offset += read;
                count -= read;
            }
        }

        private static ushort ReadUInt16LE(byte[] b, int o)
        {
            return (ushort)(b[o] | (b[o + 1] << 8));
        }

        private static uint ReadUInt32LE(byte[] b, int o)
        {
            return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        }

        private static float ReadSingleLE(byte[] b, int o)
        {
            if (BitConverter.IsLittleEndian)
            {
                return BitConverter.ToSingle(b, o);
            }

            byte[] tmp = new byte[4];
            tmp[0] = b[o + 3];
            tmp[1] = b[o + 2];
            tmp[2] = b[o + 1];
            tmp[3] = b[o];
            return BitConverter.ToSingle(tmp, 0);
        }
    }
}
