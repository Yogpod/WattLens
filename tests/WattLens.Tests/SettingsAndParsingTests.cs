using System.Globalization;
using Xunit;

namespace WattLens.Tests;

public class SettingsAndParsingTests
{
    [Fact]
    public void Settings_have_the_documented_defaults()
    {
        var c = new AppSettings();
        Assert.Equal((2, 10, 30), (c.FastIntervalSec, c.SlowIntervalSec, c.HistoryDays));
        Assert.Equal((12.0, 15, 85.0), (c.HighDrainW, c.LowBatteryPct, c.HotC));
        Assert.True(c.AlertHighDrain && c.AlertLowBattery && c.AlertHot);
        Assert.False(c.AlertChargeLimit);
    }

    [Fact]
    public void Settings_round_trip_through_json()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "nested", "settings.json");

        new AppSettings { HighDrainW = 20.5, LowBatteryPct = 9, DesignWhOverride = 47.4, MiniLeft = 12 }.Save(path);
        var c = AppSettings.Load(path);

        Assert.Equal((20.5, 9, 47.4, 12.0), (c.HighDrainW, c.LowBatteryPct, c.DesignWhOverride, c.MiniLeft));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    public void Unreadable_settings_fall_back_to_defaults(string content)
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, content);

        Assert.Equal(12, AppSettings.Load(path).HighDrainW);
    }

    [Fact]
    public void Missing_settings_fall_back_to_defaults()
    {
        using var dir = new TempDir();
        Assert.Equal(30, AppSettings.Load(Path.Combine(dir.Path, "none.json")).HistoryDays);
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData("-1", 1)]
    [InlineData("500", 100)]
    [InlineData("abc", 42)]
    [InlineData("", 42)]
    [InlineData("NaN", 42)]
    [InlineData("Infinity", 42)]
    public void ParseClamped_limits_values_and_keeps_the_old_one_for_bad_input(string text, double expected) =>
        Assert.Equal(expected, AppSettings.ParseClamped(text, 42, 1, 100, CultureInfo.InvariantCulture));

    [Fact]
    public void ParseClamped_honors_the_given_culture() =>
        Assert.Equal(2.5, AppSettings.ParseClamped("2,5", 0, 0, 10, new CultureInfo("de-DE")));

    [Fact]
    public void PowerPlans_parse_powercfg_output_and_mark_the_active_plan()
    {
        const string output = """
            Existing Power Schemes (* Active)
            -----------------------------------
            Power Scheme GUID: 11111111-2222-4333-8444-555555555555  (Balanced) *
            Power Scheme GUID: aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee  (Power saver)
            """;

        var plans = PowerPlans.Parse(output);

        Assert.Equal(2, plans.Count);
        Assert.Equal(new PowerPlan("11111111-2222-4333-8444-555555555555", "Balanced", true), plans[0]);
        Assert.False(plans[1].Active);
        Assert.Equal("Power saver", plans[1].ToString());
    }

    [Fact]
    public void PowerPlans_parse_returns_nothing_for_unrelated_output() =>
        Assert.Empty(PowerPlans.Parse("Access denied."));

    [Fact]
    public void CommandLine_reads_snapshot_and_flags()
    {
        var o = CommandLine.Parse(new[] { "--snapshot", "shots", "--live-sensors" });
        Assert.Equal(new CommandLine("shots", true, false), o);
        Assert.True(CommandLine.Parse(new[] { "--tray" }).StartInTray);
    }

    [Fact]
    public void CommandLine_ignores_snapshot_without_a_directory() =>
        Assert.Null(CommandLine.Parse(new[] { "--snapshot" }).SnapshotDir);

    [Fact]
    public void Sample_data_is_fictional_consistent_and_discharging_now()
    {
        var now = new DateTime(2026, 3, 4, 12, 0, 0);
        var data = new SampleData(now);

        var s = data.At(now);
        Assert.True(s.Discharging);
        Assert.InRange(s.Percent, 18, 92);
        Assert.StartsWith("Sample", data.ReadInfo(new AppSettings()).Model);
        var apps = data.Sample(6.8, 3.5, null, 0)!;
        Assert.All(apps.Apps, p => Assert.StartsWith("sample-", p.Name));
        Assert.Equal(apps.Split.AppsW, apps.Apps.Sum(p => p.EstW), 6);
        Assert.Equal(6.8, apps.Split.AppsW + apps.Split.CpuIdleW + apps.Split.GpuW + apps.Split.RestW!.Value, 6);

        var events = data.PlugEvents();
        Assert.Equal(events.Count, PowerEvents.Dedupe(events).Count);
        Assert.False(events[^1].AcOnline);
    }
}
