using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace WattLens;

public sealed class ThermalRow
{
    public string Name { get; init; } = "";
    public string TempText { get; init; } = "";
    public double BarWidth { get; init; }
    public Brush BarBrush { get; init; } = Theme.Good;
    public string LimitText { get; init; } = "";
    public Brush LimitBrush { get; init; } = Theme.Muted;
    public double RowOpacity { get; init; } = 1;
}

public partial class MainWindow : Window
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    readonly Sampler sampler;
    int historyHours = 24;
    DateTime lastHistoryLoad = DateTime.MinValue;
    bool loadingPlans;

    public MainWindow(Sampler sampler)
    {
        InitializeComponent();
        this.sampler = sampler;
        sampler.SampleReady += OnSample;
        sampler.InfoReady += ShowInfo;
        sampler.ProcessesReady += OnProcesses;
        IsVisibleChanged += (_, _) =>
        {
            UpdateTracking();
            if (IsVisible && sampler.Latest is { } s) { OnSample(s); ShowInfo(sampler.Info); LoadPlans(); }
        };

        LiveChart.AxisLabel = v => v.ToString("0.#");
        LiveChart.HoverLabel = v => v > 0 ? $"{v:0.0} W charging" : v < 0 ? $"{-v:0.0} W draw" : "0 W";
        AdSessionW.HoverLabel = LiveChart.HoverLabel;
        AdSessionW.EmptyText = "Not charging";
        AdSessionPct.PositiveBrush = Theme.Good;
        AdSessionPct.AxisLabel = v => v.ToString("0") + "%";
        AdSessionPct.HoverLabel = v => v.ToString("0") + "%";
        AdSessionPct.EmptyText = "";
        HistWatts.AxisLabel = LiveChart.AxisLabel;
        HistWatts.HoverLabel = LiveChart.HoverLabel;
        TempChart.PositiveBrush = Theme.Hot;
        TempChart.AxisLabel = v => v.ToString("0") + "°";
        TempChart.HoverLabel = v => v.ToString("0.0") + " °C";
        HistPct.PositiveBrush = Theme.Good;
        HistPct.AxisLabel = v => v.ToString("0") + "%";
        HistPct.HoverLabel = v => v.ToString("0") + "%";

        LoadSettingsUi();
        LoadPlans();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int on = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, sizeof(int)); // dark title bar
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.Exiting) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    void UpdateTracking() => sampler.TrackProcesses = IsVisible && Tabs.SelectedItem == AppsTab;

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs) return;
        UpdateTracking();
        if (Tabs.SelectedItem == HistoryTab) LoadHistory();
        if (Tabs.SelectedItem == AppsTab) sampler.WakeNow();
        if (Tabs.SelectedIndex == 2 || Tabs.SelectedItem == AdapterTab) _ = LoadPlugEvents();
        if (Tabs.SelectedItem == AdapterTab && sampler.Latest is { } s) UpdateAdapter(s, force: true);
    }

    // ---------- adapter ----------
    List<PlugEvent>? plugEvents;
    DateTime lastPlugLoad = DateTime.MinValue, lastChargeStats = DateTime.MinValue;
    bool plugLoading;
    int plugShown = 25;
    double? peakChargeW, typicalChargeW;
    List<HistPoint> sessionHistory = new();

    async System.Threading.Tasks.Task LoadPlugEvents(bool force = false)
    {
        if (plugLoading || (!force && plugEvents != null && (DateTime.Now - lastPlugLoad).TotalMinutes < 2)) return;
        plugLoading = true;
        try
        {
            plugEvents = await System.Threading.Tasks.Task.Run(PowerEvents.Load);
            lastPlugLoad = DateTime.Now;
            ShowCapacityHistory();
            ShowPlugHistory();
            if (sampler.Latest is { } s) UpdateAdapter(s, force: true);
        }
        finally { plugLoading = false; }
    }

    void ShowCapacityHistory()
    {
        if (plugEvents == null) return;
        var pts = plugEvents.Where(e => e.FullWh > 0).Select(e => (e.T, e.FullWh)).ToList();
        if (pts.Count == 0) { CapHistSub.Text = "Windows hasn't logged any capacity readings."; return; }
        var from = pts[0].T;
        CapChart.PositiveBrush = Theme.Good;
        CapChart.AxisLabel = v => v.ToString("0.#");
        CapChart.HoverLabel = v => $"{v:0.00} Wh";
        CapChart.SetData(pts, from, DateTime.Now);
        double first = pts[0].FullWh, last = pts[^1].FullWh;
        double? design = sampler.Info.DesignWh;
        string trend = Math.Abs(first - last) < 0.2 ? "unchanged" : last < first ? $"down {first - last:0.0} Wh" : $"up {last - first:0.0} Wh (normal recalibration)";
        CapHistSub.Text = $"{pts.Count} readings since {from:MMM d, yyyy}: {first:0.0} → {last:0.0} Wh, {trend}" +
                          (design is double d ? $". Design capacity: {d:0.0} Wh." : ".");
    }

    void ShowPlugHistory()
    {
        if (plugEvents == null) return;
        var sessions = PowerEvents.Sessions(plugEvents, sampler.Latest);
        PlugList.ItemsSource = sessions.Take(plugShown).ToList();
        PlugMore.Visibility = sessions.Count > plugShown ? Visibility.Visible : Visibility.Collapsed;
        if (sessions.Count == 0) { PlugSub.Text = "Windows hasn't logged any plug or unplug events."; return; }

        var since = plugEvents[0].T;
        int plugs = plugEvents.Count(e => e.AcOnline);
        // Long unplugged stretches are mostly shutdown/hibernate, which would drag the average toward zero.
        // Use the median of normal-length sessions instead.
        var rates = sessions.Where(x => !x.OnAC && !x.Ongoing && (x.End - x.Start).TotalMinutes >= 20 && (x.End - x.Start).TotalHours <= 10 && x.StartWh - x.EndWh > 1)
                            .Select(x => x.AvgW).OrderBy(x => x).ToList();
        string avg = "";
        if (rates.Count >= 3)
        {
            double med = rates[rates.Count / 2];
            double full = sampler.Latest?.FullWh ?? 0;
            avg = $" Typical battery session: {med:0.0} W average (median of {rates.Count}, sleep included)" +
                  (full > 0 ? $", about {Fmt.Hours(full / med)} per full charge." : ".");
        }
        PlugSub.Text = $"Plugged in {plugs} times since {since:MMM d}.{avg}";
    }

    void PlugMore_Click(object sender, RoutedEventArgs e) { plugShown += 50; ShowPlugHistory(); }

    void UpdateAdapter(Sample s, bool force = false)
    {
        // Connection and live power
        var lastEvent = plugEvents?.LastOrDefault();
        if (s.PowerOnline)
        {
            AdConn.Text = "Connected"; AdConn.Foreground = Theme.Charge;
            AdConnSub.Text = lastEvent is { AcOnline: true } ? $"since {lastEvent.T:HH:mm} ({Fmt.Dur(DateTime.Now - lastEvent.T)}), plugged in at {lastEvent.Pct:0}%" : "plugged in";
        }
        else
        {
            AdConn.Text = "Not connected"; AdConn.Foreground = Theme.Muted;
            AdConnSub.Text = lastEvent is { AcOnline: false } ? $"unplugged at {lastEvent.T:HH:mm} ({Fmt.Dur(DateTime.Now - lastEvent.T)} ago) at {lastEvent.Pct:0}%" : "running on battery";
        }

        AdPower.Text = s.Charging ? $"{s.ChargeW:0.0} W" : "0 W";
        AdPower.Foreground = s.Charging ? Theme.Charge : Theme.Text;
        AdPowerSub.Text = s.Charging ? $"{s.Volts:0.00} V at the battery · {(s.Volts > 0 ? s.ChargeW / s.Volts : 0):0.00} A"
                        : s.PowerOnline ? (s.OnHold ? $"charge on hold at {s.Percent:0}% (inferred)" : "battery full")
                        : "not charging";

        // Charging speed from everything WattLens has recorded (refreshed every minute)
        if (force || (DateTime.Now - lastChargeStats).TotalSeconds > 60)
        {
            lastChargeStats = DateTime.Now;
            var hist = sampler.History.Load(DateTime.Now.AddDays(-30));
            var charging = hist.Where(p => p.NetW > 0.5).ToList();
            var live = sampler.Live.Where(x => x.Charging).ToList();
            var all = charging.Select(p => (p.NetW, p.Pct)).Concat(live.Select(x => (x.ChargeW, x.Percent))).ToList();
            peakChargeW = all.Count > 0 ? all.Max(x => x.Item1) : null;
            // Below ~80% the battery accepts as much as the charger offers, so that's where the charger shows its speed.
            var bulk = all.Where(x => x.Item2 < 80).Select(x => x.Item1).OrderBy(x => x).ToList();
            typicalChargeW = bulk.Count >= 3 ? bulk[(int)(bulk.Count * 0.75)] : null;

            if (lastEvent is { AcOnline: true } && s.PowerOnline)
                sessionHistory = hist.Where(p => p.T >= lastEvent.T).ToList();
            else sessionHistory.Clear();
        }

        double? speed = typicalChargeW ?? peakChargeW;
        if (speed is double sp)
        {
            (string label, Brush brush, string note) = sp >= 25 ? ("Fast", Theme.Good, "full-speed charger")
                : sp >= 12 ? ("Moderate", Theme.Warn, "lower-wattage charger, or a warm/nearly full battery")
                : ("Slow", Theme.Bad, "likely a phone charger, low-power USB-C charger or limiting cable");
            AdSpeed.Text = label; AdSpeed.Foreground = brush;
            AdSpeedSub.Text = $"peak {peakChargeW:0.0} W into the battery" +
                              (typicalChargeW is double t ? $", typically {t:0} W below 80%" : "") + $": {note}. The charger supplies at least this much.";
        }
        else
        {
            AdSpeed.Text = "--"; AdSpeed.Foreground = Theme.Text;
            AdSpeedSub.Text = "Plug in below 80% and WattLens will measure how fast this charger works.";
        }

        // Current session charts
        if (lastEvent is { AcOnline: true } && s.PowerOnline)
        {
            var from = lastEvent.T;
            var pts = sessionHistory.Select(p => (p.T, p.NetW, p.Pct))
                .Concat(sampler.Live.Where(x => x.Time > (sessionHistory.Count > 0 ? sessionHistory[^1].T : from)).Select(x => (x.Time, x.NetW, x.Percent)))
                .ToList();
            var to = DateTime.Now;
            if ((to - from).TotalMinutes < 5) from = to.AddMinutes(-5);
            AdSessionW.SetData(pts.Select(p => (p.Item1, p.Item2)).ToList(), from, to);
            AdSessionPct.SetData(pts.Select(p => (p.Item1, p.Item3)).ToList(), from, to);
            double gained = s.RemainingWh - lastEvent.RemainingWh;
            AdSessionTitle.Text = "This charge session";
            AdSessionSub.Text = $"Plugged in {Fmt.Dur(DateTime.Now - lastEvent.T)} ago: {lastEvent.Pct:0}% → {s.Percent:0}%, {Math.Max(0, gained):0.0} Wh added." +
                                (s.Charging && s.FullWh > 0 && s.ChargeW > 0 ? $" Full in about {Fmt.Hours((s.FullWh - s.RemainingWh) / s.ChargeW)} at the current rate." : "");
        }
        else
        {
            AdSessionTitle.Text = "This charge session";
            AdSessionSub.Text = "Not plugged in. The charge curve appears here while charging.";
            AdSessionW.SetData(Array.Empty<(DateTime, double)>(), DateTime.Now.AddMinutes(-15), DateTime.Now);
            AdSessionPct.SetData(Array.Empty<(DateTime, double)>(), DateTime.Now.AddMinutes(-15), DateTime.Now);
        }
    }

    // ---------- live sample ----------
    void OnSample(Sample s)
    {
        if (!IsVisible) return;
        double avg = sampler.AvgDischargeW;
        UpdatePower(s, avg);
        UpdateThermal(s);
        UpdateCharger(s);
        if (Tabs.SelectedItem == HistoryTab && (DateTime.Now - lastHistoryLoad).TotalSeconds > 60) LoadHistory();
        if (Tabs.SelectedItem == AdapterTab)
        {
            // A plug/unplug since the last log read means new events to show.
            if (plugEvents != null && plugEvents.Count > 0 && plugEvents[^1].AcOnline != s.PowerOnline) _ = LoadPlugEvents(force: true);
            UpdateAdapter(s);
        }
    }

    void UpdatePower(Sample s, double avg)
    {
        if (!s.HasBattery)
        {
            BigState.Text = "NO BATTERY DETECTED";
            BigWatts.Text = "--";
            return;
        }

        if (s.Charging)
        {
            BigState.Text = "CHARGING · POWER GOING INTO THE BATTERY";
            BigArrow.Text = "▲"; BigArrow.Foreground = Theme.Charge;
            BigWatts.Text = Fmt.W(s.ChargeW); BigWatts.Foreground = Theme.Charge;
            BigSub.Text = "The laptop's own use while plugged in isn't included. Windows only reports what reaches the battery.";
        }
        else if (s.PowerOnline)
        {
            BigState.Text = s.OnHold ? "PLUGGED IN · CHARGE ON HOLD (INFERRED)" : "PLUGGED IN · BATTERY FULL";
            BigArrow.Text = "●"; BigArrow.Foreground = Theme.Muted;
            BigWatts.Text = "0"; BigWatts.Foreground = Theme.Text;
            BigSub.Text = s.OnHold
                ? $"The charger is connected but the battery isn't charging at {s.Percent:0}%. This is usually Surface Battery Limit or Windows Smart Charging protecting the battery."
                : "Running on the charger. The battery isn't being used.";
        }
        else
        {
            double w = avg > 0 ? avg : s.DischargeW;
            BigState.Text = "ON BATTERY · POWER DRAWN FROM THE BATTERY";
            BigArrow.Text = "▼"; BigArrow.Foreground = Theme.Drain;
            BigWatts.Text = Fmt.W(w); BigWatts.Foreground = Theme.ForDrain(w);
            string verdict = w < 7 ? "Light use: typical for browsing or documents." : w < 11 ? "Moderate use." : "Heavy use. Check the Apps tab for what's busy.";
            BigSub.Text = $"1-minute average. Right now: {s.DischargeW:0.0} W. {verdict}";
        }

        PctText.Text = $"{s.Percent:0}%";
        PctSub.Text = s.Charging ? "charging" : s.PowerOnline ? (s.OnHold ? "on hold" : "plugged in") : "discharging";

        if (s.Discharging)
        {
            double w = avg > 0 ? avg : s.DischargeW;
            TimeLabel.Text = "TIME LEFT";
            TimeText.Text = Fmt.Hours(s.RemainingWh / w);
            TimeSub.Text = s.FullWh > 0 ? $"a full charge lasts {Fmt.Hours(s.FullWh / w)} at this rate" : "";
        }
        else if (s.Charging)
        {
            TimeLabel.Text = "TIME TO FULL";
            TimeText.Text = s.FullWh > 0 ? "~" + Fmt.Hours((s.FullWh - s.RemainingWh) / s.ChargeW) : "--";
            TimeSub.Text = "charging slows near 100%, so this runs long";
        }
        else { TimeLabel.Text = "TIME LEFT"; TimeText.Text = "--"; TimeSub.Text = "on the charger"; }

        WhText.Text = $"{s.RemainingWh:0.0} Wh";
        WhSub.Text = s.FullWh > 0 ? $"of {s.FullWh:0.0} Wh when full" : "";

        if (s.Hottest is { } hot)
        {
            TempText.Text = $"{hot.Celsius:0.0}°C";
            TempText.Foreground = Theme.ForTemp(hot.Celsius);
            TempSub.Text = $"{hot.Name} · {s.Thermals.Count(t => t.Plausible)} sensors";
        }
        else { TempText.Text = "--"; TempSub.Text = "no sensors"; }

        var now = DateTime.Now;
        LiveChart.SetData(sampler.Live.Select(x => (x.Time, x.NetW)).ToList(), now.AddMinutes(-15), now);
        TempChart.SetData(sampler.Live.Where(x => x.MaxTempC != null).Select(x => (x.Time, x.MaxTempC!.Value)).ToList(), now.AddMinutes(-15), now);
    }

    void UpdateThermal(Sample s)
    {
        ThermalList.ItemsSource = s.Thermals.Select(t => new ThermalRow
        {
            Name = t.Name,
            TempText = t.Plausible ? $"{t.Celsius:0.0}°C" : "--",
            BarWidth = t.Plausible ? Math.Clamp(t.Celsius / 100.0, 0.02, 1) * 360 : 0,
            BarBrush = Theme.ForTemp(t.Celsius),
            LimitText = !t.Plausible ? "excluded: impossible value"
                      : t.PassiveLimit < 100 ? $"throttled to {t.PassiveLimit}%"
                      : "no throttling",
            LimitBrush = t.Plausible && t.PassiveLimit < 100 ? Theme.Bad : Theme.Muted,
            RowOpacity = t.Plausible ? 1 : 0.45,
        }).ToList();
    }

    void UpdateCharger(Sample s)
    {
        AcText.Text = s.PowerOnline ? "Yes" : "No, running on battery";
        ChargeText.Text = s.Charging ? $"{s.ChargeW:0.0} W" : "0 W";
        ChargeStateText.Text = s.Charging ? "Charging"
            : s.PowerOnline ? (s.OnHold ? $"Holding at {s.Percent:0}% (inferred: plugged in but not charging)" : "Full")
            : "Discharging";
        VoltText.Text = s.Volts > 0 ? $"{s.Volts:0.00} V" : "--";
    }

    void ShowInfo(BatteryInfo i)
    {
        if (i.HealthPct is double h)
        {
            HealthText.Text = $"{h:0}%";
            HealthText.Foreground = h >= 80 ? Theme.Good : h >= 65 ? Theme.Warn : Theme.Bad;
            HealthSub.Text = h >= 80 ? "Good. No replacement needed." : h >= 65 ? "Noticeably worn." : "Worn. Consider a replacement.";
        }
        else { HealthText.Text = "--"; HealthSub.Text = "Design capacity unknown. Enter it in Settings."; }

        CycleText.Text = i.Cycles?.ToString() ?? "--";
        CycleSub.Text = i.Cycles is int c ? (c < 300 ? "Low. Plenty of life left." : c < 800 ? "Moderate." : "High.") : "not reported";

        CapText.Text = i.FullWh is double f ? $"{f:0.0} Wh" : "--";
        CapSub.Text = i.FullWh is double f2 && i.DesignWh is double d ? $"{Math.Max(0, d - f2):0.0} Wh lost to wear" : "";

        ModelText.Text = string.IsNullOrEmpty(i.Model) ? "--" : i.Model;
        BatNameText.Text = string.Join(" · ", new[] { i.Manufacturer, i.Device }.Where(x => !string.IsNullOrEmpty(x))) is { Length: > 0 } n ? n : "--";
        DesignText.Text = i.DesignWh is double dw ? $"{dw:0.0} Wh, {i.DesignSource}" : i.DesignSource;
        ChemText.Text = string.IsNullOrEmpty(i.Chemistry) ? "--" : i.Chemistry;
    }

    void OnProcesses(AppsReport r)
    {
        if (!IsVisible) return;
        var list = r.Apps;
        double max = list.Count > 0 ? Math.Max(1, list.Max(p => p.CpuPct)) : 1;
        foreach (var p in list) p.BarWidth = Math.Max(2, p.CpuPct / max * 200);
        AppList.ItemsSource = list;
        AppsEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppsEmpty.Text = "Nothing is using measurable CPU.";

        var s = r.Split;
        string W(double w) => w.ToString("0.0") + " W";
        bool onBattery = s.BatteryW != null;
        CpuTotalText.Text = $"Total CPU {r.TotalCpuPct:0.0}%" + (s.BatteryW is double b ? $" · battery draw {b:0.0} W" : " · plugged in");

        if (r.Measured)
        {
            SplitApps.Text = W(s.AppsW);
            SplitAppsSub.Text = r.FloorSettling ? "learning CPU idle…" : "CPU above idle";
            SplitIdle.Text = W(s.CpuIdleW);
            SplitGpu.Text = W(s.GpuW);
            SplitRest.Text = s.RestW is double rest ? W(rest) : "--";
            SplitRestSub.Text = onBattery ? "display, Wi-Fi, memory, board" : "only measurable on battery";
            AppsNote.Text = "CPU and graphics power are measured by the processor's own energy counters. " +
                            "Each app gets the CPU power above idle in proportion to its CPU time. " +
                            "Screen & rest is battery draw minus CPU power, so it only appears on battery. " +
                            "Screen, Wi-Fi and GPU use can't be traced to a single app.";
        }
        else
        {
            SplitApps.Text = onBattery ? W(s.AppsW) : "--";
            SplitAppsSub.Text = "estimated";
            SplitIdle.Text = SplitGpu.Text = "--";
            SplitRest.Text = s.RestW is double rest ? W(rest) : "--";
            SplitRestSub.Text = onBattery ? "idle baseline" : "only measurable on battery";
            AppsNote.Text = "This PC's processor has no energy counters, so app power is an estimate: " +
                            "(battery draw − idle baseline) split by each app's share of CPU time. " +
                            "Treat it as a ranking rather than a measurement. Estimates only appear on battery.";
        }
    }

    // ---------- history ----------
    void Range_Click(object sender, RoutedEventArgs e)
    {
        historyHours = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        LoadHistory();
    }

    void LoadHistory()
    {
        lastHistoryLoad = DateTime.Now;
        var to = DateTime.Now;
        var from = to.AddHours(-historyHours);
        var pts = sampler.History.Load(from);

        int bucket = historyHours <= 1 ? 1 : (int)Math.Ceiling(pts.Count / 900.0);
        var down = Downsample(pts, Math.Max(1, bucket));
        double gap = Math.Max(180, historyHours * 3600.0 / 900 * 2.5);
        HistWatts.GapSeconds = gap; HistPct.GapSeconds = gap;
        HistWatts.EmptyText = HistPct.EmptyText = "No history for this range yet";
        HistWatts.SetData(down.Select(p => (p.T, p.NetW)).ToList(), from, to);
        HistPct.SetData(down.Select(p => (p.T, p.Pct)).ToList(), from, to);
        HistTitle.Text = $"Power, last {(historyHours < 24 ? historyHours + " hour" + (historyHours > 1 ? "s" : "") : historyHours == 24 ? "24 hours" : "7 days")}";

        double batSec = 0, batWs = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double dt = (pts[i].T - pts[i - 1].T).TotalSeconds;
            if (dt > 180 || pts[i].Online) continue;
            batSec += dt; batWs += Math.Abs(pts[i].NetW) * dt;
        }
        HistSummary.Text = batSec > 60
            ? $"On battery {Fmt.Dur(TimeSpan.FromSeconds(batSec))} · average {batWs / batSec:0.0} W · {batWs / 3600:0.0} Wh used"
            : "No time on battery in this range.";

        var sessions = HistoryStore.Sessions(pts, sampler.Latest?.FullWh ?? 0).Take(40).ToList();
        SessionList.ItemsSource = sessions;
        SessionsEmpty.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal static List<HistPoint> Downsample(List<HistPoint> pts, int n)
    {
        if (n <= 1) return pts;
        var result = new List<HistPoint>();
        for (int i = 0; i < pts.Count; i += n)
        {
            var chunk = pts.Skip(i).Take(n).ToList();
            // Don't average across a plug/unplug or a long gap.
            int cut = 1;
            while (cut < chunk.Count && chunk[cut].Online == chunk[0].Online && (chunk[cut].T - chunk[cut - 1].T).TotalSeconds < 180) cut++;
            if (cut < chunk.Count) { i -= n - cut; chunk = chunk.Take(cut).ToList(); }
            result.Add(new HistPoint(chunk[chunk.Count / 2].T, chunk.Average(p => p.Pct), chunk.Average(p => p.NetW),
                chunk[0].Online, chunk.Max(p => p.TempC), chunk.Last().RemainingWh));
        }
        return result;
    }

    void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(sampler.History.Dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{sampler.History.Dir}\"") { UseShellExecute = true });
    }

    // ---------- power plans ----------
    public void LoadPlans()
    {
        loadingPlans = true;
        var plans = PowerPlans.List();
        PlanBox.ItemsSource = plans;
        PlanBox.SelectedItem = plans.FirstOrDefault(p => p.Active);
        loadingPlans = false;
    }

    void PlanBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (loadingPlans || PlanBox.SelectedItem is not PowerPlan p || p.Active) return;
        PowerPlans.SetActive(p.Guid);
        LoadPlans();
    }

    void OpenBatterySettings_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true });

    // ---------- settings ----------
    static string N(double v) => v.ToString("0.##", CultureInfo.CurrentCulture);

    void LoadSettingsUi()
    {
        var c = App.Settings;
        SetStartup.IsChecked = !App.IsSnapshot && Startup.Enabled;
        SetMini.IsChecked = c.ShowMiniMeter;
        SetFast.Text = c.FastIntervalSec.ToString();
        SetSlow.Text = c.SlowIntervalSec.ToString();
        SetDays.Text = c.HistoryDays.ToString();
        AlDrain.IsChecked = c.AlertHighDrain; AlDrainW.Text = N(c.HighDrainW);
        AlCharge.IsChecked = c.AlertChargeLimit; AlChargePct.Text = c.ChargeLimitPct.ToString();
        AlLow.IsChecked = c.AlertLowBattery; AlLowPct.Text = c.LowBatteryPct.ToString();
        AlHot.IsChecked = c.AlertHot; AlHotC.Text = N(c.HotC);
        SetBaseline.Text = N(c.IdleBaselineW);
        SetDesign.Text = c.DesignWhOverride is double d ? N(d) : "";
    }

    public void SyncMiniCheckbox() => SetMini.IsChecked = App.Settings.ShowMiniMeter;

    void SetMini_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).SetMiniMeter(SetMini.IsChecked == true);

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var c = App.Settings;
        static double D(TextBox t, double fallback, double min, double max) =>
            AppSettings.ParseClamped(t.Text, fallback, min, max, CultureInfo.CurrentCulture);

        c.FastIntervalSec = (int)D(SetFast, c.FastIntervalSec, 1, 60);
        c.SlowIntervalSec = (int)D(SetSlow, c.SlowIntervalSec, 2, 300);
        c.HistoryDays = (int)D(SetDays, c.HistoryDays, 1, 365);
        c.AlertHighDrain = AlDrain.IsChecked == true; c.HighDrainW = D(AlDrainW, c.HighDrainW, 1, 100);
        c.AlertChargeLimit = AlCharge.IsChecked == true; c.ChargeLimitPct = (int)D(AlChargePct, c.ChargeLimitPct, 20, 100);
        c.AlertLowBattery = AlLow.IsChecked == true; c.LowBatteryPct = (int)D(AlLowPct, c.LowBatteryPct, 1, 80);
        c.AlertHot = AlHot.IsChecked == true; c.HotC = D(AlHotC, c.HotC, 30, 120);
        c.IdleBaselineW = D(SetBaseline, c.IdleBaselineW, 0, 50);
        c.DesignWhOverride = string.IsNullOrWhiteSpace(SetDesign.Text) ? null : D(SetDesign, 0, 1, 500);
        c.Save();

        try { Startup.Set(SetStartup.IsChecked == true); } catch (Exception ex) { Log.Write(ex); }
        LoadSettingsUi();
        sampler.RefreshInfo();
        SavedText.Text = "Saved " + DateTime.Now.ToString("HH:mm:ss");
    }
}
