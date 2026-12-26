using System.Collections.Generic;
using System.IO;
using Server.Items;
using Server.Logging;

namespace Server.Commands;

// [Decorate loads Britannia on both facets. Older shards also saved the original
// interiors on top of the replacement towns. Run decoration.repairFacets for
// one boot through the next save to retire only matching immovable fixtures.
public static class FacetDecoration
{
    private static readonly ILogger _logger = LogFactory.GetLogger(typeof(FacetDecoration));

    public static void Initialize()
    {
        var repair = ServerConfiguration.GetSetting("decoration.repairFacets", false);
        if ((repair || ServerConfiguration.GetSetting("decoration.repairBlackthornCastle", false)) &&
            HasStatic(Map.Trammel, 1533, 1415, 0x51D, 20))
        {
            Retire(Map.Trammel, "Felucca", "blackthorn-castle.cfg");
        }

        if (!repair)
        {
            return;
        }

        if (Map.Trammel.GetAverageZ(5411, 859) == 45 && Map.Trammel.GetAverageZ(5385, 756) == 5 &&
            !HasStatic(Map.Trammel, 5411, 859, 0x788, 55))
        {
            Retire(Map.Trammel, "Felucca", "despise-stairs.cfg");
        }

        foreach (var map in new[] { Map.Felucca, Map.Trammel })
        {
            if (NewMagincia(map))
            {
                Retire(map, "Legacy", "magincia.cfg");
                Lower<LampPost3>(map, 3679, 2215, 30, 20, 0xB24);
                Lower<LampPost3>(map, 3679, 2208, 30, 20, 0xB24);
                Lower<LampPost3>(map, 3686, 2215, 30, 20, 0xB24);
            }

            if (HasStatic(map, 1501, 1521, 0xAC8, 40))
            {
                Lower<FillableLargeCrate>(map, 1501, 1521, 60, 40, 0xE3D);
            }

            if (map.GetAverageZ(1580, 1746) == 15)
            {
                Lower<Barrel>(map, 1580, 1746, 35, 30, 0xE77);
            }
        }
    }

    // The fountain occupies the old library. Check each facet independently.
    internal static bool NewMagincia(Map map) =>
        map.Tiles.GetLandTile(3704, 2211).ID == 0xAB && HasStatic(map, 3705, 2211, 0x110, 20);

    private static bool HasStatic(Map map, int x, int y, int graphic, int z)
    {
        foreach (var tile in map.Tiles.GetStaticTiles(x, y))
        {
            if (tile.ID == graphic && tile.Z == z)
            {
                return true;
            }
        }

        return false;
    }

    private static void Retire(Map map, string folder, string file)
    {
        var path = Path.Combine(Core.BaseDirectory, "Data", "Decoration", folder, file);
        if (!File.Exists(path))
        {
            _logger.Warning("Skipping decoration repair on {Map}. Missing {File}.", map, file);
            return;
        }

        var count = Archive(map, DecorationList.ReadAll(path));
        _logger.Information("Archived {Count} obsolete {File} decorations on {Map}.", count, file, map);
    }

    private static bool IsFixture(Item item) =>
        !item.Movable && !item.PlayerConstructed && !item.IsLockedDown && !item.IsSecure &&
        item.Parent == null && item.HeldBy == null;

    internal static void Lower<T>(Map map, int x, int y, int from, int to, int graphic) where T : Item
    {
        T candidate = null;
        foreach (var item in map.GetItemsAt(x, y))
        {
            if (item.Z == to)
            {
                return;
            }

            if (item.Z == from && item.GetType() == typeof(T) && IsFixture(item))
            {
                if (candidate != null || !MatchesGraphic(item, graphic))
                {
                    return;
                }

                candidate = (T)item;
            }
        }

        if (candidate != null)
        {
            candidate.Z = to;
            _logger.Information("Lowered {Item} on {Map} from {OldZ} to {Z}.", candidate, map, from, to);
        }
    }

    private static bool MatchesGraphic(Item item, int graphic)
    {
        if (item is BaseDoor { Open: true } door)
        {
            return door.ClosedId == graphic;
        }

        if (item is BaseAddon addon)
        {
            // [Decorate assigns the graphic to the origin component, not the invisible root.
            foreach (var piece in addon.Components)
            {
                if (piece.Offset == Point3D.Zero && piece.ItemID == graphic)
                {
                    return true;
                }
            }
            return false;
        }

        return item.ItemID == graphic ||
            item is BaseLight light && (light.LitItemID == graphic || light.UnlitItemID == graphic);
    }

    internal static int Archive(Map map, List<DecorationList> lists)
    {
        var matches = new HashSet<Item>();
        foreach (var list in lists)
        {
            foreach (var entry in list.Entries)
            {
                var location = entry.Location;
                // Open doors can be one square away from their configured hinge.
                foreach (var item in map.GetItemsInRange(location, 1))
                {
                    if (item.GetType() != list.ItemType || !IsFixture(item))
                    {
                        continue;
                    }

                    var origin = item.Location;
                    if (item is BaseDoor { Open: true } door)
                    {
                        origin = new Point3D(door.X - door.Offset.X, door.Y - door.Offset.Y, door.Z - door.Offset.Z);
                    }

                    if (origin == location && MatchesGraphic(item, list.ItemID))
                    {
                        matches.Add(item);
                    }
                }
            }
        }

        // Leave the original coordinates, serials and all container contents recoverable.
        foreach (var item in matches)
        {
            item.MoveToWorld(item.Location, Map.Internal);
        }

        return matches.Count;
    }
}
