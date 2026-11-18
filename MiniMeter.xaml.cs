using System.Windows;
using System.Windows.Input;

namespace WattLens;

/// <summary>Small always-on-top meter, the Windows counterpart of MiniWatts' picture-in-picture window.</summary>
public partial class MiniMeter : Window
{
    readonly App app;

    public MiniMeter(App app)
    {
        InitializeComponent();
        this.app = app;
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            double? l = App.Settings.MiniLeft, t = App.Settings.MiniTop;
            bool valid = l is double x && t is double y && x >= area.Left - 50 && x <= area.Right - 50 && y >= area.Top - 20 && y <= area.Bottom - 30;
            Left = valid ? l!.Value : area.Right - ActualWidth - 16;
            Top = valid ? t!.Value : area.Bottom - ActualHeight - 16;
        };
        Root.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { app.ShowMain(); return; }
            DragMove();
            App.Settings.MiniLeft = Left;
            App.Settings.MiniTop = Top;
            App.Settings.Save();
        };
    }

    public void Update(Sample s, double avgDischarge)
    {
        string temp = s.MaxTempC is double t ? $" · {t:0}°C" : "";
        if (s.Charging)
        {
            Arrow.Text = "▲"; Arrow.Foreground = Theme.Charge;
            Watts.Text = Fmt.W(s.ChargeW); Watts.Foreground = Theme.Charge;
            double toFull = s.FullWh > 0 && s.ChargeW > 0 ? (s.FullWh - s.RemainingWh) / s.ChargeW : 0;
            Line2.Text = $"{s.Percent:0}% · full in ~{Fmt.Hours(toFull)}{temp}";
        }
        else if (s.PowerOnline)
        {
            Arrow.Text = "●"; Arrow.Foreground = Theme.Muted;
            Watts.Text = "0"; Watts.Foreground = Theme.Text;
            Line2.Text = $"{s.Percent:0}% · {(s.OnHold ? "on hold" : "plugged in")}{temp}";
        }
        else
        {
            double w = avgDischarge > 0 ? avgDischarge : s.DischargeW;
            Arrow.Text = "▼"; Arrow.Foreground = Theme.Drain;
            Watts.Text = Fmt.W(w); Watts.Foreground = Theme.ForDrain(w);
            Line2.Text = $"{s.Percent:0}% · {(w > 0 ? Fmt.Hours(s.RemainingWh / w) : "--")} left{temp}";
        }
    }

    void Open_Click(object sender, RoutedEventArgs e) => app.ShowMain();
    void Hide_Click(object sender, RoutedEventArgs e) => app.SetMiniMeter(false);
}
