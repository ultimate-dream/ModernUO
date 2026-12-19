// Canonical subtile walk collision helper unifying 3D world/prop models with shapes.jsonl fallback.
// Pure C# 7.3 with zero external dependencies (shared by ClassicUO, ServUO and ModernUO).
using System;
using Uohd.World;

namespace Uohd.WorldModels
{
    public static class SubTileCollision
    {
        public static bool HasFineFootprint(int graphic, int calcHeight, bool isWet)
        {
            CompiledWorldModel model;
            if (WorldModelCollision.TryGetModel(graphic, out model))
            {
                if (model.HasWalkVolume)
                {
                    return true;
                }

                if (isWet || calcHeight == 0)
                {
                    return false;
                }
            }

            return Shapes.HasFootprint(graphic);
        }

        public static int Floor(bool isSurface, bool isImpassable, int itemZ, int height, int reach, int floorZ)
        {
            int top = itemZ + height;
            return isSurface && !isImpassable && top <= reach && top > floorZ ? top : floorZ;
        }

        public static int ItemWalkOverlap(
            int graphic,
            int itemZ,
            int calcHeight,
            sbyte itemSubX,
            sbyte itemSubY,
            int walkerZ,
            int floorZ,
            int relSubX,
            int relSubY,
            int radius,
            bool ownTile)
        {
            int sx = relSubX - itemSubX;
            int sy = relSubY - itemSubY;

            CompiledWorldModel model;
            if (WorldModelCollision.TryGetModel(graphic, out model) && model.HasWalkVolume)
            {
                int bodyMinZ64 = (walkerZ - itemZ) * WorldModelPack.Scale;
                int bodyMaxZ64 = (walkerZ + Shapes.PersonHeight - itemZ) * WorldModelPack.Scale;
                int floorZ64 = floorZ == int.MinValue ? int.MinValue : (floorZ - itemZ) * WorldModelPack.Scale;
                return model.OverlapWalkBody(sx, sy, radius, bodyMinZ64, bodyMaxZ64, floorZ64);
            }

            if (!Shapes.OverlapsBody(itemZ, itemZ + calcHeight, walkerZ, floorZ))
            {
                return 0;
            }

            return Shapes.ItemOverlap(graphic, sx, sy, radius, ownTile);
        }

        private static readonly Func<Func<int, int, int, int, bool, int>, int, int, int, int, bool, int> _delegateAdapter = InvokeDelegate;

        private static int InvokeDelegate(Func<int, int, int, int, bool, int> callback, int tx, int ty, int sx, int sy, bool own)
        {
            return callback(tx, ty, sx, sy, own);
        }

        public static int SumOverReach(
            int tileX,
            int tileY,
            int subX,
            int subY,
            int radius,
            Func<int, int, int, int, bool, int> tileOverlap)
        {
            return SumOverReach(tileX, tileY, subX, subY, radius, tileOverlap, _delegateAdapter);
        }

        public static int SumOverReach<TState>(
            int tileX,
            int tileY,
            int subX,
            int subY,
            int radius,
            TState state,
            Func<TState, int, int, int, int, bool, int> tileOverlap)
        {
            int loX, hiX, loY, hiY;
            Shapes.Reach(subX, radius, out loX, out hiX);
            Shapes.Reach(subY, radius, out loY, out hiY);

            int extra = WorldModelCollision.Loaded ? WorldModelCollision.WalkOverhangTiles : 1;
            if (extra > 0)
            {
                loX -= extra;
                hiX += extra;
                loY -= extra;
                hiY += extra;
            }

            int sum = 0;
            for (int oy = loY; oy <= hiY; oy++)
            {
                for (int ox = loX; ox <= hiX; ox++)
                {
                    sum += tileOverlap(
                        state,
                        tileX + ox,
                        tileY + oy,
                        subX - ox * Shapes.Cells,
                        subY - oy * Shapes.Cells,
                        ox == 0 && oy == 0);
                }
            }

            return sum;
        }
    }
}
