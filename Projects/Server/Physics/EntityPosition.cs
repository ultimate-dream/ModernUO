// Server-side entry point for tile-based interactions. Map sectors and the
// movement protocol keep the original Location. Only resolve at query time.
using System;

namespace Server
{
    public static class EntityPosition
    {
        public static Func<IEntity, Point3D> Project { get; set; }
        public static Func<Map, Rectangle2D, Rectangle2D> ExpandBounds { get; set; }

        // Map sectors index the stored deck tiles. Include those tiles when
        // gathering candidates, then test the original bounds in world space.
        public static Rectangle2D SearchBounds(Map map, Rectangle2D bounds) =>
            Project == null || ExpandBounds == null ? bounds : ExpandBounds(map, bounds);

        public static Point3D InteractionLocation(this IEntity entity) =>
            Project == null ? entity.Location : Project(entity);

        public static Point3D InteractionLocation(this Item item) =>
            Project == null ? item.GetWorldLocation() : Project(item);

        public static bool Within(IEntity source, int x, int y, int range)
        {
            var p = source.InteractionLocation();
            return x >= p.X - range && x <= p.X + range && y >= p.Y - range && y <= p.Y + range;
        }

        public static bool Within(IEntity source, IPoint2D target, int range)
        {
            if (Project != null && target is IEntity entity)
            {
                var p = entity.InteractionLocation();
                return Within(source, p.X, p.Y, range);
            }
            return Within(source, target.X, target.Y, range);
        }
    }
}
