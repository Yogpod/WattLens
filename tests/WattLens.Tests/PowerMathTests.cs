using Xunit;

namespace WattLens.Tests;

public class PowerMathTests
{
    static uint Ascii(string s) => s.Select((c, i) => (uint)c << (8 * i)).Aggregate(0u, (a, b) => a | b);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-5, 0)]
    [InlineData(12345, 12.345)]
    [InlineData(249999, 249.999)]
    [InlineData(250000, 0)]
    public void SaneRate_converts_milliwatts_and_rejects_absurd_values(double mw, double watts) =>
        Assert.Equal(watts, Sensors.SaneRate(mw), 6);

    [Theory]
    [InlineData("LION", "Lithium-ion")]
    [InlineData("LI-I", "Lithium-ion")]
    [InlineData("LIP", "Lithium polymer")]
    [InlineData("lipo", "Lithium polymer")]
    [InlineData("NIMH", "Nickel metal hydride")]
    [InlineData("ABCD", "ABCD")]
    public void DecodeChemistry_reads_four_ascii_bytes(string code, string expected) =>
        Assert.Equal(expected, Sensors.DecodeChemistry(Ascii(code)));

    [Theory]
    [InlineData(0u)]
    [InlineData(0x01020304u)]
    public void DecodeChemistry_returns_empty_for_unprintable_values(uint raw) =>
        Assert.Equal("", Sensors.DecodeChemistry(raw));

    [Fact]
    public void ParseThermal_shortens_the_zone_name_and_converts_to_celsius()
    {
        var t = Sensors.ParseThermal(@"\_TZ.TZ01", 3232, 90, 1);
        Assert.Equal("TZ01", t.Name);
        Assert.Equal(50.05, t.Celsius, 2);
        Assert.Equal(90u, t.PassiveLimit);
        Assert.True(t.Plausible);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2600)]
    [InlineData(4000)]
    public void ParseThermal_flags_impossible_readings(double tenthsK) =>
        Assert.False(Sensors.ParseThermal("TZ", tenthsK, 100, 0).Plausible);

    [Fact]
    public void NetW_is_positive_charging_negative_discharging_and_zero_idle()
    {
        Assert.Equal(20, new Sample { Charging = true, ChargeW = 20 }.NetW);
        Assert.Equal(-7, new Sample { Discharging = true, DischargeW = 7 }.NetW);
        Assert.Equal(0, new Sample { ChargeW = 20, DischargeW = 7 }.NetW);
    }

    [Theory]
    [InlineData(true, false, 80, true)]
    [InlineData(true, false, 97, false)]
    [InlineData(true, true, 80, false)]
    [InlineData(false, false, 80, false)]
    public void OnHold_means_plugged_in_not_charging_and_not_full(bool online, bool charging, double pct, bool expected) =>
        Assert.Equal(expected, new Sample { PowerOnline = online, Charging = charging, Percent = pct }.OnHold);

    [Fact]
    public void Hottest_skips_implausible_sensors()
    {
        var s = new Sample
        {
            Thermals = new[]
            {
                new ThermalReading { Name = "bad", Celsius = 200, Plausible = false },
                new ThermalReading { Name = "a", Celsius = 40, Plausible = true },
                new ThermalReading { Name = "b", Celsius = 60, Plausible = true },
            },
        };
        Assert.Equal("b", s.Hottest?.Name);
        Assert.Equal(60, s.MaxTempC);
        Assert.Null(new Sample().MaxTempC);
    }

    [Theory]
    [InlineData(50.0, 40.0, 80.0)]
    [InlineData(0.0, 40.0, null)]
    [InlineData(50.0, 0.0, null)]
    public void HealthPct_needs_both_capacities(double design, double full, double? expected) =>
        Assert.Equal(expected, new BatteryInfo { DesignWh = design, FullWh = full }.HealthPct);

    [Fact]
    public void AverageDischarge_uses_the_last_minute_of_discharging_samples()
    {
        var now = new DateTime(2026, 3, 4, 12, 0, 0);
        Sample D(int ago, double w) => new() { Time = now.AddSeconds(-ago), Discharging = true, DischargeW = w };
        var live = new[] { D(120, 100), D(40, 6), D(10, 8), new Sample { Time = now, ChargeW = 50, Charging = true } };

        Assert.Equal(7, Sampler.AverageDischarge(live, live[^1], now));
    }

    [Fact]
    public void AverageDischarge_falls_back_to_the_latest_reading()
    {
        var now = new DateTime(2026, 3, 4, 12, 0, 0);
        Assert.Equal(5, Sampler.AverageDischarge(Array.Empty<Sample>(), new Sample { DischargeW = 5 }, now));
        Assert.Equal(0, Sampler.AverageDischarge(Array.Empty<Sample>(), null, now));
    }

    [Fact]
    public void Aggregate_splits_active_power_by_cpu_share_and_ignores_new_or_reused_pids()
    {
        var before = new Dictionary<int, (string Name, TimeSpan Cpu)>
        {
            [1] = ("a", TimeSpan.FromSeconds(1)),
            [2] = ("b", TimeSpan.FromSeconds(1)),
            [3] = ("old", TimeSpan.FromSeconds(1)),
        };
        var after = new Dictionary<int, (string Name, TimeSpan Cpu)>
        {
            [1] = ("a", TimeSpan.FromSeconds(3)),
            [2] = ("b", TimeSpan.FromSeconds(2)),
            [3] = ("reused", TimeSpan.FromSeconds(9)),
            [4] = ("new", TimeSpan.FromSeconds(9)),
        };
        var counts = new Dictionary<string, int> { ["a"] = 2, ["b"] = 1 };

        var result = ProcessTracker.Aggregate(before, after, counts, 10, 2, 6, out double total);

        Assert.Equal(15, total, 6);
        Assert.Equal(new[] { "a", "b" }, result.Select(r => r.Name));
        Assert.Equal(10, result[0].CpuPct, 6);
        Assert.Equal(4, result[0].EstW, 6);
        Assert.Equal(2, result[1].EstW, 6);
        Assert.Equal("×2", result[0].CountText);
        Assert.Equal("", result[1].CountText);
    }

    [Fact]
    public void ProcUsage_hides_negligible_power_estimates()
    {
        Assert.Equal("--", new ProcUsage { EstW = 0.01 }.EstText);
        Assert.Equal("~1.5 W", new ProcUsage { EstW = 1.5 }.EstText);
    }
}
