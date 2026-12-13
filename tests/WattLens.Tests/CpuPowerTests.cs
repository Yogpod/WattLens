using Xunit;

namespace WattLens.Tests;

public class CpuPowerTests
{
    static Dictionary<string, (long Energy, long TimeMs)> Raw(params (string Name, long Energy, long TimeMs)[] items) =>
        items.ToDictionary(i => i.Name, i => (i.Energy, i.TimeMs));

    [Fact]
    public void Compute_converts_picowatt_hours_per_millisecond_to_watts()
    {
        // Real reading from a Surface Laptop 5: 1,082,428,056 pWh over 2,006 ms while the Power counter said 1.94 W.
        var r = RaplMeter.Compute(
            Raw(("rapl_package0_pkg", 0, 0)),
            Raw(("rapl_package0_pkg", 1_082_428_056, 2006)));

        Assert.NotNull(r);
        Assert.Equal(1.94, r.PackageW, 2);
        Assert.Equal(0, r.GpuW);
    }

    [Fact]
    public void Compute_reads_the_gpu_plane_and_ignores_cores_dram_and_total()
    {
        var before = Raw(("rapl_package0_pkg", 0, 0), ("rapl_package0_pp0", 0, 0), ("rapl_package0_pp1", 0, 0),
                         ("rapl_package0_dram", 0, 0), ("_total", 0, 0));
        // 1e9 pWh = 3.6 J; over 2 s that's 1.8 W.
        var after = Raw(("rapl_package0_pkg", 1_000_000_000, 2000), ("rapl_package0_pp0", 500_000_000, 2000),
                        ("rapl_package0_pp1", 100_000_000, 2000), ("rapl_package0_dram", 900_000_000, 2000),
                        ("_total", 5_000_000_000, 2000));

        var r = RaplMeter.Compute(before, after)!;

        Assert.Equal(1.8, r.PackageW, 6);
        Assert.Equal(0.18, r.GpuW, 6);
    }

    [Fact]
    public void Compute_sums_packages_and_is_case_insensitive()
    {
        var r = RaplMeter.Compute(
            Raw(("RAPL_Package0_PKG", 0, 0), ("rapl_package1_pkg", 0, 0)),
            Raw(("RAPL_Package0_PKG", 1_000_000_000, 1000), ("rapl_package1_pkg", 1_000_000_000, 1000)))!;

        Assert.Equal(7.2, r.PackageW, 6);
    }

    [Fact]
    public void Compute_skips_counters_that_reset_or_did_not_advance()
    {
        Assert.Null(RaplMeter.Compute(Raw(("rapl_package0_pkg", 500, 10)), Raw(("rapl_package0_pkg", 100, 20))));
        Assert.Null(RaplMeter.Compute(Raw(("rapl_package0_pkg", 0, 10)), Raw(("rapl_package0_pkg", 100, 10))));
        Assert.Null(RaplMeter.Compute(Raw(), Raw(("rapl_package0_pkg", 100, 10))));
    }

    [Fact]
    public void Compute_returns_null_without_a_package_counter() =>
        Assert.Null(RaplMeter.Compute(Raw(("rapl_package0_pp1", 0, 0)), Raw(("rapl_package0_pp1", 1_000_000, 1000))));

    [Fact]
    public void Compute_caps_gpu_at_package_power()
    {
        var r = RaplMeter.Compute(
            Raw(("rapl_package0_pkg", 0, 0), ("rapl_package0_pp1", 0, 0)),
            Raw(("rapl_package0_pkg", 100, 1000), ("rapl_package0_pp1", 900, 1000)))!;
        Assert.Equal(r.PackageW, r.GpuW);
    }

    [Fact]
    public void IdleFloor_is_the_lowest_reading_in_the_window()
    {
        var f = new IdleFloor(TimeSpan.FromMinutes(10));
        var t = new DateTime(2026, 11, 30, 12, 0, 0);

        Assert.Equal(3.0, f.Update(t, 3.0));
        Assert.Equal(1.2, f.Update(t.AddMinutes(1), 1.2));
        Assert.Equal(1.2, f.Update(t.AddMinutes(2), 4.0));
        // The 1.2 W reading ages out after 10 minutes.
        Assert.Equal(2.5, f.Update(t.AddMinutes(12), 2.5));
    }

    [Fact]
    public void FromMeter_parts_add_up_to_the_battery_draw()
    {
        var s = PowerSplit.FromMeter(new CpuPower(3.0, 0.2), floorW: 1.3, batteryW: 9.0, appsUsedCpu: true);

        Assert.Equal(1.5, s.AppsW, 6);
        Assert.Equal(1.3, s.CpuIdleW, 6);
        Assert.Equal(0.2, s.GpuW, 6);
        Assert.Equal(6.0, s.RestW!.Value, 6);
        Assert.Equal(9.0, s.AppsW + s.CpuIdleW + s.GpuW + s.RestW.Value, 6);
    }

    [Fact]
    public void FromMeter_still_measures_cpu_when_plugged_in()
    {
        var s = PowerSplit.FromMeter(new CpuPower(3.0, 0.2), 1.3, batteryW: 0, appsUsedCpu: true);

        Assert.Equal(1.5, s.AppsW, 6);
        Assert.Null(s.RestW);
        Assert.Null(s.BatteryW);
    }

    [Fact]
    public void FromMeter_gives_apps_nothing_when_no_app_used_cpu_or_below_the_floor()
    {
        var idle = PowerSplit.FromMeter(new CpuPower(3.0, 0.2), 1.3, 9, appsUsedCpu: false);
        Assert.Equal(0, idle.AppsW);
        Assert.Equal(2.8, idle.CpuIdleW, 6);

        var below = PowerSplit.FromMeter(new CpuPower(1.0, 0), 1.3, 9, appsUsedCpu: true);
        Assert.Equal(0, below.AppsW);
        Assert.Equal(1.0, below.CpuIdleW, 6);
    }

    [Fact]
    public void FromMeter_never_reports_negative_rest_when_the_battery_reading_lags()
    {
        var s = PowerSplit.FromMeter(new CpuPower(12, 0), 1, batteryW: 8, appsUsedCpu: true);
        Assert.Equal(0, s.RestW);
    }

    [Fact]
    public void Estimated_keeps_the_old_baseline_split_and_is_empty_when_plugged_in()
    {
        var s = PowerSplit.Estimated(batteryW: 9, baselineW: 3.5, appsUsedCpu: true);
        Assert.Equal(5.5, s.AppsW, 6);
        Assert.Equal(3.5, s.RestW!.Value, 6);

        Assert.Equal(new PowerSplit(0, 0, 0, null, null), PowerSplit.Estimated(0, 3.5, true));
    }

    [Fact]
    public void Report_no_longer_blames_a_nearly_idle_app_for_the_whole_battery_draw()
    {
        // The bug: a monitor using 0.1% CPU was the busiest process on an idle laptop and got
        // (10.7 W battery − 3.5 W baseline) = 7.2 W. With the meter it only gets CPU power above idle.
        var before = new Dictionary<int, (string Name, TimeSpan Cpu)> { [1] = ("WattLens", TimeSpan.Zero) };
        var after = new Dictionary<int, (string Name, TimeSpan Cpu)> { [1] = ("WattLens", TimeSpan.FromMilliseconds(24)) };
        var counts = new Dictionary<string, int> { ["WattLens"] = 1 };

        var measured = ProcessTracker.Report(before, after, counts, 2, 12, new CpuPower(1.9, 0.02), floorW: 1.7, batteryW: 10.7, baselineW: 3.5);
        var estimated = ProcessTracker.Report(before, after, counts, 2, 12, null, 0, batteryW: 10.7, baselineW: 3.5);

        Assert.True(measured.Measured);
        Assert.Equal(0.1, measured.TotalCpuPct, 6);
        Assert.True(measured.Apps.Single().EstW < 0.25);
        Assert.Equal(8.8, measured.Split.RestW!.Value, 6);

        Assert.False(estimated.Measured);
        Assert.Equal(7.2, estimated.Apps.Single().EstW, 6);
    }

    [Fact]
    public void Report_moves_app_power_to_idle_when_no_process_used_cpu()
    {
        var same = new Dictionary<int, (string Name, TimeSpan Cpu)> { [1] = ("a", TimeSpan.FromSeconds(1)) };
        var r = ProcessTracker.Report(same, same, new Dictionary<string, int>(), 2, 4, new CpuPower(2.5, 0), 1.0, 8, 3.5);

        Assert.Empty(r.Apps);
        Assert.Equal(0, r.Split.AppsW);
        Assert.Equal(2.5, r.Split.CpuIdleW, 6);
    }

    [Fact]
    public void ProcessTracker_reports_measured_power_from_the_meter_reading()
    {
        var t = new ProcessTracker();
        var cpu = new CpuPower(2.0, 0.1);

        Assert.Null(t.Sample(9, 3.5, cpu, 1.0));
        var r = t.Sample(9, 3.5, cpu, 1.0);

        Assert.NotNull(r);
        Assert.True(r.Measured);
        Assert.Equal(0.1, r.Split.GpuW, 6);
        Assert.Equal(7.0, r.Split.RestW!.Value, 6);
    }

    [Fact]
    public void ProcessTracker_without_a_meter_falls_back_to_estimates()
    {
        var t = new ProcessTracker();
        t.Sample(9, 3.5, null, 0);
        Assert.False(t.Sample(9, 3.5, null, 0)!.Measured);
    }

    [Fact]
    public void ProcessTracker_reset_starts_a_fresh_interval()
    {
        var t = new ProcessTracker();
        t.Sample(9, 3.5, null, 0);
        t.Reset();
        Assert.Null(t.Sample(9, 3.5, null, 0));
    }

    [Fact]
    public void IdleFloor_span_covers_the_readings_kept()
    {
        var f = new IdleFloor();
        var t = new DateTime(2026, 11, 30, 12, 0, 0);
        f.Update(t, 2);
        Assert.Equal(TimeSpan.Zero, f.Span);
        f.Update(t.AddSeconds(90), 2);
        Assert.Equal(TimeSpan.FromSeconds(90), f.Span);
    }
}
