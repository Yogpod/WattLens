using System.Globalization;
using Xunit;

namespace WattLens.Tests;

public class HistoryStoreTests
{
    static readonly DateTime Day = new(2026, 3, 4, 10, 0, 5);

    static Sample Discharging(DateTime t) => new()
    {
        Time = t, HasBattery = true, Percent = 55.5, RemainingWh = 25.5, DischargeW = 7.25, Discharging = true,
        Thermals = new[] { new ThermalReading { Name = "TZ00", Celsius = 45.5, Plausible = true } },
    };

    static HistPoint Pt(DateTime t, bool online, double w = -6, double pct = 50) => new(t, pct, w, online, null, 20);

    [Fact]
    public void FormatLine_is_invariant_under_a_comma_decimal_culture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("2026-03-04T10:00:05,55.5,-7.25,0,45.5,25.5", HistoryStore.FormatLine(Discharging(Day)));
        }
        finally { CultureInfo.CurrentCulture = saved; }
    }

    [Fact]
    public void Append_writes_the_header_once_per_daily_file()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(dir.Path);
        store.Append(Discharging(Day));
        store.Append(Discharging(Day.AddSeconds(10)));

        var lines = File.ReadAllLines(Path.Combine(dir.Path, "2026-03-04.csv"));
        Assert.Equal(3, lines.Length);
        Assert.Equal(HistoryStore.Header, lines[0]);
    }

    [Theory]
    [InlineData("")]
    [InlineData(HistoryStore.Header)]
    [InlineData("not,enough,fields")]
    [InlineData("not-a-date,1,2,0,3,4")]
    public void ParseLine_rejects_headers_and_malformed_rows(string line) =>
        Assert.Null(HistoryStore.ParseLine(line));

    [Fact]
    public void ParseLine_treats_a_blank_temperature_as_missing()
    {
        var p = HistoryStore.ParseLine("2026-03-04T10:00:05,55.5,-7.25,1,,25.5");
        Assert.NotNull(p);
        Assert.Null(p.TempC);
        Assert.True(p.Online);
        Assert.Equal(-7.25, p.NetW);
    }

    [Fact]
    public void Load_round_trips_and_filters_by_start_time_across_days()
    {
        using var dir = new TempDir();
        var store = new HistoryStore(dir.Path);
        store.Append(Discharging(Day));
        store.Append(Discharging(Day.AddDays(1)));
        File.AppendAllText(Path.Combine(dir.Path, "2026-03-05.csv"), "garbage line\n");

        var all = store.Load(Day, Day.Date.AddDays(1));
        Assert.Equal(2, all.Count);
        Assert.Equal(55.5, all[0].Pct);
        Assert.Equal(45.5, all[0].TempC);

        Assert.Single(store.Load(Day.AddHours(1), Day.Date.AddDays(1)));
    }

    [Fact]
    public void Prune_deletes_only_dated_files_older_than_the_cutoff()
    {
        using var dir = new TempDir();
        foreach (var name in new[] { "2026-03-01.csv", "2026-03-02.csv", "2026-03-04.csv", "notes.csv" })
            File.WriteAllText(Path.Combine(dir.Path, name), "x");

        new HistoryStore(dir.Path).Prune(2, new DateTime(2026, 3, 4));

        var left = Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(new[] { "2026-03-02.csv", "2026-03-04.csv", "notes.csv" }, left);
    }

    [Fact]
    public void Sessions_split_on_plug_changes_and_compute_newest_first()
    {
        var t = new DateTime(2026, 3, 4, 8, 0, 0);
        var pts = Enumerable.Range(0, 6).Select(i => Pt(t.AddMinutes(i), false))
            .Concat(Enumerable.Range(6, 4).Select(i => Pt(t.AddMinutes(i), true, 20))).ToList();

        var sessions = HistoryStore.Sessions(pts, fullWh: 48);

        Assert.Equal(2, sessions.Count);
        Assert.True(sessions[0].OnAC);
        Assert.Null(sessions[0].FullRuntimeH);
        Assert.False(sessions[1].OnAC);
        Assert.Equal(6, sessions[1].AvgW, 6);
        Assert.Equal(8, sessions[1].FullRuntimeH!.Value, 6);
    }

    [Fact]
    public void Sessions_split_on_gaps_and_drop_short_runs()
    {
        var t = new DateTime(2026, 3, 4, 8, 0, 0);
        var pts = new List<HistPoint> { Pt(t, false), Pt(t.AddMinutes(2), false) };
        pts.AddRange(Enumerable.Range(0, 5).Select(i => Pt(t.AddMinutes(10 + i), false)));

        var s = Assert.Single(HistoryStore.Sessions(pts, 48));
        Assert.Equal(t.AddMinutes(10), s.Start);
    }

    [Fact]
    public void Downsample_never_averages_across_a_plug_change()
    {
        var t = new DateTime(2026, 3, 4, 8, 0, 0);
        var pts = Enumerable.Range(0, 3).Select(i => Pt(t.AddSeconds(i * 10), false, -6))
            .Concat(Enumerable.Range(3, 3).Select(i => Pt(t.AddSeconds(i * 10), true, 20))).ToList();

        var result = MainWindow.Downsample(pts, 4);

        Assert.Equal(2, result.Count);
        Assert.Equal((false, -6.0), (result[0].Online, result[0].NetW));
        Assert.Equal((true, 20.0), (result[1].Online, result[1].NetW));
    }
}
