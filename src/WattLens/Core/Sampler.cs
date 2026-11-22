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
    double TotalCpuPct { get; }
    List<ProcUsage>? Sample(double activeW);
}

/// <summary>Reads sensors on a background thread at a fast rate while something is on screen, slowly otherwise.</summary>
public sealed class Sampler
{
    readonly AppSettings settings;
    readonly ISensorSource sensors;
    readonly IProcessSource procs;
    public readonly HistoryStore History = new();
    public readonly List<Sample> Live = new();

    public event Action<Sample>? SampleReady;
    public event Action<List<ProcUsage>, double>? ProcessesReady;
    public event Action<BatteryInfo>? InfoReady;

    public Func<bool> IsFast { get; set; } = () => false;
    public bool TrackProcesses { get; set; }
    public Sample? Latest { get; private set; }
    public BatteryInfo Info { get; private set; } = new();

    DateTime lastLog = DateTime.MinValue, lastInfo = DateTime.MinValue;
    CancellationTokenSource? wake;

    public Sampler(AppSettings settings, ISensorSource? sensors = null, IProcessSource? procs = null)
    {
        this.settings = settings;
        this.sensors = sensors ?? new Sensors();
        this.procs = procs ?? new ProcessTracker();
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
                    List<ProcUsage>? l = null;
                    if (track)
                    {
                        double active = s.Discharging ? Math.Max(0, (latestDischarge > 0 ? latestDischarge : s.DischargeW) - baseline) : 0;
                        l = procs.Sample(active);
                    }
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
                if (list != null) ProcessesReady?.Invoke(list, procs.TotalCpuPct);
            }
            catch (Exception ex) { Log.Write(ex); }

            int seconds = Math.Max(1, IsFast() ? settings.FastIntervalSec : settings.SlowIntervalSec);
            wake = new CancellationTokenSource();
            try { await Task.Delay(TimeSpan.FromSeconds(seconds), wake.Token); }
            catch (TaskCanceledException) { }
        }
    }
}
