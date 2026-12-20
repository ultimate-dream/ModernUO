using System.Buffers;
using System.Buffers.Binary;
using Server;
using Server.Network;
using Server.Tests;
using Server.Tests.Network;
using Xunit;

namespace UOContent.Tests.Network;

[Collection("Sequential UOContent Tests")]
public class ClassicWireIntegrationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void BatchWritesEveryRecordAfterItsPredecessor(int estimate)
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        state.ProtocolChanges = ProtocolChanges.HighSeas;
        IEntity[] entities =
        [
            new Item((Serial)0x40000001) { ItemID = 7 },
            new Item((Serial)0x40000002) { ItemID = 11 },
            new Item((Serial)0x40000003) { ItemID = 23 }
        ];
        state.SendBatchEntities(entities, estimate);
        var bytes = state.SendBuffer.GetReadSpan();
        Assert.Equal(83, bytes.Length);
        AssertThat.Equal(bytes[..5], [0xF7, 0, 83, 0, 3]);
        for (int i = 0; i < entities.Length; ++i)
        {
            var record = bytes.Slice(5 + 26 * i, 26);
            Assert.Equal(0xF3, record[0]);
            Assert.Equal(entities[i].Serial.Value, BinaryPrimitives.ReadUInt32BigEndian(record[4..]));
        }
    }

    [Fact]
    public void DropUsesPayloadCursorAndOnlyGridFramesCarrySubpositions()
    {
        var legacy = new SpanReader([0xAA, 0x40, 0, 0, 1, 0xFF, 0xFF, 0, 3, 0xFE, 0x41, 2, 3, 4]);
        legacy.ReadByte();
        Assert.True(ClassicPacketAdapter.ReadDrop(legacy, false, out var drop));
        Assert.Equal(0x41020304u, drop.Destination);
        Assert.Equal(-2, drop.Z);
        Assert.Equal(-1, (short)drop.X);
        Assert.Equal(0, drop.SubX);
        Assert.False(ClassicPacketAdapter.ReadDrop(legacy, true, out _));

        var grid = new SpanReader([0x40, 0, 0, 1, 0, 2, 0, 3, 0, 9, 0x41, 2, 3, 4, 0xF5, 10]);
        Assert.True(ClassicPacketAdapter.ReadDrop(grid, true, out var fine));
        Assert.Equal(drop.Destination, fine.Destination);
        Assert.Equal(9, fine.Grid);
        Assert.Equal(-11, fine.SubX);
        Assert.Equal(10, fine.SubY);
    }

    [Fact]
    public void MovementPayloadsUseExactLengths()
    {
        Assert.True(ClassicPacketAdapter.ReadMove(new SpanReader([0x82, 8, 1, 2, 3, 4, 6, 5]), out var move));
        Assert.Equal(0x01020304u, move.FastWalkKey);
        Assert.Equal(0x82, move.Direction);
        Assert.Equal(5, move.Facing);
        Assert.False(ClassicPacketAdapter.ReadMove(new SpanReader([2, 8, 1, 2, 3, 4, 6]), out _));
        Assert.True(ClassicPacketAdapter.ReadResync(new SpanReader([0, 0])));
        Assert.False(ClassicPacketAdapter.ReadResync(new SpanReader([0, 0, 0])));
    }

    [Fact]
    public void BatchSplitsAt2520AndCapsStackAllocation()
    {
        using (var state = PacketTestUtilities.CreateTestNetState())
        {
            state.Account = new MockAccount();
            state.ProtocolChanges = ProtocolChanges.HighSeas;
            IEntity[] exact = new IEntity[EntityPackets.MaxRecordsPerBundle];
            for (int i = 0; i < exact.Length; i++)
            {
                exact[i] = new Item((Serial)(0x40000001u + (uint)i)) { ItemID = 7 };
            }
            state.SendBatchEntities(exact);
            var exactBytes = state.SendBuffer.GetReadSpan();
            Assert.Equal(65525, exactBytes.Length);
            AssertThat.Equal(exactBytes[..5], [0xF7, 0xFF, 0xF5, 0x09, 0xD8]);
        }

        using (var state = PacketTestUtilities.CreateTestNetState())
        {
            state.Account = new MockAccount();
            state.ProtocolChanges = ProtocolChanges.HighSeas;
            IEntity[] overflow = new IEntity[EntityPackets.MaxRecordsPerBundle + 1];
            for (int i = 0; i < overflow.Length; i++)
            {
                overflow[i] = new Item((Serial)(0x40001001u + (uint)i)) { ItemID = 7 };
            }
            state.SendBatchEntities(overflow);
            var overflowBytes = state.SendBuffer.GetReadSpan();
            Assert.Equal(65525 + 31, overflowBytes.Length);
            AssertThat.Equal(overflowBytes[..5], [0xF7, 0xFF, 0xF5, 0x09, 0xD8]);
            AssertThat.Equal(overflowBytes.Slice(65525, 5), [0xF7, 0x00, 31, 0x00, 1]);
        }

        using (var state = PacketTestUtilities.CreateTestNetState())
        {
            state.Account = new MockAccount();
            state.ProtocolChanges = ProtocolChanges.HighSeas;
            IEntity[] hundred = new IEntity[100];
            for (int i = 0; i < hundred.Length; i++)
            {
                hundred[i] = new Item((Serial)(0x40002001u + (uint)i)) { ItemID = 11 };
            }
            state.SendBatchEntities(hundred, 1);
            var hundredBytes = state.SendBuffer.GetReadSpan();
            Assert.Equal(5 + 26 * 100, hundredBytes.Length);
            Assert.Equal(100, BinaryPrimitives.ReadUInt16BigEndian(hundredBytes[3..5]));
        }

        using (var state = PacketTestUtilities.CreateTestNetState())
        {
            state.Account = new MockAccount();
            state.ProtocolChanges = ProtocolChanges.HighSeas;
            IEntity[] two = [new Item((Serial)0x40003001u) { ItemID = 7 }, new Item((Serial)0x40003002u) { ItemID = 8 }];
            state.SendBatchEntities(two, 100_000);
            var twoBytes = state.SendBuffer.GetReadSpan();
            Assert.Equal(57, twoBytes.Length);
            AssertThat.Equal(twoBytes[..5], [0xF7, 0, 57, 0, 2]);
        }
    }
}
