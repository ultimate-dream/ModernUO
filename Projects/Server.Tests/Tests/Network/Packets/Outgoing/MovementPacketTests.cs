using Server.Network;
using Xunit;

namespace Server.Tests.Network;

[Collection("Sequential Server Tests")]
public class MovementPacketTests
{
    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 3)]
    [InlineData(false, true, 14)]
    [InlineData(true, true, 15)]
    public void UohdMovementOfferKeepsFramingAndPolicySeparate(bool enabled, bool flight, byte flags)
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        state.SendUohdMovementOffer(enabled, flight);
        AssertThat.Equal(state.SendBuffer.GetReadSpan(), [0xBF, 0, 6, 0, 0x85, 1, 0xBF, 0, 6, 0, 0x86, flags]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void TestSpeedControl(byte speedControl)
    {
        PacketAssert.Sends(
            new SpeedControl(speedControl),
            ns => ns.SendSpeedControl((SpeedControlSetting)speedControl)
        );
    }

    [Fact]
    public void TestMovePlayer()
    {
        const Direction d = Direction.Left;

        PacketAssert.Sends(new MovePlayer(d), ns => ns.SendMovePlayer(d));
    }

    [Fact]
    public void TestMovementRej()
    {
        var m = new Mobile((Serial)0x1);
        m.DefaultMobileInit();

        const byte seq = 100;

        m.SetFineFacing(5);
        PacketAssert.SendsExtended(_ => new MovementRej(seq, m), ns => ns.SendMovementRej(seq, m), [0, 0, 5]);
    }

    [Fact]
    public void TestMovementAck()
    {
        var m = new Mobile((Serial)0x1);
        m.DefaultMobileInit();

        const byte seq = 100;

        PacketAssert.SendsExtended(_ => MovementAck.Instantiate(seq, m), ns => ns.SendMovementAck(seq, m), [0, 0]);
    }

    [Fact]
    public void RejectAndAckRetainSequenceAndFineHeading()
    {
        using var state = PacketTestUtilities.CreateTestNetState();
        var m = new Mobile((Serial)1);
        m.DefaultMobileInit();
        m.SetFineFacing(15);
        state.SendMovementRej(255, m);
        state.SendMovementAck(0, m);
        var bytes = state.SendBuffer.GetReadSpan();
        Assert.Equal(16, bytes.Length);
        Assert.Equal(0x21, bytes[0]);
        Assert.Equal(255, bytes[1]);
        Assert.Equal(15, bytes[10]);
        Assert.Equal(0x22, bytes[11]);
        Assert.Equal(0, bytes[12]);
    }
}
