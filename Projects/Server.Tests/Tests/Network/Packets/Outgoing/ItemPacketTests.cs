using System;
using Server.Network;
using Xunit;

namespace Server.Tests.Network;

[Collection("Sequential Server Tests")]
public class ItemPacketTests : IDisposable
{
    private const int TestItemId = 1;

    // TileData is global, so each test restores it.
    private readonly ItemData _originalItemData;

    public ItemPacketTests()
    {
        _originalItemData = TileData.ItemTable[TestItemId];
        TileData.ItemTable[TestItemId] = new ItemData("Test Item Data", TileFlag.Generic, 1, 1, 1, 1, 1, 1);
    }

    public void Dispose() => TileData.ItemTable[TestItemId] = _originalItemData;

    [Fact]
    public void TestWorldItemPacket()
    {
        var serial = (Serial)0x1024;

        var item = new Item(serial)
        {
            ItemID = TestItemId,
            Hue = 0x1024,
            Amount = 10,
            Location = new Point3D(1000, 100, -10),
            Direction = Direction.Left
        };

        PacketAssert.Sends(new WorldItem(item), ns => ns.SendWorldItem(item));
    }

    [Fact]
    public void TestWorldItemSAPacket()
    {
        var serial = (Serial)0x1024;

        var item = new Item(serial)
        {
            ItemID = TestItemId,
            Hue = 0x1024,
            Amount = 10,
            Location = new Point3D(1000, 100, -10)
        };

        PacketAssert.Sends(new WorldItemSA(item), ns => ns.SendWorldItem(item), ProtocolChanges.StygianAbyss);
    }

    [Fact]
    public void TestWorldItemHSPacket()
    {
        var serial = (Serial)0x1024;

        var item = new Item(serial)
        {
            ItemID = TestItemId,
            Hue = 0x1024,
            Amount = 10,
            Location = new Point3D(1000, 100, -10)
        };

        item.SetFineLocation(item.Location, -4, 7);

        PacketAssert.SendsExtended(
            _ => new WorldItemHS(item),
            ns => ns.SendWorldItem(item),
            [0xFC, 7, 0, 0, 0xFF],
            ProtocolChanges.StygianAbyss | ProtocolChanges.HighSeas
        );
    }

    [Theory]
    [InlineData(false, true, 24)]
    [InlineData(true, false, 26)]
    [InlineData(true, true, 31)]
    public void CachedWorldRecordReturnsLogicalLength(bool highSeas, bool extended, int length)
    {
        var item = new Item((Serial)0x40000321) { ItemID = 1 };
        item.SetFineLocation(new Point3D(12, 34, -8), -9, 10);
        var bytes = new byte[64];
        bytes[length] = 0xCD;
        Assert.Equal(length, OutgoingEntityPackets.CreateWorldEntity(bytes, item, highSeas, extended));
        var first = bytes.AsSpan().ToArray();
        item.Hue = 33;
        Assert.Equal(length, OutgoingEntityPackets.CreateWorldEntity(bytes, item, highSeas, extended));
        Assert.Equal(first, bytes);
        Assert.Equal(0xCD, bytes[length]);
        Assert.Equal(0xF3, bytes[0]);
        if (length == 31)
        {
            AssertThat.Equal(bytes.AsSpan(26, 5), [0xF7, 10, 0, 0, 0xFF]);
        }
    }
}
