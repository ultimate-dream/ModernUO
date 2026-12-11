using Server.Commands;
using Server.Items;
using Xunit;

namespace Server.Tests;

[Collection("Sequential UOContent Tests")]
public class WorldTimeCommandTests
{
    [Fact]
    public void StaffCanHoldResumeAndResetTheShardClock()
    {
        using var harness = new MobileTestHarness();
        var gm = harness.NewPlayer();
        gm.AccessLevel = AccessLevel.GameMaster;
        var player = harness.NewPlayer();
        WorldTimeCommands.Configure();

        try
        {
            Assert.True(CommandSystem.Handle(gm, "[SetTime dawn hold"));
            Assert.True(WorldTimeCommands.Clock.Held);
            Clock.GetTime(gm.Map, gm.X, gm.Y, out int hours, out int minutes);
            Assert.Equal((6, 30), (hours, minutes));
            Assert.True(CommandSystem.Handle(player, "[WorldTime"));

            Assert.False(CommandSystem.Handle(player, "[SetTime dusk"));
            Assert.True(WorldTimeCommands.Clock.Held);
            Assert.True(CommandSystem.Handle(gm, "[ResumeTime"));
            Assert.False(WorldTimeCommands.Clock.Held);
        }
        finally
        {
            CommandSystem.Handle(gm, "[ResetTime");
        }

        Assert.Equal(default, WorldTimeCommands.Clock);
    }

    [Theory]
    [InlineData("Dawn", 390)]
    [InlineData("day", 720)]
    [InlineData("dusk", 1050)]
    [InlineData("night", 0)]
    [InlineData("00:05", 5)]
    [InlineData("6:30", 390)]
    [InlineData("23:59", 1439)]
    public void ParsesPresetAndClockTime(string text, int expected)
    {
        Assert.True(WorldTimeCommands.TryParseMinute(text, out int minute));
        Assert.Equal(expected, minute);
    }

    [Theory]
    [InlineData("")]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("12:30pm")]
    public void RejectsInvalidClockTime(string text)
    {
        Assert.False(WorldTimeCommands.TryParseMinute(text, out _));
    }
}
