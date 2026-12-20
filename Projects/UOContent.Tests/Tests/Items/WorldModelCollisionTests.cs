using System;
using System.IO;
using Server;
using Server.Physics;
using Server.Tests.Terrain;
using Uohd.Physics;
using Uohd.World;
using Uohd.WorldModels;
using Xunit;
using Walk = Server.Movement.Movement;

namespace UOContent.Tests.Items;

[Collection("Sequential Pathfinding Tests")]
public class WorldModelCollisionTests
{
    private const ushort Graphic = 0x0001;
    private const int X = 1500, Y = 1600, Z = 40;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrCorruptPackIsOnlyRetriedAfterDirectoryChanges(bool corrupt)
    {
        const string variable = "UOHD_WORLD_MODELS_DIRECTORY";
        var previous = Environment.GetEnvironmentVariable(variable);
        var directory = Directory.CreateDirectory(Path.Combine(Core.BaseDirectory, Path.GetRandomFileName()));
        var path = Path.Combine(directory.FullName, "models.bin");
        try
        {
            if (corrupt)
            {
                File.WriteAllBytes(path, [0]);
            }

            Environment.SetEnvironmentVariable(variable, directory.FullName);
            var terrain = new MapSphereTerrain(Map.Maps[1]);
            Assert.False(WorldModelCollision.Loaded);

            // An empty but valid UOWM v1 pack becomes visible only on a new search.
            var header = new byte[32];
            "UOWM"u8.CopyTo(header);
            header[4] = 1;
            File.WriteAllBytes(path, header);
            Walk.EnsureFootprints();
            Assert.False(WorldModelCollision.Loaded);

            Environment.SetEnvironmentVariable(variable, Path.Combine(directory.FullName, "other"));
            Walk.EnsureFootprints();
            Environment.SetEnvironmentVariable(variable, directory.FullName);
            terrain.GetProjectileStatics(X, Y, new SphereStatic[1]);
            Assert.Equal(path, WorldModelCollision.LoadedPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            WorldModelCollision.Clear();
            Walk.EnsureFootprints();
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public void FineTargetAllowsPassageUnderLintelUntilHeadReachesIt() =>
        WithModel(Box(9, 0, 18, 13, 22, 22), item =>
        {
            Assert.False(Shapes.HasFootprint(Graphic));
            Assert.True(Walk.ItemBlocks(Graphic, X, Y));
            Walk.SetFineTarget(X, Y);
            Assert.False(Walk.ItemBlocks(Graphic, X, Y));
            Assert.True(Walk.ItemBlocks(Graphic, X + 1, Y));

            Assert.Equal(0, Walk.FootprintOverlap(item.Map, X, Y, Z, 0, 0, Shapes.BodyRadius));
            Assert.True(Walk.CanSweepFine(item.Map, item.Location, -10, 0, 20, 0, Shapes.BodyRadius));
            var raised = new Point3D(X, Y, Z + 3);
            Assert.True(Walk.FootprintOverlap(item.Map, X, Y, raised.Z, 0, 0, Shapes.BodyRadius) > 0);
            Assert.False(Walk.CanSweepFine(item.Map, raised, -10, 0, 20, 0, Shapes.BodyRadius));
        });

    [Fact]
    public void SweepStopsAtOffsetPropEvenWhenBothEndpointsAreClear() =>
        WithModel(Box(9, 9, 0, 13, 13, 12), item =>
        {
            item.SetFineLocation(item.Location, 6, -6);
            int Overlap(int sx, int sy) => Walk.FootprintOverlap(item.Map, X, Y, Z, sx, sy, 1);

            Assert.Equal(0, Overlap(0, -6));
            Assert.True(Overlap(6, -6) > 0);
            Assert.Equal(0, Overlap(10, -6));
            Assert.False(Walk.CanSweepFine(item.Map, item.Location, 0, -6, 10, 0, 1));
            Assert.True(Walk.CanSweepFine(item.Map, item.Location, 0, 0, 10, 0, 1));
        });

    [Fact]
    public void OverhangingStaticBlocksWalkerOnAdjacentTileButHiddenItemDoesNot() =>
        WithModel(Box(22, 9, 0, 27, 13, 12), item =>
        {
            item.Visible = false;
            Assert.Equal(0, Walk.FootprintOverlap(item.Map, X + 1, Y, Z, -8, 0, 1));
            using var scope = TestTerrain.Scope();
            TestTerrain.AddStatic(X, Y, Graphic, Z);
            Assert.True(Walk.FootprintOverlap(item.Map, X + 1, Y, Z, -8, 0, 1) > 0);
            Assert.Equal(0, Walk.FootprintOverlap(item.Map, X + 1, Y, Z, 0, 0, 1));
        });

    [Fact]
    public void FireworkBouncesAtOffsetPropAndMissesAlongTileCenter() =>
        WithModel(Box(9, 9, 0, 13, 13, 12), item =>
        {
            item.SetFineLocation(item.Location, 6, -6);
            var terrain = new MapSphereTerrain(item.Map);
            var shot = new BodyState
            {
                Shape = BodyShape.Firework,
                X = SpherePhysics.FromTile(X, -10),
                Y = SpherePhysics.FromTile(Y, 0),
                Z = SpherePhysics.ZToQ(Z + 5),
                VX = 20 * SpherePhysics.FineUnit,
                VZ = SpherePhysics.Gravity
            };
            var miss = shot;
            Assert.False(SpherePhysics.StepFirework(ref miss, terrain));

            shot.Y = SpherePhysics.FromTile(Y, -6);
            Assert.True(SpherePhysics.StepFirework(ref shot, terrain));
            Assert.True(shot.VX < 0);
            // West face at +4, with two fine units of clearance for the firework.
            Assert.InRange(shot.X, SpherePhysics.FromTile(X, 2) - 1, SpherePhysics.FromTile(X, 2));
        });

    [Fact]
    public void WetImpassableModelBlocksDryWalkersButAllowsSwimming() =>
        WithModel(Box(6, 6, 0, 16, 16, 12), item =>
        {
            TileData.ItemTable[Graphic] = new ItemData("wet-prop", TileFlag.Impassable | TileFlag.Wet, 255, 0, 0, 0, 0, 12);
            Assert.True(Walk.FootprintOverlap(item.Map, X, Y, Z, 0, 0, 1, swimming: false) > 0);
            Assert.Equal(0, Walk.FootprintOverlap(item.Map, X, Y, Z, 0, 0, 1, swimming: true));
        });

    [Fact]
    public void WarmedFootprintOverlapDoesNotAllocate() =>
        WithModel(Box(9, 9, 0, 13, 13, 12), item =>
        {
            _ = Walk.FootprintOverlap(item.Map, X, Y, Z, 0, 0, 1);
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                _ = Walk.FootprintOverlap(item.Map, X, Y, Z, 0, 0, 1);
            }

            Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        });

    [Fact]
    public void TileInteriorPropShiftedAcrossSeamBlocksAdjacentTile() =>
        WithModel(Box(6, 8, 0, 18, 14, 12), item =>
        {
            item.SetFineLocation(item.Location, 10, 0);
            Assert.True(Walk.FootprintOverlap(item.Map, X + 1, Y, Z, -9, 0, 0) > 0);
            Assert.Equal(0, Walk.FootprintOverlap(item.Map, X + 1, Y, Z, 0, 0, 0));
        });

    [Fact]
    public void SaveMigrationSkipsRetiredPhysicsTypesAndLoadsBarrel()
    {
        var saveDir = Directory.CreateDirectory(Path.Combine(Core.BaseDirectory, Path.GetRandomFileName()));
        var itemsDir = Directory.CreateDirectory(Path.Combine(saveDir.FullName, "Items"));
        var idxPath = Path.Combine(itemsDir.FullName, "Items.idx");
        var previousShift = World.LoadTimeShift;
        var persistence = new GenericEntityPersistence<Item>("Items", 1, 0x40000000u, 0x7FFFFFFFu);
        try
        {
            using (var fs = File.Create(idxPath))
            using (var bw = new BinaryWriter(fs))
            {
                var nowTicks = DateTime.UtcNow.Ticks;
                bw.Write(5); // index version
                bw.Write(nowTicks); // anchor timestamp
                string[] types =
                [
                    "Server.Items.Sphere",
                    "Server.Items.Cube",
                    "Server.Items.PhysicsBarrel",
                    "Server.Items.Barrel"
                ];
                bw.Write(types.Length);
                foreach (var t in types)
                {
                    bw.Write(t);
                }

                bw.Write(types.Length);
                for (ushort i = 0; i < types.Length; i++)
                {
                    bw.Write(i);
                    bw.Write(0x40000001u + i);
                    bw.Write(nowTicks);
                    bw.Write(0L);
                    bw.Write(0);
                }
            }

            persistence.DeserializeIndexes(saveDir.FullName, null);
            Assert.Single(persistence.EntitiesBySerial);
            Assert.True(persistence.EntitiesBySerial.TryGetValue((Serial)0x40000004u, out var loaded));
            Assert.Equal("Server.Items.Barrel", loaded.GetType().FullName);
        }
        finally
        {
            World.LoadTimeShift = previousShift;
            foreach (var entity in persistence.EntitiesBySerial.Values)
            {
                entity.Delete();
            }

            File.Delete(idxPath);
            itemsDir.Delete();
            saveDir.Delete();
        }
    }

    private static void WithModel(RawModelSpec model, Action<Item> check)
    {
        Walk.EnsureFootprints();
        var previousPack = WorldModelCollision.LoadedPath;
        var original = TileData.ItemTable[Graphic];
        var item = new Item(Graphic) { Movable = false };
        try
        {
            WorldModelCollision.Load(WorldModelData.FromModels([model]));
            TileData.ItemTable[Graphic] = new ItemData("prop", TileFlag.Impassable, 255, 0, 0, 0, 0, 22);
            item.MoveToWorld(new Point3D(X, Y, Z), Map.Maps[1]);
            check(item);
        }
        finally
        {
            Walk.ClearFineTarget();
            item.Delete();
            TileData.ItemTable[Graphic] = original;
            Shapes.Load(Path.Combine(Core.BaseDirectory, "Data", "shapes.jsonl"));
            WorldModelCollision.Clear();
            if (previousPack != null)
            {
                WorldModelCollision.Load(previousPack);
            }
        }
    }

    private static RawModelSpec Box(int x0, int y0, int z0, int x1, int y1, int z1) => new(
        Graphic, 0,
        [
            new(x0, y0, z0, 0, 0), new(x1, y0, z0, 0, 0), new(x1, y1, z0, 0, 0), new(x0, y1, z0, 0, 0),
            new(x0, y0, z1, 0, 0), new(x1, y0, z1, 0, 0), new(x1, y1, z1, 0, 0), new(x0, y1, z1, 0, 0)
        ],
        [
            0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
            2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7
        ]
    );

    // Report a matching payload length without allocating an oversized table.
    private sealed class OversizedPack(byte[] header) : MemoryStream(header)
    {
        public override long Length => WorldModelPack.HeaderSize + (1L << 31) * WorldModelPack.GraphicRecordSize;
    }

    [Fact]
    public void OversizedGraphicCountIsInvalidData()
    {
        var header = new byte[WorldModelPack.HeaderSize];
        "UOWM"u8.CopyTo(header);
        header[4] = 1;
        header[11] = 0x80;
        using var pack = new OversizedPack(header);
        Assert.Throws<InvalidDataException>(() => WorldModelData.Load(pack));
    }

    [Fact]
    public void ExplicitClearAllowsReloadAtSamePath()
    {
        const string variable = "UOHD_WORLD_MODELS_DIRECTORY";
        var previous = Environment.GetEnvironmentVariable(variable);
        var directory = Directory.CreateDirectory(Path.Combine(Core.BaseDirectory, Path.GetRandomFileName()));
        var path = Path.Combine(directory.FullName, "models.bin");
        try
        {
            Environment.SetEnvironmentVariable(variable, directory.FullName);
            var header = new byte[32];
            "UOWM"u8.CopyTo(header);
            header[4] = 1;
            File.WriteAllBytes(path, header);
            Walk.EnsureFootprints();
            Assert.Equal(path, WorldModelCollision.LoadedPath);
            WorldModelCollision.Clear();
            Walk.EnsureFootprints();
            Assert.Equal(path, WorldModelCollision.LoadedPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            WorldModelCollision.Clear();
            Walk.EnsureFootprints();
            File.Delete(path);
            directory.Delete();
        }
    }
}
