// Shared deterministic 3D world/prop swept collider and normal reflection for SpherePhysics.
// Pure C# 7.3 with zero external dependencies (shared by ClassicUO, ServUO and ModernUO).
using System;
using Uohd.World;
using Uohd.WorldModels;

namespace Uohd.Physics
{
    public struct PhysicsHit
    {
        public bool Hit;
        public long Fraction;
        public long NormalX;
        public long NormalY;
        public long NormalZ;
        public int Graphic;
        public byte FaceRole;
    }

    public static partial class SpherePhysics
    {
        public const long HitFractionOne = WorldModelCollision.FractionOne;

        public static void ReflectVelocity(
            ref long vx, ref long vy, ref long vz,
            long nx, long ny, long nz,
            long restitution)
        {
            long vn = (vx * nx + vy * ny + vz * nz) / TrigOne;
            if (vn >= 0)
            {
                return;
            }

            long j = -(One + restitution) * vn / One;
            vx += j * nx / TrigOne;
            vy += j * ny / TrigOne;
            vz += j * nz / TrigOne;
        }

        private static long ToModelXY64(long worldQ, int tile, sbyte sub)
        {
            return FloorDiv((worldQ - tile * One - sub * FineUnit) * WorldModelPack.Scale, FineUnit)
                + 11L * WorldModelPack.Scale;
        }

        private static long ToModelZ64(long worldQ, int baseZ)
        {
            return FloorDiv(worldQ * 70L * WorldModelPack.Scale, One * 9L) - (long)baseZ * WorldModelPack.Scale;
        }

        private static bool RecordHit(
            ref bool found,
            ref PhysicsHit best,
            long fraction,
            long nx, long ny, long nz,
            int graphic,
            byte faceRole)
        {
            if (fraction < 0)
            {
                fraction = 0;
            }
            else if (fraction > HitFractionOne)
            {
                fraction = HitFractionOne;
            }

            if (found)
            {
                if (fraction > best.Fraction)
                {
                    return false;
                }

                if (fraction == best.Fraction && !WinsTie(graphic, faceRole, nx, ny, nz, best))
                {
                    return false;
                }
            }

            found = true;
            best = new PhysicsHit
            {
                Hit = true,
                Fraction = fraction,
                NormalX = nx,
                NormalY = ny,
                NormalZ = nz,
                Graphic = graphic,
                FaceRole = faceRole
            };
            return true;
        }

        private static bool WinsTie(int graphic, byte faceRole, long nx, long ny, long nz, PhysicsHit best)
        {
            if (graphic != best.Graphic) { return graphic < best.Graphic; }
            if (faceRole != best.FaceRole) { return faceRole < best.FaceRole; }
            if (nx != best.NormalX) { return nx < best.NormalX; }
            if (ny != best.NormalY) { return ny < best.NormalY; }
            return nz < best.NormalZ;
        }

        private static bool SweepShapeBox(
            ShapeGeometry geometry, int tx, int ty, int baseZ, sbyte subX, sbyte subY,
            long fromX, long fromY, long fromZ, long x, long y, long z,
            long radius, long bodyHeight,
            out ShapeRayHit hit)
        {
            const int unit = ShapeGeometry.Unit;
            ShapePoint from = new ShapePoint(
                (int)FloorDiv((fromX - tx * One - subX * FineUnit) * unit, FineUnit) + 11 * unit,
                (int)FloorDiv((fromY - ty * One - subY * FineUnit) * unit, FineUnit) + 11 * unit,
                (int)FloorDiv(fromZ * 70L * unit, One * 9L) - baseZ * unit);
            ShapePoint to = new ShapePoint(
                (int)FloorDiv((x - tx * One - subX * FineUnit) * unit, FineUnit) + 11 * unit,
                (int)FloorDiv((y - ty * One - subY * FineUnit) * unit, FineUnit) + 11 * unit,
                (int)FloorDiv(z * 70L * unit, One * 9L) - baseZ * unit);
            int half = (int)((radius * unit + FineUnit - 1) / FineUnit);
            int height = (int)((bodyHeight * 70L * unit + One * 9L - 1) / (One * 9L));
            bool near = false;
            foreach (ShapePart part in geometry.Parts)
            {
                if (!geometry.Materials[part.MaterialIndex].Collides)
                {
                    continue;
                }

                if (Math.Max(from.X, to.X) + half < part.X0 * unit || Math.Min(from.X, to.X) - half > part.X1 * unit ||
                    Math.Max(from.Y, to.Y) + half < part.Y0 * unit || Math.Min(from.Y, to.Y) - half > part.Y1 * unit ||
                    Math.Max(from.Z, to.Z) + height < part.Z0 * unit || Math.Min(from.Z, to.Z) > part.Z1 * unit)
                {
                    continue;
                }

                near = true;
                break;
            }

            if (!near)
            {
                hit = new ShapeRayHit();
                return false;
            }

            return geometry.SweepBox(from, to, half, half, height, out hit);
        }

        private struct RationalTime
        {
            public long N;
            public long D;

            public RationalTime(long n, long d)
            {
                if (d < 0)
                {
                    n = -n;
                    d = -d;
                }

                N = n;
                D = d;
            }

            public int Compare(RationalTime b)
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

        private static bool SweepTileBox(
            long fromX, long fromY, long fromZ,
            long toX, long toY, long toZ,
            long radius, long height,
            long minX, long maxX, long minY, long maxY, long minZ, long maxZ,
            out long fraction, out long exitFraction, out long nx, out long ny, out long nz)
        {
            fraction = HitFractionOne;
            exitFraction = HitFractionOne;
            nx = 0;
            ny = 0;
            nz = TrigOne;

            long eMinX = minX - radius;
            long eMaxX = maxX + radius;
            long eMinY = minY - radius;
            long eMaxY = maxY + radius;
            long eMinZ = minZ - height;
            long eMaxZ = maxZ;

            long dx = toX - fromX;
            long dy = toY - fromY;
            long dz = toZ - fromZ;

            // Quick reject if no overlap at all.
            if (Math.Max(fromX, toX) < eMinX || Math.Min(fromX, toX) > eMaxX ||
                Math.Max(fromY, toY) < eMinY || Math.Min(fromY, toY) > eMaxY ||
                Math.Max(fromZ, toZ) < eMinZ || Math.Min(fromZ, toZ) > eMaxZ)
            {
                return false;
            }

            RationalTime t0 = new RationalTime(0, 1);
            RationalTime t1 = new RationalTime(1, 1);
            long hitNX = 0, hitNY = 0, hitNZ = 0;

            if (!ClipSlab(fromX, dx, eMinX, eMaxX, -TrigOne, 0, 0, ref t0, ref t1, ref hitNX, ref hitNY, ref hitNZ) ||
                !ClipSlab(fromY, dy, eMinY, eMaxY, 0, -TrigOne, 0, ref t0, ref t1, ref hitNX, ref hitNY, ref hitNZ) ||
                !ClipSlab(fromZ, dz, eMinZ, eMaxZ, 0, 0, -TrigOne, ref t0, ref t1, ref hitNX, ref hitNY, ref hitNZ))
            {
                return false;
            }

            if (hitNX == 0 && hitNY == 0 && hitNZ == 0)
            {
                // Already inside: choose dominant displacement axis opposing motion.
                long adx = Math.Abs(dx), ady = Math.Abs(dy), adz = Math.Abs(dz);
                if (adx == 0 && ady == 0 && adz == 0)
                {
                    fraction = 0;
                    nx = 0;
                    ny = 0;
                    nz = TrigOne;
                    return true;
                }

                if (adx >= ady && adx >= adz)
                {
                    hitNX = dx > 0 ? -TrigOne : TrigOne;
                }
                else if (ady >= adz)
                {
                    hitNY = dy > 0 ? -TrigOne : TrigOne;
                }
                else
                {
                    hitNZ = dz > 0 ? -TrigOne : TrigOne;
                }
            }

            fraction = (long)((decimal)t0.N * HitFractionOne / t0.D);
            exitFraction = (long)((decimal)t1.N * HitFractionOne / t1.D);
            if (exitFraction < 0)
            {
                exitFraction = 0;
            }
            else if (exitFraction > HitFractionOne)
            {
                exitFraction = HitFractionOne;
            }

            if (fraction < 0)
            {
                fraction = 0;
            }
            else if (fraction > HitFractionOne)
            {
                fraction = HitFractionOne;
            }

            nx = hitNX;
            ny = hitNY;
            nz = hitNZ;
            return true;
        }

        private static bool ClipSlab(
            long start, long delta, long minB, long maxB,
            long axNX, long axNY, long axNZ,
            ref RationalTime t0, ref RationalTime t1,
            ref long hitNX, ref long hitNY, ref long hitNZ)
        {
            if (delta == 0)
            {
                return start >= minB && start <= maxB;
            }

            RationalTime nearT;
            RationalTime farT;
            long nSign;
            if (delta > 0)
            {
                nearT = new RationalTime(minB - start, delta);
                farT = new RationalTime(maxB - start, delta);
                nSign = 1;
            }
            else
            {
                nearT = new RationalTime(start - maxB, -delta);
                farT = new RationalTime(start - minB, -delta);
                nSign = -1;
            }

            if (nearT.Compare(t0) > 0)
            {
                t0 = nearT;
                hitNX = axNX * nSign;
                hitNY = axNY * nSign;
                hitNZ = axNZ * nSign;
            }

            if (farT.Compare(t1) < 0)
            {
                t1 = farT;
            }

            return t0.Compare(t1) <= 0;
        }

        private static bool LandNormal(ISphereTerrain terrain, long x, long y, out long nx, out long ny, out long nz)
        {
            int lx = (int)FloorDiv(x, One);
            int ly = (int)FloorDiv(y, One);
            long fx = x - lx * One;
            long fy = y - ly * One;
            int z00, z10, z01, z11;
            bool imp;
            if (!terrain.GetLand(lx, ly, out z00, out imp) ||
                !terrain.GetLand(lx + 1, ly, out z10, out imp) ||
                !terrain.GetLand(lx, ly + 1, out z01, out imp) ||
                !terrain.GetLand(lx + 1, ly + 1, out z11, out imp))
            {
                nx = 0;
                ny = 0;
                nz = TrigOne;
                return false;
            }

            // Bilinear height surface derivatives per tile:
            // dh/dx in UO Z = (z10 - z00) * (1 - fy) + (z11 - z01) * fy
            // dh/dy in UO Z = (z01 - z00) * (1 - fx) + (z11 - z10) * fx
            long dhdx = (long)(z10 - z00) * (One - fy) + (long)(z11 - z01) * fy;
            long dhdy = (long)(z01 - z00) * (One - fx) + (long)(z11 - z10) * fx;
            // Convert Z slope to isotropic tile units (9/70 per UO Z).
            long gx = -dhdx * 9L / 70L;
            long gy = -dhdy * 9L / 70L;
            long gz = One;
            long maxAbs = Math.Max(Math.Abs(gx), Math.Max(Math.Abs(gy), Math.Abs(gz)));
            while (maxAbs > (1L << 28))
            {
                gx >>= 1;
                gy >>= 1;
                gz >>= 1;
                maxAbs >>= 1;
            }

            long len = Isqrt(gx * gx + gy * gy + gz * gz);
            if (len == 0)
            {
                nx = 0;
                ny = 0;
                nz = TrigOne;
                return true;
            }

            nx = gx * TrigOne / len;
            ny = gy * TrigOne / len;
            nz = gz * TrigOne / len;
            return true;
        }

        public static bool SweepWorld(
            ISphereTerrain terrain,
            long fromX, long fromY, long fromZ,
            long toX, long toY, long toZ,
            long radius, long height,
            out PhysicsHit hit,
            int? supportZ = null,
            bool waterLanding = false,
            int? jumpStartZ = null,
            bool staticOnly = false)
        {
            hit = new PhysicsHit();
            if (height == 0)
            {
                height = radius * 2;
            }

            if (_statics == null || _statics.Length < 256)
            {
                _statics = new SphereStatic[256];
            }

            bool found = false;
            PhysicsHit best = new PhysicsHit();

            // 1. Check interpolated land height surface.
            int lx = (int)FloorDiv(toX, One);
            int ly = (int)FloorDiv(toY, One);
            long fx = toX - lx * One;
            long fy = toY - ly * One;
            long z00 = LandZAtTile(terrain, lx, ly, toZ);
            long z10 = LandZAtTile(terrain, lx + 1, ly, toZ);
            long z01 = LandZAtTile(terrain, lx, ly + 1, toZ);
            long z11 = LandZAtTile(terrain, lx + 1, ly + 1, toZ);
            long north = z00 + (z10 - z00) * fx / One;
            long south = z01 + (z11 - z01) * fx / One;
            long landHeight = north + (south - north) * fy / One;
            if (supportZ.HasValue)
            {
                landHeight = Math.Min(landHeight, ZToQ(supportZ.Value));
            }

            if (toZ < landHeight)
            {
                long lnx, lny, lnz;
                LandNormal(terrain, toX, toY, out lnx, out lny, out lnz);
                long frac = HitFractionOne;
                if (fromZ >= landHeight && fromZ != toZ)
                {
                    frac = FloorDiv((fromZ - landHeight) * HitFractionOne, fromZ - toZ);
                }
                else
                {
                    frac = 0;
                }

                RecordHit(ref found, ref best, frac, lnx, lny, lnz, -1, 0);
            }

            // 2. Sweep neighboring tiles for 3D world/prop models, ShapeGeometry, and footprint boxes.
            long minWX = Math.Min(fromX, toX) - radius;
            long maxWX = Math.Max(fromX, toX) + radius;
            long minWY = Math.Min(fromY, toY) - radius;
            long maxWY = Math.Max(fromY, toY) + radius;
            int left = TileOf(minWX);
            int right = TileOf(maxWX);
            int northTile = TileOf(minWY);
            int southTile = TileOf(maxWY);
            int endLeft = TileOf(toX - radius);
            int endRight = TileOf(toX + radius);
            int endNorth = TileOf(toY - radius);
            int endSouth = TileOf(toY + radius);

            int overhangReach = WorldModelCollision.Loaded
                ? (jumpStartZ.HasValue ? WorldModelCollision.WalkOverhangTiles : WorldModelCollision.ProjectileOverhangTiles)
                : 1;
            int reach = Math.Max(Shapes.RoofTileReach, overhangReach);
            int roofs = 0;
            int walls = 0;
            long half64 = (radius * WorldModelPack.Scale + FineUnit - 1) / FineUnit;
            long height64 = (height * 70L * WorldModelPack.Scale + One * 9L - 1) / (One * 9L);

            for (int tx = left - reach; tx <= right + reach; tx++)
            {
                for (int ty = northTile - reach; ty <= southTile + reach; ty++)
                {
                    bool inSegment = tx >= left && tx <= right && ty >= northTile && ty <= southTile;
                    bool ownTile = tx >= endLeft && tx <= endRight && ty >= endNorth && ty <= endSouth;
                    int landZ;
                    bool impassable;
                    if (!terrain.GetLand(tx, ty, out landZ, out impassable))
                    {
                        if (jumpStartZ.HasValue ? ownTile : inSegment)
                        {
                            long dx = toX - fromX, dy = toY - fromY, dz = toZ - fromZ;
                            long bnx = Math.Abs(dx) >= Math.Abs(dy) && Math.Abs(dx) >= Math.Abs(dz) ? (dx > 0 ? -TrigOne : TrigOne) : 0;
                            long bny = bnx == 0 && Math.Abs(dy) >= Math.Abs(dz) ? (dy > 0 ? -TrigOne : TrigOne) : 0;
                            long bnz = bnx == 0 && bny == 0 ? (dz > 0 ? -TrigOne : TrigOne) : 0;
                            RecordHit(ref found, ref best, 0, bnx, bny, bnz, -1, 0);
                        }

                        continue;
                    }

                    // An active item is present in the dynamic tile list itself.
                    // Body-to-body contacts are handled in StepWorld.
                    int count = staticOnly ? terrain.GetStatics(tx, ty, _statics)
                                           : ProjectileStatics(terrain, tx, ty, _statics);
                    for (int i = 0; i < count; i++)
                    {
                        SphereStatic tile = _statics[i];
                        if (waterLanding && supportZ.HasValue && tile.Wet && tile.Height == 0 && tile.Z <= supportZ.Value)
                        {
                            continue;
                        }

                        Shapes.Structure structure = Shapes.GetStructure(tile.Graphic);
                        bool jumpWall = jumpStartZ.HasValue && (structure == null
                            ? tile.Wall && tile.Impassable
                            : structure.Class == "wall" || structure.Class == "lowWall" || structure.Class == "opening");
                        int wallHeight = jumpWall ? Math.Max(tile.Height, structure != null ? structure.Top : 0) : 0;
                        if (jumpWall && wallHeight == 0 && structure != null)
                        {
                            wallHeight = structure.ArtTop;
                        }

                        bool fullWall = jumpWall && (wallHeight == 0 ||
                            (wallHeight >= CharacterJump.FootHeight || (structure != null && structure.Class == "opening")) &&
                            tile.Z + wallHeight > jumpStartZ.GetValueOrDefault());

                        bool jumpSurface = jumpStartZ.HasValue && tile.Surface && !tile.Impassable && !tile.Roof && !jumpWall;

                        // Keep roof/wall collection for shared gable/course/roof joints.
                        if (structure != null && (structure.Class == "wall" || structure.Class == "opening" || structure.Class == "lowWall"))
                        {
                            ShapeGeometry wallGeometry = Shapes.GetGeometry(tile.Graphic);
                            if (ownTile || (wallGeometry != null && wallGeometry.Detailed))
                            {
                                AddRoofPiece(ref _roofWalls, ref walls, new RoofPlacement
                                {
                                    Wall = structure,
                                    Geometry = wallGeometry,
                                    X = tx,
                                    Y = ty,
                                    Z = tile.Z,
                                    Graphic = tile.Graphic
                                });
                            }
                        }

                        // Primary path: exact 3D world/prop triangle collision when packed model is present.
                        CompiledWorldModel model;
                        if (WorldModelCollision.TryGetModel(tile.Graphic, out model) && model.Triangles.Length > 0 && !jumpSurface)
                        {
                            if (!jumpStartZ.HasValue || fullWall || tile.Impassable || tile.Roof || tile.Surface || jumpWall ||
                                (structure != null && structure.Class == "door"))
                            {
                                long fx64 = ToModelXY64(fromX, tx, tile.SubX);
                                long fy64 = ToModelXY64(fromY, ty, tile.SubY);
                                long fz64 = ToModelZ64(fromZ, tile.Z);
                                long tx64 = ToModelXY64(toX, tx, tile.SubX);
                                long ty64 = ToModelXY64(toY, ty, tile.SubY);
                                long tz64 = ToModelZ64(toZ, tile.Z);

                                WorldModelHit mhit;
                                if (model.SweepBox(fx64, fy64, fz64, tx64, ty64, tz64, half64, half64, height64, true, out mhit))
                                {
                                    RecordHit(ref found, ref best, mhit.Fraction, mhit.NormalX, mhit.NormalY, mhit.NormalZ, tile.Graphic, mhit.Role);
                                }

                                if (tile.Roof || tile.Surface)
                                {
                                    ShapeGeometry rgeom = Shapes.GetGeometry(tile.Graphic);
                                    if (rgeom != null && rgeom.Detailed && rgeom.Parts.Length > 0 && rgeom.RoofPitch >= 0)
                                    {
                                        AddRoofPiece(ref _roofPieces, ref roofs, new RoofPlacement { Geometry = rgeom, X = tx, Y = ty, Z = tile.Z });
                                    }
                                }

                                continue;
                            }
                        }

                        if (fullWall && ownTile && toZ + height > ZToQ(tile.Z) &&
                            Shapes.Blocks(tile.Graphic,
                                (int)FloorDiv(toX - tx * One - tile.SubX * FineUnit, FineUnit),
                                (int)FloorDiv(toY - ty * One - tile.SubY * FineUnit, FineUnit),
                                (int)(radius / FineUnit)))
                        {
                            long dx = toX - fromX, dy = toY - fromY, dz = toZ - fromZ;
                            long wnx = Math.Abs(dx) >= Math.Abs(dy) && Math.Abs(dx) >= Math.Abs(dz) ? (dx > 0 ? -TrigOne : TrigOne) : 0;
                            long wny = wnx == 0 && Math.Abs(dy) >= Math.Abs(dz) ? (dy > 0 ? -TrigOne : TrigOne) : 0;
                            long wnz = wnx == 0 && wny == 0 ? (dz > 0 ? -TrigOne : TrigOne) : 0;
                            RecordHit(ref found, ref best, 0, wnx, wny, wnz, tile.Graphic, 0);
                            continue;
                        }

                        ShapeGeometry doorGeometry = structure != null && structure.Class == "door" ? Shapes.GetGeometry(tile.Graphic) : null;
                        bool measuredDoor = doorGeometry != null && doorGeometry.Detailed && doorGeometry.Parts.Length > 0;
                        if (!(tile.Impassable || tile.Surface || tile.Roof || measuredDoor || jumpWall))
                        {
                            continue;
                        }

                        ShapeGeometry geometry = tile.Roof || tile.Surface ? Shapes.GetGeometry(tile.Graphic) : null;
                        if (geometry != null && geometry.Detailed && geometry.Parts.Length > 0 && (tile.Roof || geometry.RoofPitch >= 0))
                        {
                            ShapeRayHit rhit;
                            if (SweepShapeBox(geometry, tx, ty, tile.Z, tile.SubX, tile.SubY, fromX, fromY, fromZ, toX, toY, toZ, radius, height, out rhit))
                            {
                                int inx, iny, inz;
                                WorldModelCollision.ToIsotropicNormal(rhit.NormalX, rhit.NormalY, rhit.NormalZ, out inx, out iny, out inz);
                                RecordHit(ref found, ref best, rhit.Fraction, inx, iny, inz, tile.Graphic, 0);
                            }

                            if (geometry.RoofPitch >= 0)
                            {
                                AddRoofPiece(ref _roofPieces, ref roofs, new RoofPlacement { Wall = structure, Graphic = tile.Graphic, Geometry = geometry, X = tx, Y = ty, Z = tile.Z });
                            }

                            continue;
                        }

                        if (measuredDoor)
                        {
                            ShapeRayHit dhit;
                            if (SweepShapeBox(doorGeometry, tx, ty, tile.Z, tile.SubX, tile.SubY, fromX, fromY, fromZ, toX, toY, toZ, radius, height, out dhit))
                            {
                                int inx, iny, inz;
                                WorldModelCollision.ToIsotropicNormal(dhit.NormalX, dhit.NormalY, dhit.NormalZ, out inx, out iny, out inz);
                                RecordHit(ref found, ref best, dhit.Fraction, inx, iny, inz, tile.Graphic, 0);
                            }

                            AddRoofPiece(ref _roofWalls, ref walls, new RoofPlacement { Wall = structure, Geometry = doorGeometry, X = tx, Y = ty, Z = tile.Z });
                            continue;
                        }

                        if (jumpStartZ.HasValue ? !ownTile : !inSegment)
                        {
                            continue;
                        }

                        if (jumpWall && !fullWall)
                        {
                            ShapeGeometry barrier = Shapes.GetGeometry(tile.Graphic);
                            if (barrier != null && barrier.Detailed && barrier.Parts.Length > 0)
                            {
                                ShapeRayHit bhit;
                                if (SweepShapeBox(barrier, tx, ty, tile.Z, tile.SubX, tile.SubY, fromX, fromY, fromZ, toX, toY, toZ, radius, height, out bhit))
                                {
                                    int inx, iny, inz;
                                    WorldModelCollision.ToIsotropicNormal(bhit.NormalX, bhit.NormalY, bhit.NormalZ, out inx, out iny, out inz);
                                    RecordHit(ref found, ref best, bhit.Fraction, inx, iny, inz, tile.Graphic, 0);
                                }

                                continue;
                            }
                        }

                        long bottom = ZToQ(tile.Z);
                        int tileHeight = jumpWall ? wallHeight : (tile.Bridge ? tile.Height / 2 : tile.Height);
                        long top = ZToQ(tile.Z + (jumpSurface ? tileHeight : Math.Max(1, tileHeight)));
                        if (jumpStartZ.HasValue
                            ? (toZ >= top || toZ + height <= bottom)
                            : (Math.Min(fromZ, toZ) >= top || Math.Max(fromZ, toZ) + height <= bottom))
                        {
                            continue;
                        }

                        long tileMinX = tx * One + tile.SubX * FineUnit - One / 2;
                        long tileMaxX = tileMinX + One;
                        long tileMinY = ty * One + tile.SubY * FineUnit - One / 2;
                        long tileMaxY = tileMinY + One;
                        long bFrac, exitFrac, bnx, bny, bnz;
                        if (!SweepTileBox(fromX, fromY, fromZ, toX, toY, toZ, radius, height,
                            tileMinX, tileMaxX, tileMinY, tileMaxY, bottom, top,
                            out bFrac, out exitFrac, out bnx, out bny, out bnz))
                        {
                            continue;
                        }

                        if (!Shapes.HasFootprint(tile.Graphic))
                        {
                            RecordHit(ref found, ref best, bFrac, bnx, bny, bnz, tile.Graphic, 0);
                            continue;
                        }

                        long enterX = fromX + (toX - fromX) * bFrac / HitFractionOne;
                        long enterY = fromY + (toY - fromY) * bFrac / HitFractionOne;
                        long exitX = fromX + (toX - fromX) * exitFrac / HitFractionOne;
                        long exitY = fromY + (toY - fromY) * exitFrac / HitFractionOne;
                        long span = Math.Max(Math.Abs(exitX - enterX), Math.Abs(exitY - enterY));
                        int samples = exitFrac == bFrac ? 0 : (int)Math.Max(1L, Math.Min(64L, (span + FineUnit - 1) / FineUnit));
                        int stepDiv = samples == 0 ? 1 : samples;
                        int blockRadius = (int)(radius / FineUnit);
                        for (int si = 0; si <= samples; si++)
                        {
                            long tSample = bFrac + (exitFrac - bFrac) * si / stepDiv;
                            long qx = fromX + (toX - fromX) * tSample / HitFractionOne;
                            long qy = fromY + (toY - fromY) * tSample / HitFractionOne;
                            int sx = (int)FloorDiv(qx - tx * One - tile.SubX * FineUnit, FineUnit);
                            int sy = (int)FloorDiv(qy - ty * One - tile.SubY * FineUnit, FineUnit);
                            if (Shapes.Blocks(tile.Graphic, sx, sy, blockRadius))
                            {
                                RecordHit(ref found, ref best, tSample, bnx, bny, bnz, tile.Graphic, 0);
                                break;
                            }
                        }
                    }
                }
            }

            // 3. Joint solids: wall-to-roof joints, stacked wall course joints, and gable fills.
            if (roofs != 0 && walls != 0)
            {
                if (_roofJoints == null) { _roofJoints = new RoofJointCache(); }
                const int unit = ShapeGeometry.Unit;
                for (int wi = 0; wi < walls; wi++)
                {
                    for (int ri = 0; ri < roofs; ri++)
                    {
                        RoofPlacement wall = _roofWalls[wi];
                        RoofPlacement roof = _roofPieces[ri];
                        ShapePoint offset = new ShapePoint((roof.X - wall.X) * 22 * unit, (roof.Y - wall.Y) * 22 * unit, (roof.Z - wall.Z) * unit);
                        ShapeGeometry joint = _roofJoints.Get(wall.Wall, wall.Geometry, roof.Geometry, offset);
                        if (joint != null)
                        {
                            ShapeRayHit jhit;
                            if (SweepShapeBox(joint, wall.X, wall.Y, wall.Z, 0, 0, fromX, fromY, fromZ, toX, toY, toZ, radius, height, out jhit))
                            {
                                int inx, iny, inz;
                                WorldModelCollision.ToIsotropicNormal(jhit.NormalX, jhit.NormalY, jhit.NormalZ, out inx, out iny, out inz);
                                RecordHit(ref found, ref best, jhit.Fraction, inx, iny, inz, wall.Graphic, 0);
                            }
                        }
                    }
                }
            }

            if (walls > 1)
            {
                if (_courseJoints == null) { _courseJoints = new WallCourseJointCache(); }
                const int unit = ShapeGeometry.Unit;
                for (int li = 0; li < walls; li++)
                {
                    for (int ui = 0; ui < walls; ui++)
                    {
                        if (li == ui) { continue; }
                        RoofPlacement lower = _roofWalls[li];
                        RoofPlacement upper = _roofWalls[ui];
                        ShapePoint offset = new ShapePoint((upper.X - lower.X) * 22 * unit, (upper.Y - lower.Y) * 22 * unit, (upper.Z - lower.Z) * unit);
                        ShapeGeometry joint = _courseJoints.Get(lower.Wall, lower.Geometry, upper.Wall, upper.Geometry, offset);
                        if (joint != null)
                        {
                            ShapeRayHit jhit;
                            if (SweepShapeBox(joint, lower.X, lower.Y, lower.Z, 0, 0, fromX, fromY, fromZ, toX, toY, toZ, radius, height, out jhit))
                            {
                                int inx, iny, inz;
                                WorldModelCollision.ToIsotropicNormal(jhit.NormalX, jhit.NormalY, jhit.NormalZ, out inx, out iny, out inz);
                                RecordHit(ref found, ref best, jhit.Fraction, inx, iny, inz, lower.Graphic, 0);
                            }
                        }
                    }
                }
            }

            if (roofs != 0)
            {
                if (_gableFill == null)
                {
                    _gableFill = new GableFill();
                    _fillRead = ReadFill;
                }

                _fillTerrain = terrain;
                try
                {
                    for (int wi = 0; wi < walls + roofs; wi++)
                    {
                        RoofPlacement wall = wi < walls ? _roofWalls[wi] : _roofPieces[wi - walls];
                        if (!GableFill.Fillable(wall.Wall))
                        {
                            continue;
                        }

                        GableFillResult fill = _gableFill.Get(new FillPiece(wall.Graphic, wall.X, wall.Y, wall.Z), _fillRead);
                        if (fill != null)
                        {
                            ShapeRayHit fhit;
                            if (SweepShapeBox(fill.Geometry, wall.X, wall.Y, wall.Z, 0, 0, fromX, fromY, fromZ, toX, toY, toZ, radius, height, out fhit))
                            {
                                int inx, iny, inz;
                                WorldModelCollision.ToIsotropicNormal(fhit.NormalX, fhit.NormalY, fhit.NormalZ, out inx, out iny, out inz);
                                RecordHit(ref found, ref best, fhit.Fraction, inx, iny, inz, wall.Graphic, 0);
                            }
                        }
                    }
                }
                finally
                {
                    _fillTerrain = null;
                }
            }

            if (found)
            {
                hit = best;
            }

            return found;
        }
    }
}
