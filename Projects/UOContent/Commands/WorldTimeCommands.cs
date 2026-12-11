using System;
using System.Globalization;
using Server.Network;
using Uohd.Celestial;

namespace Server.Commands;

public static class WorldTimeCommands
{
    internal static WorldClock Clock { get; private set; }

    public static void Configure()
    {
        CommandSystem.Register("WorldTime", AccessLevel.Player, Report);
        CommandSystem.Register("SetTime", AccessLevel.GameMaster, SetTime);
        CommandSystem.Register("ResumeTime", AccessLevel.GameMaster, Resume);
        CommandSystem.Register("ResetTime", AccessLevel.GameMaster, Reset);
    }

    [Usage("WorldTime")]
    [Description("Shows the current local world time and whether the clock is held.")]
    private static void Report(CommandEventArgs e)
    {
        var player = e.Mobile;
        int minute = WorldClock.MinuteOfDay((int)Math.Floor(Clock.LocalMinutes(Core.Now, player.Map?.MapIndex ?? 0, player.X)));
        player.SendMessage($"World time: {minute / 60:00}:{minute % 60:00} ({(Clock.Held ? "held" : "running")}).");
    }

    [Usage("SetTime <dawn|noon|dusk|midnight|HH:mm> [hold]")]
    [Description("Changes shard time so your present location has the requested local time. Add hold to pause the clock.")]
    private static void SetTime(CommandEventArgs e)
    {
        bool hold = e.Length == 2 && string.Equals(e.GetString(1), "hold", StringComparison.OrdinalIgnoreCase);
        if ((e.Length != 1 && !hold) || !TryParseMinute(e.GetString(0), out int minute))
        {
            e.Mobile.SendMessage("Usage: [SetTime <dawn|noon|dusk|midnight|HH:mm> [hold]");
            return;
        }

        var player = e.Mobile;
        Apply(Clock.SetLocalTime(Core.Now, player.Map?.MapIndex ?? 0, player.X, minute, hold));
        Report(e);
    }

    internal static bool TryParseMinute(string text, out int minute)
    {
        minute = text.ToLowerInvariant() switch
        {
            "dawn" => 6 * 60 + 30,
            "noon" or "day" => 12 * 60,
            "dusk" => 17 * 60 + 30,
            "midnight" or "night" => 0,
            _ => -1
        };
        if (minute >= 0)
        {
            return true;
        }

        if (!TimeOnly.TryParseExact(text, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return false;
        }

        minute = time.Hour * 60 + time.Minute;
        return true;
    }

    [Usage("ResumeTime")]
    [Description("Resumes the shard clock from its held time.")]
    private static void Resume(CommandEventArgs e)
    {
        if (e.Length != 0)
        {
            e.Mobile.SendMessage("Usage: [ResumeTime");
            return;
        }

        Apply(Clock.Resume(Core.Now));
        Report(e);
    }

    [Usage("ResetTime")]
    [Description("Restores the normal shard clock and clears any hold.")]
    private static void Reset(CommandEventArgs e)
    {
        if (e.Length != 0)
        {
            e.Mobile.SendMessage("Usage: [ResetTime");
            return;
        }

        Apply(default);
        Report(e);
    }

    internal static void SendTo(NetState state)
    {
        if (Clock != default)
        {
            state?.Send(WorldClockWire.Encode(Clock));
        }
    }

    private static void Apply(WorldClock clock)
    {
        Clock = clock;
        byte[] packet = WorldClockWire.Encode(clock);
        foreach (var state in NetState.Instances)
        {
            if (state.Mobile is { } mobile)
            {
                state.Send(packet);
                mobile.CheckLightLevels(false);
            }
        }
    }
}
