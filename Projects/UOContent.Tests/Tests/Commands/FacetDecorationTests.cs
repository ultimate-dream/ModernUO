using System.IO;
using System.Linq;
using Server.Commands;
using Server.Items;
using Xunit;

namespace Server.Tests;

[Collection("Sequential UOContent Tests")]
public class FacetDecorationTests
{
    private static string FilePath(string facet, string file) =>
        Path.Combine(Core.BaseDirectory, "Data", "Decoration", facet, file);

    [Fact]
    public void OriginalCastleIsOnlyGeneratedOnFelucca()
    {
        var original = DecorationList.ReadAll(FilePath("Felucca", "blackthorn-castle.cfg"));
        var shared = DecorationList.ReadAll(FilePath("Britannia", "britain.cfg"));
        Assert.Equal(277, original.Sum(list => list.Entries.Count));
        Assert.DoesNotContain(shared.SelectMany(list => list.Entries), entry =>
            entry.Location is { X: >= 1512 and <= 1540, Y: >= 1412 and <= 1454 });
    }

    [Fact]
    public void MaginciaUsesSeparateInteriorsAndKeepsPublicFixtures()
    {
        var shared = DecorationList.ReadAll(FilePath("Britannia", "magincia.cfg"));
        var original = DecorationList.ReadAll(FilePath("Legacy", "magincia.cfg"));
        Assert.Equal(819, shared.Concat(original).Sum(list => list.Entries.Count));
        Assert.Contains(shared, list => list.ItemType == typeof(LampPost3));
        Assert.Contains(shared, list => list.ItemType == typeof(AnkhWest));
        Assert.DoesNotContain(shared, list => list.ItemType == typeof(LibraryBookcase));
        using var world = new MobileTestHarness();
        foreach (var map in new[] { Map.Felucca, Map.Trammel })
        {
            var bookcase = world.TrackItem(new LibraryBookcase { Movable = false });
            bookcase.MoveToWorld(new Point3D(3702, 2208, 40), map);
            Assert.Equal(1, FacetDecoration.Archive(map, original));
            Assert.Same(Map.Internal, bookcase.Map);
        }
    }

    [Fact]
    public void LoweringSkipsAnOccupiedDestinationAndLeavesOtherFacetAlone()
    {
        using var world = new MobileTestHarness();
        var lamp = world.TrackItem(new LampPost3());
        var other = world.TrackItem(new LampPost3());
        var blocker = world.TrackItem(new Static(0x51D));
        lamp.MoveToWorld(new Point3D(3679, 2215, 30), Map.Felucca);
        other.MoveToWorld(lamp.Location, Map.Trammel);
        blocker.MoveToWorld(new Point3D(3679, 2215, 20), Map.Felucca);
        FacetDecoration.Lower<LampPost3>(Map.Felucca, 3679, 2215, 30, 20, 0xB24);
        Assert.Equal(30, lamp.Z);
        blocker.Delete();
        FacetDecoration.Lower<LampPost3>(Map.Felucca, 3679, 2215, 30, 20, 0xB24);
        Assert.Equal(20, lamp.Z);
        Assert.Equal(30, other.Z);
    }

    [Fact]
    public void MatchesOpenDoorsAndUnlitLampsAtTheirOriginalPlacements()
    {
        using var world = new MobileTestHarness();
        var original = DecorationList.ReadAll(FilePath("Felucca", "blackthorn-castle.cfg"));
        var door = world.TrackItem(new MetalDoor(DoorFacing.WestCW));
        door.MoveToWorld(new Point3D(1516, 1431, 15), Map.Trammel);
        door.Open = true;
        var lamp = world.TrackItem(new CandelabraStand { Movable = false });
        lamp.MoveToWorld(new Point3D(1533, 1432, 15), Map.Trammel);
        var newDoor = world.TrackItem(new MetalDoor(DoorFacing.WestCW));
        newDoor.MoveToWorld(new Point3D(1516, 1431, 0), Map.Trammel);

        Assert.Equal(2, FacetDecoration.Archive(Map.Trammel, original));
        Assert.Same(Map.Internal, door.Map);
        Assert.Same(Map.Internal, lamp.Map);
        Assert.Same(Map.Trammel, newDoor.Map);
    }

    [Fact]
    public void RepairPreservesContentsAndIgnoresOtherItemsAndFacets()
    {
        using var world = new MobileTestHarness();
        var original = DecorationList.ReadAll(FilePath("Felucca", "blackthorn-castle.cfg"));
        var p = new Point3D(1530, 1413, 15);
        Drawer Place(Map map, Point3D position)
        {
            var drawer = world.TrackItem(new Drawer { ItemID = 0xA34, Movable = false });
            drawer.MoveToWorld(position, map);
            return drawer;
        }

        var old = Place(Map.Trammel, p);
        var gold = world.TrackItem(new Gold(2));
        old.DropItem(gold);
        var other = Place(Map.Felucca, p);
        var moved = Place(Map.Trammel, new Point3D(p.X, p.Y, 20));
        var player = Place(Map.Trammel, p);
        player.Movable = true;
        var custom = Place(Map.Trammel, p);
        custom.ItemID = 0xA35;
        var unrelated = world.TrackItem(new Static(0xA34));
        unrelated.MoveToWorld(p, Map.Trammel);

        Assert.Equal(1, FacetDecoration.Archive(Map.Trammel, original));
        Assert.Equal(0, FacetDecoration.Archive(Map.Trammel, original));
        Assert.Same(Map.Internal, old.Map);
        Assert.Equal(p, old.Location);
        Assert.Same(old, gold.Parent);
        Assert.Same(Map.Felucca, other.Map);
        Assert.Same(Map.Trammel, moved.Map);
        Assert.Same(Map.Trammel, player.Map);
        Assert.Same(Map.Trammel, custom.Map);
        Assert.Same(Map.Trammel, unrelated.Map);
    }
}
