using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WattLens;

public interface ISensorSource
{
    Sample Read();
    BatteryInfo ReadInfo(AppSettings settings);
}

public interface IProcessSource
{
    /// <param name="batteryW">Current battery draw, or 0 when plugged in.</param>
    /// <param name="baselineW">Idle baseline, used only when the CPU has no energy counters.</param>
    /// <param name="cpu">Measured CPU power since the previous sample, or null without a meter.</param>
    /// <param name="floorW">Learned CPU idle power.</param>
    AppsReport? Sample(double batteryW, double baselineW, CpuPower? cpu, double floorW);

    /// <summary>Called when tracking resumes, so the first interval isn't the whole time it was off.</summary>
    void Reset() { }
}

/// <summary>Reads sensors on a background thread at a fast rate while something is on screen, slowly otherwise.</summary>
public sealed class Sampler
{
    readonly AppSettings settings;
    readonly ISensorSource sensors;
    readonly IProcessSource procs;
    readonly ICpuPowerSource? meter;
    readonly IdleFloor floor = new();
    bool wasTracking;
    public readonly HistoryStore History = new();
    public readonly List<Sample> Live = new();

    public event Action<Sample>? SampleReady;
    public event Action<AppsReport>? ProcessesReady;
    public event Action<BatteryInfo>? InfoReady;

    public Func<bool> IsFast { get; set; } = () => false;
    public bool TrackProcesses { get; set; }
    public Sample? Latest { get; private set; }
    public BatteryInfo Info { get; private set; } = new();

    DateTime lastLog = DateTime.MinValue, lastInfo = DateTime.MinValue;
    CancellationTokenSource? wake;

    /// <param name="meter">CPU energy meter. Defaults to the real one only when reading real sensors.</param>
    public Sampler(AppSettings settings, ISensorSource? sensors = null, IProcessSource? procs = null, ICpuPowerSource? meter = null)
    {
        this.settings = settings;
        this.sensors = sensors ?? new Sensors();
        this.procs = procs ?? new ProcessTracker();
        this.meter = meter ?? (sensors == null ? RaplMeter.TryCreate() : null);
    }

    public void Start() => _ = Loop();
    public void WakeNow() => wake?.Cancel();
    public void RefreshInfo() { lastInfo = DateTime.MinValue; WakeNow(); }

    /// <summary>Average discharge over the last minute; single readings jump around too much to read.</summary>
    public double AvgDischargeW => AverageDischarge(Live, Latest, DateTime.Now);

    internal static double AverageDischarge(IEnumerable<Sample> live, Sample? latest, DateTime now)
    {
        var cutoff = now.AddSeconds(-60);
        var recent = live.Where(s => s.Time >= cutoff && s.Discharging).ToList();
        return recent.Count > 0 ? recent.Average(s => s.DischargeW) : latest?.DischargeW ?? 0;
    }

    async Task Loop()
    {
        History.Prune(settings.HistoryDays);
        while (true)
        {
            try
            {
                bool track = TrackProcesses;
                bool needInfo = (DateTime.Now - lastInfo).TotalMinutes >= 5;
                double baseline = settings.IdleBaselineW;
                var latestDischarge = Latest?.Discharging == true ? AvgDischargeW : 0;

                var (sample, list, info) = await Task.Run(() =>
                {
                    var s = sensors.Read();
                    // Read the meter every tick, even with the Apps tab closed, so the idle floor keeps learning.
                    var cpu = meter?.Read();
                    double floorW = cpu != null ? floor.Update(DateTime.Now, Math.Max(0, cpu.PackageW - cpu.GpuW)) : 0;
                    AppsReport? l = null;
                    if (track)
                    {
                        if (!wasTracking) procs.Reset();
                        double battery = s.Discharging ? (latestDischarge > 0 ? latestDischarge : s.DischargeW) : 0;
                        l = procs.Sample(battery, baseline, cpu, floorW);
                        if (l != null) l.FloorSettling = floor.Span < TimeSpan.FromMinutes(1);
                    }
                    wasTracking = track;
                    var i = needInfo ? sensors.ReadInfo(settings) : null;
                    return (s, l, i);
                });

                Latest = sample;
                Live.Add(sample);
                var cutoff = DateTime.Now.AddMinutes(-15);
                Live.RemoveAll(s => s.Time < cutoff);

                if (info != null) { Info = info; lastInfo = DateTime.Now; InfoReady?.Invoke(info); }

                if ((sample.Time - lastLog).TotalSeconds >= 9.5 && sample.HasBattery)
                {
                    lastLog = sample.Time;
                    History.Append(sample);
                }

                SampleReady?.Invoke(sample);
                if (list != null) ProcessesReady?.Invoke(list);
            }
            catch (Exception ex) { Log.Write(ex); }

            int seconds = Math.Max(1, IsFast() ? settings.FastIntervalSec : settings.SlowIntervalSec);
            wake = new CancellationTokenSource();
            try { await Task.Delay(TimeSpan.FromSeconds(seconds), wake.Token); }
            catch (TaskCanceledException) { }
        }
    }
}
