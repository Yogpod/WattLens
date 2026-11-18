using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace WattLens;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();
    public static bool Exiting { get; private set; }

    Mutex? mutex;
    EventWaitHandle? showSignal;
    Tray? tray;
    MiniMeter? mini;
    readonly Alerts alerts = new();
    public Sampler Sampler { get; private set; } = null!;
    public MainWindow MainWin { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, ex) => { Log.Write(ex.Exception); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Write(ex.ExceptionObject);

        int snapIdx = Array.IndexOf(e.Args, "--snapshot");
        string? snapshotDir = snapIdx >= 0 && snapIdx + 1 < e.Args.Length ? e.Args[snapIdx + 1] : null;

        if (snapshotDir == null)
        {
            mutex = new Mutex(true, "WattLens.SingleInstance", out bool created);
            if (!created)
            {
                try { EventWaitHandle.OpenExisting("WattLens.Show").Set(); } catch { }
                Shutdown();
                return;
            }
            showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "WattLens.Show");
            new Thread(() => { while (showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowMain); }) { IsBackground = true }.Start();
        }

        Settings = AppSettings.Load();
        Sampler = new Sampler(Settings);
        MainWin = new MainWindow(Sampler);
        Sampler.IsFast = () => MainWin.IsVisible || mini?.IsVisible == true;
        Sampler.SampleReady += OnSample;

        if (snapshotDir == null) tray = new Tray(this);
        Sampler.Start();

        if (snapshotDir != null) { _ = Snapshot(snapshotDir); return; }
        if (!e.Args.Contains("--tray")) ShowMain();
        if (Settings.ShowMiniMeter) SetMiniMeter(true);
    }

    void OnSample(Sample s)
    {
        double avg = Sampler.AvgDischargeW;
        tray?.Update(s, avg);
        if (mini?.IsVisible == true) mini.Update(s, avg);
        foreach (var (title, body) in alerts.Check(s, avg, Settings)) tray?.Notify(title, body);
    }

    public void ShowMain()
    {
        MainWin.Show();
        if (MainWin.WindowState == WindowState.Minimized) MainWin.WindowState = WindowState.Normal;
        MainWin.Activate();
        Sampler.WakeNow();
    }

    public void SetMiniMeter(bool on)
    {
        Settings.ShowMiniMeter = on;
        Settings.Save();
        if (on)
        {
            mini ??= new MiniMeter(this);
            mini.Show();
            if (Sampler.Latest is { } s) mini.Update(s, Sampler.AvgDischargeW);
            Sampler.WakeNow();
        }
        else mini?.Hide();
        MainWin.SyncMiniCheckbox();
    }

    public void ExitApp()
    {
        Exiting = true;
        tray?.Dispose();
        mini?.Close();
        MainWin.Close();
        Shutdown();
    }

    /// <summary>Debug aid: renders every tab to PNG files and exits.</summary>
    async Task Snapshot(string dir)
    {
        Directory.CreateDirectory(dir);
        MainWin.Show();
        await Task.Delay(9000);
        var tabs = MainWin.Tabs;
        for (int i = 0; i < tabs.Items.Count; i++)
        {
            tabs.SelectedIndex = i;
            await Task.Delay((string)((TabItem)tabs.Items[i]).Header == "Apps" ? 5000 : 2500);
            var root = (FrameworkElement)MainWin.Content;
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(Path.Combine(dir, $"{i}-{((TabItem)tabs.Items[i]).Header}.png"));
            enc.Save(fs);
        }
        SetMiniMeter(true);
        await Task.Delay(1500);
        {
            var root = (FrameworkElement)mini!.Content;
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(Path.Combine(dir, "mini.png"));
            enc.Save(fs);
        }
        Settings.ShowMiniMeter = false;
        Exiting = true;
        Shutdown();
    }
}
