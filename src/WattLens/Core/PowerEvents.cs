using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;

namespace WattLens;

/// <summary>A plug or unplug, from Windows' own Kernel-Power event 105 log.</summary>
public sealed record PlugEvent(DateTime T, bool AcOnline, double RemainingWh, double FullWh)
{
    public double Pct => FullWh > 0 ? Math.Clamp(RemainingWh / FullWh * 100, 0, 100) : 0;
}

public sealed class PlugSession
{
    public DateTime Start { get; init; }
    public DateTime End { get; init; }
    public bool Ongoing { get; init; }
    public bool OnAC { get; init; }
    public double StartPct { get; init; }
    public double EndPct { get; init; }
    public double StartWh { get; init; }
    public double EndWh { get; init; }

    double Hours => Math.Max((End - Start).TotalHours, 1e-6);
    public double AvgW => Math.Abs(EndWh - StartWh) / Hours;

    public string WhenText => Start.Date == DateTime.Today ? "Today " + Start.ToString("HH:mm")
                            : Start.Date == DateTime.Today.AddDays(-1) ? "Yesterday " + Start.ToString("HH:mm")
                            : Start.ToString("MMM d HH:mm");
    public string KindText => OnAC ? "⚡ Plugged in" : "🔋 On battery";
    public string DurationText => Fmt.Dur(End - Start) + (Ongoing ? " (now)" : "");
    public string ChangeText => $"{StartPct:0}% → {EndPct:0}%";
    public string RateText
    {
        get
        {
            if ((End - Start).TotalMinutes < 5) return "";
            if (OnAC) return EndWh > StartWh + 0.3 ? $"+{EndWh - StartWh:0.0} Wh · avg {AvgW:0.0} W in" : "no net charge";
            return EndWh < StartWh - 0.3 ? $"−{StartWh - EndWh:0.0} Wh · avg {AvgW:0.0} W (incl. sleep)" : "almost no drain";
        }
    }
}

public static class PowerEvents
{
    /// <summary>When set, events come from here instead of the Windows event log.</summary>
    internal static Func<List<PlugEvent>>? Override { get; set; }

    public static List<PlugEvent> Load()
    {
        if (Override != null) return Override();
        var list = new List<PlugEvent>();
        try
        {
            var query = new EventLogQuery("System", PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=105)]]");
            using var reader = new EventLogReader(query);
            for (var e = reader.ReadEvent(); e != null; e = reader.ReadEvent())
            {
                using (e)
                {
                    try
                    {
                        var p = e.Properties;
                        if (p.Count < 3 || e.TimeCreated is not DateTime t) continue;
                        bool ac = Convert.ToBoolean(p[0].Value);
                        double rem = Convert.ToDouble(p[1].Value) / 1000.0;
                        double full = Convert.ToDouble(p[2].Value) / 1000.0;
                        list.Add(new PlugEvent(t, ac, rem, full));
                    }
                    catch { /* malformed record */ }
                }
            }
        }
        catch (Exception ex) { Log.Write(ex); }

        return Dedupe(list);
    }

    /// <summary>Windows sometimes logs the same state twice in a row; keep the first of each run.</summary>
    internal static List<PlugEvent> Dedupe(IEnumerable<PlugEvent> events)
    {
        var deduped = new List<PlugEvent>();
        foreach (var e in events.OrderBy(e => e.T))
            if (deduped.Count == 0 || deduped[^1].AcOnline != e.AcOnline) deduped.Add(e);
        return deduped;
    }

    public static List<PlugSession> Sessions(List<PlugEvent> ev, Sample? now)
    {
        var result = new List<PlugSession>();
        for (int i = 0; i < ev.Count; i++)
        {
            var a = ev[i];
            bool last = i == ev.Count - 1;
            if (last && now == null) break;
            var endT = last ? now!.Time : ev[i + 1].T;
            double endWh = last ? now!.RemainingWh : ev[i + 1].RemainingWh;
            double endFull = last ? now!.FullWh : ev[i + 1].FullWh;
            double endPct = last ? now!.Percent : (endFull > 0 ? endWh / endFull * 100 : 0);
            result.Add(new PlugSession
            {
                Start = a.T, End = endT, Ongoing = last, OnAC = a.AcOnline,
                StartPct = a.Pct, EndPct = endPct, StartWh = a.RemainingWh, EndWh = endWh,
            });
        }
        result.Reverse();
        return result;
    }
}
