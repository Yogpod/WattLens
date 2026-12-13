using System;
using System.Collections.Generic;
using System.Linq;

namespace WattLens;

/// <summary>
/// Entirely made-up readings for screenshots. Nothing here comes from the machine: a repeating cycle of
/// 5 hours on battery followed by 90 minutes charging, with a fictional device, apps, and power plans.
/// </summary>
public sealed class SampleData : ISensorSource, IProcessSource
{
    const double CycleMinutes = 390, BatteryMinutes = 300, FullWh = 46, DesignWh = 50;
    const double HighPct = 92, LowPct = 18; // 34 Wh over 5 h matches the ~6.8 W sample draw.

    static readonly (string Name, int Count, double Cpu)[] Apps =
    {
        ("sample-browser", 14, 6.4), ("sample-editor", 3, 3.1), ("sample-music", 2, 1.2),
        ("sample-chat", 4, 0.9), ("sample-sync", 1, 0.4),
    };

    readonly DateTime anchor;

    public double TotalCpuPct => Apps.Sum(a => a.Cpu);

    /// <param name="now">The moment the sample timeline treats as "now", two hours into a battery session.</param>
    public SampleData(DateTime now) => anchor = now.AddMinutes(-120);

    /// <summary>Makes power plans and plug history come from the sample timeline too.</summary>
    internal static SampleData Install()
    {
        var data = new SampleData(DateTime.Now);
        PowerPlans.Override = Plans;
        PowerEvents.Override = data.PlugEvents;
        return data;
    }

    internal static readonly IReadOnlyList<PowerPlan> Plans = new[]
    {
        new PowerPlan("00000000-0000-4000-8000-000000000001", "Balanced", true),
        new PowerPlan("00000000-0000-4000-8000-000000000002", "Power saver", false),
        new PowerPlan("00000000-0000-4000-8000-000000000003", "Best performance", false),
    };

    /// <summary>Fills the temporary history folder with 7 days and the live chart with 15 minutes.</summary>
    internal void Seed(Sampler sampler)
    {
        var now = anchor.AddMinutes(120);
        for (var t = now.AddDays(-7); t < now; t = t.AddMinutes(2)) sampler.History.Append(At(t));
        for (var t = now.AddMinutes(-15); t < now; t = t.AddSeconds(10)) sampler.Live.Add(At(t));
    }

    static double Phase(double minutes) => ((minutes % CycleMinutes) + CycleMinutes) % CycleMinutes;

    internal Sample At(DateTime t)
    {
        double minutes = (t - anchor).TotalMinutes;
        double phase = Phase(minutes);
        bool onBattery = phase < BatteryMinutes;
        double wobble = Math.Sin(minutes / 3.0) * 1.1 + Math.Sin(minutes / 11.0) * 0.8;
        double pct = onBattery
            ? HighPct - phase / BatteryMinutes * (HighPct - LowPct)
            : LowPct + (phase - BatteryMinutes) / (CycleMinutes - BatteryMinutes) * (HighPct - LowPct);
        double discharge = onBattery ? 6.8 + wobble : 0;
        double charge = onBattery ? 0 : Math.Max(6, 30 - Math.Max(0, pct - 70) * 0.9) + wobble * 0.4;
        double hot = 44 + wobble * 2.5 + (onBattery ? 0 : 5);

        return new Sample
        {
            Time = t,
            HasBattery = true,
            Percent = pct,
            RemainingWh = FullWh * pct / 100,
            FullWh = FullWh,
            Volts = 11.2 + pct / 100 * 1.6,
            ChargeW = charge,
            DischargeW = discharge,
            PowerOnline = !onBattery,
            Charging = !onBattery,
            Discharging = onBattery,
            Thermals = new[]
            {
                new ThermalReading { Name = "TZ00", Celsius = hot, PassiveLimit = 100, Plausible = true },
                new ThermalReading { Name = "TZ01", Celsius = hot - 6, PassiveLimit = 100, Plausible = true },
                new ThermalReading { Name = "TZ02", Celsius = hot - 11, PassiveLimit = 100, Plausible = true },
                new ThermalReading { Name = "TZ03", Celsius = -273.15, PassiveLimit = 100, Plausible = false },
            },
        };
    }

    public Sample Read() => At(DateTime.Now);

    public BatteryInfo ReadInfo(AppSettings settings) => new()
    {
        DesignWh = DesignWh,
        DesignSource = "reported by the battery",
        FullWh = FullWh,
        Cycles = 142,
        Manufacturer = "Sample Cells",
        Device = "SAMPLE-BAT",
        Chemistry = "Lithium-ion",
        Model = "Sample Laptop 14",
    };

    /// <summary>A made-up CPU meter reading: 2.4 W package, 0.2 W of it graphics, 1.1 W idle floor.</summary>
    static readonly CpuPower SampleCpu = new(2.4, 0.2);
    const double SampleIdleFloorW = 1.1;

    public AppsReport? Sample(double batteryW, double baselineW, CpuPower? cpu, double floorW)
    {
        double total = TotalCpuPct;
        var split = PowerSplit.FromMeter(SampleCpu, SampleIdleFloorW, batteryW, true);
        return new AppsReport
        {
            Apps = Apps.Select(a => new ProcUsage
            {
                Name = a.Name,
                Count = a.Count,
                CpuPct = a.Cpu,
                EstW = split.AppsW * a.Cpu / total,
            }).ToList(),
            TotalCpuPct = total,
            Measured = true,
            Split = split,
        };
    }

    /// <summary>Alternating unplug and plug events for the last 30 days, with capacity fading slightly.</summary>
    internal List<PlugEvent> PlugEvents()
    {
        const int cycles = 110;
        var list = new List<PlugEvent>();
        for (int k = -cycles; k <= 0; k++)
        {
            double full = FullWh + 1.0 * -k / cycles;
            var unplug = anchor.AddMinutes(k * CycleMinutes);
            list.Add(new PlugEvent(unplug, false, full * HighPct / 100, full));
            if (k < 0) list.Add(new PlugEvent(unplug.AddMinutes(BatteryMinutes), true, full * LowPct / 100, full));
        }
        return list;
    }
}
