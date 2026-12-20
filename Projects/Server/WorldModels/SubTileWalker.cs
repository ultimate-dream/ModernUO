using Uohd.World;

namespace Uohd.WorldModels
{
    public static class SubTileWalker
    {
        // This is the tile solver's exemption check. True leaves all normal
        // surface/clearance rules in force, even for a passable surface.
        public static bool ItemBlocks<TFootprints>(ref TFootprints footprints, in TileItemSample item,
            in FineTarget target, int x, int y) where TFootprints : struct, IFootprintSource
        {
            if (!target.Valid || target.X != x || target.Y != y || !item.IsImpassable ||
                item.Kind == TileItemKind.Mobile || item.IsIgnored)
            {
                return true;
            }

            CompiledWorldModel model;
            bool hasModel = footprints.TryGetModel(item.Graphic, out model);
            uint[] rows = hasModel && model.HasWalkVolume ? null : footprints.GetCollisionRows(item.Graphic);
            return !SubTileCollision.HasFineFootprint(hasModel, model, rows, item.CalcHeight, item.IsWet);
        }

        private static bool Eligible(in TileItemSample item)
        {
            return !item.IsIgnored && item.Kind != TileItemKind.Mobile &&
                (item.Kind != TileItemKind.Item || item.IsVisible);
        }

        private struct FloorVisitor : ITileVisitor
        {
            public int Reach, FloorZ;

            public bool Visit(in TileItemSample sample)
            {
                if (Eligible(sample))
                {
                    FloorZ = SubTileCollision.Floor(sample.IsSurface, sample.IsImpassable,
                        sample.BaseZ, sample.RawHeight, Reach, FloorZ);
                }
                return true;
            }
        }

        private struct BlockerVisitor<TFootprints> : ITileVisitor where TFootprints : struct, IFootprintSource
        {
            public TFootprints Footprints;
            public FineBody Body;
            public int FloorZ, RelativeX, RelativeY, Overlap;
            public bool Own;

            public bool Visit(in TileItemSample sample)
            {
                if (!sample.IsImpassable || (Body.Swimming && sample.IsWet) || !Eligible(sample)) { return true; }

                CompiledWorldModel model;
                bool hasModel = Footprints.TryGetModel(sample.Graphic, out model);
                uint[] rows = hasModel && model.HasWalkVolume ? null : Footprints.GetCollisionRows(sample.Graphic);
                bool dynamicItem = sample.Kind == TileItemKind.Item;
                Overlap += SubTileCollision.ItemWalkOverlap(hasModel, model, rows, sample.BaseZ, sample.CalcHeight,
                    dynamicItem ? sample.SubX : (sbyte)0, dynamicItem ? sample.SubY : (sbyte)0,
                    Body.Z, FloorZ, RelativeX, RelativeY, Body.Radius, Own);
                return true;
            }
        }

        public static int TileOverlap<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in FineBody body, int x, int y, int relativeX, int relativeY, bool ownTile)
            where TSource : struct, IColumnSource
            where TFootprints : struct, IFootprintSource
        {
            TileColumn column;
            if (!source.TryGetColumn(x, y, out column) || !column.IsAvailable) { return 0; }
            var floor = new FloorVisitor { Reach = Shapes.FloorReach(body.Z), FloorZ = int.MinValue };
            source.Visit(column, ColumnPass.CollisionFloor, ref floor);
            var blockers = new BlockerVisitor<TFootprints>
            {
                Footprints = footprints, Body = body, FloorZ = floor.FloorZ,
                RelativeX = relativeX, RelativeY = relativeY, Own = ownTile
            };
            source.Visit(column, ColumnPass.CollisionBlockers, ref blockers);
            footprints = blockers.Footprints;
            return blockers.Overlap;
        }

        // One stack-local context for the entire sweep. The constrained calls keep
        // source updates across samples without capturing ref parameters in a closure.
        private struct Walker<TSource, TFootprints> : Shapes.ISweepOverlap, SubTileCollision.ITileOverlap
            where TSource : struct, IColumnSource
            where TFootprints : struct, IFootprintSource
        {
            public TSource Source;
            public TFootprints Footprints;
            public FineBody Body;

            public int At(int x, int y, int sx, int sy)
            {
                int extra = Footprints.ModelsLoaded ? Footprints.WalkOverhangTiles : 1;
                return SubTileCollision.SumOverReach(x, y, sx, sy, Body.Radius, extra, ref this);
            }

            public int At(int x, int y, int sx, int sy, bool own)
            {
                return TileOverlap(ref Source, ref Footprints, Body, x, y, sx, sy, own);
            }
        }

        public static int FootprintOverlap<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in FineBody body)
            where TSource : struct, IColumnSource
            where TFootprints : struct, IFootprintSource
        {
            var walker = new Walker<TSource, TFootprints> { Source = source, Footprints = footprints, Body = body };
            int result = walker.At(body.TileX, body.TileY, body.SubX, body.SubY);
            source = walker.Source;
            footprints = walker.Footprints;
            return result;
        }

        public static bool CanSweepFine<TSource, TFootprints>(ref TSource source, ref TFootprints footprints,
            in FineBody body, int dx, int dy)
            where TSource : struct, IColumnSource
            where TFootprints : struct, IFootprintSource
        {
            var walker = new Walker<TSource, TFootprints> { Source = source, Footprints = footprints, Body = body };
            bool result = Shapes.CanSweep(body.TileX, body.TileY, body.SubX, body.SubY, dx, dy, ref walker);
            source = walker.Source;
            footprints = walker.Footprints;
            return result;
        }
    }
}
