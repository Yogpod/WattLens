using Xunit;

namespace WattLens.Tests;

public class PowerEventsTests
{
    static readonly DateTime T = new(2026, 3, 4, 10, 0, 0);

    [Theory]
    [InlineData(25, 50, 50)]
    [InlineData(60, 50, 100)]
    [InlineData(10, 0, 0)]
    public void Pct_is_clamped_and_safe_without_a_full_capacity(double rem, double full, double expected) =>
        Assert.Equal(expected, new PlugEvent(T, true, rem, full).Pct);

    [Fact]
    public void Dedupe_sorts_and_keeps_the_first_of_each_state()
    {
        var events = new[]
        {
            new PlugEvent(T.AddHours(2), true, 3, 50),
            new PlugEvent(T, false, 1, 50),
            new PlugEvent(T.AddHours(1), false, 2, 50),
        };

        var result = PowerEvents.Dedupe(events);

        Assert.Equal(new[] { 1.0, 3.0 }, result.Select(e => e.RemainingWh));
    }

    [Fact]
    public void Sessions_without_a_current_sample_leave_out_the_open_session()
    {
        var ev = new List<PlugEvent> { new(T, false, 40, 50), new(T.AddHours(2), true, 20, 50) };

        var s = Assert.Single(PowerEvents.Sessions(ev, null));

        Assert.False(s.OnAC);
        Assert.False(s.Ongoing);
        Assert.Equal(80, s.StartPct);
        Assert.Equal(40, s.EndPct);
        Assert.Equal(10, s.AvgW, 6);
        Assert.Equal("−20.0 Wh · avg 10.0 W (incl. sleep)", s.RateText);
    }

    [Fact]
    public void Sessions_with_a_current_sample_end_the_last_one_now_and_list_newest_first()
    {
        var ev = new List<PlugEvent> { new(T, false, 40, 50), new(T.AddHours(2), true, 20, 50) };
        var now = new Sample { Time = T.AddHours(3), RemainingWh = 45, FullWh = 50, Percent = 90 };

        var sessions = PowerEvents.Sessions(ev, now);

        Assert.Equal(2, sessions.Count);
        Assert.True(sessions[0].Ongoing);
        Assert.True(sessions[0].OnAC);
        Assert.Equal(90, sessions[0].EndPct);
        Assert.Equal("+25.0 Wh · avg 25.0 W in", sessions[0].RateText);
    }

    [Fact]
    public void RateText_is_blank_for_very_short_sessions()
    {
        var s = new PlugSession { Start = T, End = T.AddMinutes(4), OnAC = true, StartWh = 10, EndWh = 20 };
        Assert.Equal("", s.RateText);
    }

    [Theory]
    [InlineData(true, 10.1, "no net charge")]
    [InlineData(false, 9.9, "almost no drain")]
    public void RateText_reports_negligible_change(bool onAc, double endWh, string expected)
    {
        var s = new PlugSession { Start = T, End = T.AddHours(1), OnAC = onAc, StartWh = 10, EndWh = endWh };
        Assert.Equal(expected, s.RateText);
    }
}
