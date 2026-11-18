using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WattLens;

public sealed class AppSettings
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WattLens");
    static string FilePath => Path.Combine(Folder, "settings.json");

    public int FastIntervalSec { get; set; } = 2;
    public int SlowIntervalSec { get; set; } = 10;
    public bool ShowMiniMeter { get; set; }
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    public bool AlertHighDrain { get; set; } = true;
    public double HighDrainW { get; set; } = 12;
    public bool AlertChargeLimit { get; set; }
    public int ChargeLimitPct { get; set; } = 80;
    public bool AlertLowBattery { get; set; } = true;
    public int LowBatteryPct { get; set; } = 15;
    public bool AlertHot { get; set; } = true;
    public double HotC { get; set; } = 85;
    public double IdleBaselineW { get; set; } = 3.5;
    public double? DesignWhOverride { get; set; }
    public int HistoryDays { get; set; } = 30;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch (Exception ex) { Log.Write(ex); }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write(ex); }
    }
}

public static class Log
{
    public static void Write(object msg)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.AppendAllText(Path.Combine(AppSettings.Folder, "log.txt"), $"{DateTime.Now:s} {msg}\n");
        }
        catch { }
    }
}

public static class Fmt
{
    public static string W(double w) => Math.Abs(w) >= 10 ? Math.Abs(w).ToString("0") : Math.Abs(w).ToString("0.0");

    public static string Dur(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return "<1m";
        if (t.TotalHours < 1) return $"{(int)t.TotalMinutes}m";
        if (t.TotalHours > 99) return "99h+";
        return $"{(int)t.TotalHours}h {t.Minutes:00}m";
    }

    public static string Hours(double h) => double.IsFinite(h) && h > 0 ? Dur(TimeSpan.FromHours(h)) : "--";
}

public sealed record PowerPlan(string Guid, string Name, bool Active)
{
    public override string ToString() => Name;
}

public static class PowerPlans
{
    static string Run(string args)
    {
        var psi = new ProcessStartInfo("powercfg", args)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        return output;
    }

    public static List<PowerPlan> List()
    {
        try
        {
            return Regex.Matches(Run("/list"), @"GUID:\s*([0-9a-fA-F-]{36})\s+\((.+?)\)(\s*\*)?")
                .Select(m => new PowerPlan(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Success))
                .ToList();
        }
        catch (Exception ex) { Log.Write(ex); return new List<PowerPlan>(); }
    }

    public static void SetActive(string guid)
    {
        try { Run("/setactive " + guid); } catch (Exception ex) { Log.Write(ex); }
    }
}

public static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("WattLens") != null; }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue("WattLens", $"\"{Environment.ProcessPath}\" --tray");
        else k.DeleteValue("WattLens", false);
    }
}

public sealed class ProcUsage
{
    public string Name { get; init; } = "";
    public int Count { get; init; }
    public double CpuPct { get; init; }
    public double EstW { get; init; }
    public double BarWidth { get; set; }
    public string CountText => Count > 1 ? $"×{Count}" : "";
    public string CpuText => CpuPct.ToString("0.0") + "%";
    public string EstText => EstW >= 0.05 ? "~" + EstW.ToString("0.0") + " W" : "--";
}

/// <summary>Per-app CPU share over the sampling interval, used to split battery drain between apps.</summary>
public sealed class ProcessTracker
{
    Dictionary<int, (string Name, TimeSpan Cpu)> prev = new();
    DateTime prevTime = DateTime.MinValue;
    public double TotalCpuPct { get; private set; }

    public List<ProcUsage>? Sample(double activeW)
    {
        var now = DateTime.UtcNow;
        var cur = new Dictionary<int, (string, TimeSpan)>();
        var counts = new Dictionary<string, int>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0) continue;
                try
                {
                    var name = p.ProcessName;
                    counts[name] = counts.GetValueOrDefault(name) + 1;
                    cur[p.Id] = (name, p.TotalProcessorTime);
                }
                catch { /* protected process */ }
            }
        }

        List<ProcUsage>? result = null;
        if (prevTime != DateTime.MinValue)
        {
            double capacity = (now - prevTime).TotalSeconds * Environment.ProcessorCount;
            var agg = new Dictionary<string, double>();
            foreach (var (pid, (name, cpu)) in cur)
            {
                if (!prev.TryGetValue(pid, out var old) || old.Name != name) continue;
                double d = (cpu - old.Cpu).TotalSeconds;
                if (d > 0) agg[name] = agg.GetValueOrDefault(name) + d;
            }
            double total = agg.Values.Sum();
            TotalCpuPct = capacity > 0 ? total / capacity * 100 : 0;
            result = agg
                .Select(kv => new ProcUsage
                {
                    Name = kv.Key,
                    Count = counts.GetValueOrDefault(kv.Key, 1),
                    CpuPct = capacity > 0 ? kv.Value / capacity * 100 : 0,
                    EstW = total > 0 ? activeW * kv.Value / total : 0,
                })
                .OrderByDescending(u => u.CpuPct)
                .Take(15)
                .ToList();
        }
        prev = cur;
        prevTime = now;
        return result;
    }
}

public sealed record HistPoint(DateTime T, double Pct, double NetW, bool Online, double? TempC, double RemainingWh);

public sealed class Session
{
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    public bool OnAC { get; set; }
    public double StartPct { get; set; }
    public double EndPct { get; set; }
    public double AvgW { get; set; }
    public double? FullRuntimeH { get; set; }

    public string WhenText => Start.Date == DateTime.Today ? Start.ToString("HH:mm") : Start.ToString("ddd HH:mm");
    public string KindText => OnAC ? "Plugged in" : "On battery";
    public string DurationText => Fmt.Dur(End - Start);
    public string ChangeText => $"{StartPct:0}% → {EndPct:0}%";
    public string AvgText => OnAC ? $"{AvgW:0.0} W into battery" : $"{AvgW:0.0} W avg draw";
    public string ProjText => !OnAC && FullRuntimeH is double h ? $"≈ {Fmt.Hours(h)} per full charge" : "";
}

public sealed class HistoryStore
{
    public static readonly string Dir = Path.Combine(AppSettings.Folder, "history");
    const string Header = "time,percent,net_w,on_ac,max_temp_c,remaining_wh";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public void Append(Sample s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string file = Path.Combine(Dir, s.Time.ToString("yyyy-MM-dd", Inv) + ".csv");
            string line = string.Join(",",
                s.Time.ToString("yyyy-MM-ddTHH:mm:ss", Inv),
                s.Percent.ToString("0.#", Inv),
                s.NetW.ToString("0.##", Inv),
                s.PowerOnline ? "1" : "0",
                s.MaxTempC?.ToString("0.#", Inv) ?? "",
                s.RemainingWh.ToString("0.##", Inv));
            File.AppendAllText(file, (File.Exists(file) ? "" : Header + "\n") + line + "\n");
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    public List<HistPoint> Load(DateTime from)
    {
        var pts = new List<HistPoint>();
        for (var day = from.Date; day <= DateTime.Today; day = day.AddDays(1))
        {
            string file = Path.Combine(Dir, day.ToString("yyyy-MM-dd", Inv) + ".csv");
            if (!File.Exists(file)) continue;
            string[] lines;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var sr = new StreamReader(fs);
                lines = sr.ReadToEnd().Split('\n');
            }
            catch { continue; }
            foreach (var line in lines)
            {
                var f = line.Trim().Split(',');
                if (f.Length < 6 || !DateTime.TryParse(f[0], Inv, DateTimeStyles.None, out var t) || t < from) continue;
                double.TryParse(f[1], NumberStyles.Float, Inv, out var pct);
                double.TryParse(f[2], NumberStyles.Float, Inv, out var w);
                double.TryParse(f[5], NumberStyles.Float, Inv, out var rem);
                double? temp = double.TryParse(f[4], NumberStyles.Float, Inv, out var tc) ? tc : null;
                pts.Add(new HistPoint(t, pct, w, f[3] == "1", temp, rem));
            }
        }
        return pts;
    }

    public void Prune(int days)
    {
        try
        {
            if (!Directory.Exists(Dir)) return;
            var cutoff = DateTime.Today.AddDays(-Math.Max(1, days));
            foreach (var f in Directory.GetFiles(Dir, "*.csv"))
                if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", Inv, DateTimeStyles.None, out var d) && d < cutoff)
                    File.Delete(f);
        }
        catch (Exception ex) { Log.Write(ex); }
    }

    public static List<Session> Sessions(List<HistPoint> pts, double fullWh)
    {
        var list = new List<Session>();
        Session? cur = null;
        HistPoint? prev = null;
        double sumW = 0, sumT = 0;

        void Close()
        {
            if (cur == null || prev == null) return;
            cur.End = prev.T;
            cur.EndPct = prev.Pct;
            cur.AvgW = sumT > 0 ? sumW / sumT : 0;
            if (!cur.OnAC && cur.AvgW > 0.3 && fullWh > 0) cur.FullRuntimeH = fullWh / cur.AvgW;
            if ((cur.End - cur.Start).TotalMinutes >= 3) list.Add(cur);
        }

        foreach (var p in pts)
        {
            bool split = prev == null || p.Online != prev.Online || (p.T - prev.T).TotalMinutes > 5;
            if (split)
            {
                Close();
                cur = new Session { Start = p.T, OnAC = p.Online, StartPct = p.Pct };
                sumW = sumT = 0;
            }
            else
            {
                double dt = (p.T - prev!.T).TotalSeconds;
                sumW += Math.Abs(p.NetW) * dt;
                sumT += dt;
            }
            prev = p;
        }
        Close();
        list.Reverse();
        return list;
    }
}

public sealed class Alerts
{
    DateTime highSince = DateTime.MinValue, lastDrain = DateTime.MinValue, lastHot = DateTime.MinValue;
    bool chargeNotified, lowNotified;

    public List<(string Title, string Body)> Check(Sample s, double avgDischargeW, AppSettings c)
    {
        var outList = new List<(string, string)>();
        var now = DateTime.Now;

        if (c.AlertHighDrain && s.Discharging && avgDischargeW >= c.HighDrainW)
        {
            if (highSince == DateTime.MinValue) highSince = now;
            if ((now - highSince).TotalMinutes >= 2 && (now - lastDrain).TotalMinutes >= 15)
            {
                lastDrain = now;
                string full = s.FullWh > 0 ? $" At this rate a full charge lasts about {Fmt.Hours(s.FullWh / avgDischargeW)}." : "";
                outList.Add(("High battery drain", $"Using {avgDischargeW:0.0} W for over 2 minutes.{full} Open WattLens → Apps to see what's busy."));
            }
        }
        else highSince = DateTime.MinValue;

        if (c.AlertChargeLimit && s.Charging && s.Percent >= c.ChargeLimitPct && !chargeNotified)
        {
            chargeNotified = true;
            outList.Add(("Charge limit reached", $"Battery is at {s.Percent:0}%. Unplugging around {c.ChargeLimitPct}% reduces long-term wear."));
        }
        if (!s.PowerOnline) chargeNotified = false;

        if (c.AlertLowBattery && s.Discharging && s.Percent <= c.LowBatteryPct && !lowNotified)
        {
            lowNotified = true;
            string left = avgDischargeW > 0 ? $" About {Fmt.Hours(s.RemainingWh / avgDischargeW)} left at {avgDischargeW:0.0} W." : "";
            outList.Add(("Battery low", $"{s.Percent:0}% remaining.{left}"));
        }
        if (s.PowerOnline) lowNotified = false;

        if (c.AlertHot && s.Hottest is { } hot && hot.Celsius >= c.HotC && (now - lastHot).TotalMinutes >= 10)
        {
            lastHot = now;
            outList.Add(("Running hot", $"Sensor {hot.Name} is at {hot.Celsius:0}°C. Heavy load or a blocked vent can cause throttling."));
        }
        return outList;
    }
}
