using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WattLens;

/// <summary>Minimal time-series chart: grid, auto-scaled axis, sign-colored line, hover readout.</summary>
public sealed class LineChart : FrameworkElement
{
    IReadOnlyList<(DateTime T, double V)> pts = Array.Empty<(DateTime, double)>();
    DateTime from = DateTime.Now.AddMinutes(-15), to = DateTime.Now;
    Point? mouse;

    public Brush PositiveBrush { get; set; } = Theme.Charge;
    public Brush NegativeBrush { get; set; } = Theme.Drain;
    public bool IncludeZero { get; set; } = true;
    public double? MinY { get; set; }
    public double? MaxY { get; set; }
    public double MinSpan { get; set; } = 2;
    public double GapSeconds { get; set; } = 30;
    public string EmptyText { get; set; } = "Collecting data…";
    public Func<double, string> AxisLabel { get; set; } = v => v.ToString("0.#");
    public Func<double, string> HoverLabel { get; set; } = v => v.ToString("0.0");

    static readonly Pen GridPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1));
    static readonly Pen ZeroPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), 1));
    static readonly Pen CursorPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), 1));
    static Pen Freeze(Pen p) { p.Freeze(); return p; }

    public void SetData(IReadOnlyList<(DateTime, double)> data, DateTime f, DateTime t)
    {
        pts = data; from = f; to = t;
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e) { mouse = e.GetPosition(this); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { mouse = null; InvalidateVisual(); }

    FormattedText Text(string s, Brush b, double size = 11) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static double NiceStep(double raw)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double n = raw / mag;
        return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 60 || h < 40) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        const double left = 40, right = 8, top = 8, bottom = 20;
        var plot = new Rect(left, top, w - left - right, h - top - bottom);

        if (pts.Count < 2)
        {
            var t = Text(EmptyText, Theme.Muted, 12);
            dc.DrawText(t, new Point(plot.Left + (plot.Width - t.Width) / 2, plot.Top + (plot.Height - t.Height) / 2));
            return;
        }

        double lo = MinY ?? pts.Min(p => p.V), hi = MaxY ?? pts.Max(p => p.V);
        if (IncludeZero) { lo = Math.Min(lo, 0); hi = Math.Max(hi, 0); }
        if (hi - lo < MinSpan) { double mid = (hi + lo) / 2; lo = IncludeZero && lo >= 0 ? 0 : mid - MinSpan / 2; hi = lo + MinSpan; }
        double step = NiceStep((hi - lo) / 4);
        if (MinY == null) lo = Math.Floor(lo / step) * step;
        if (MaxY == null) hi = Math.Ceiling(hi / step) * step;

        double span = Math.Max(1, (to - from).TotalSeconds);
        double X(DateTime t) => plot.Left + (t - from).TotalSeconds / span * plot.Width;
        double Y(double v) => plot.Bottom - (v - lo) / (hi - lo) * plot.Height;

        for (double v = lo; v <= hi + step / 2; v += step)
        {
            double y = Y(v);
            dc.DrawLine(Math.Abs(v) < step / 1000 && lo < 0 ? ZeroPen : GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var label = Text(AxisLabel(v), Theme.Muted, 10);
            dc.DrawText(label, new Point(plot.Left - label.Width - 6, y - label.Height / 2));
        }

        string tf = span > 86400 * 14 ? "MMM d" : span > 86400 * 1.5 ? "ddd HH:mm" : "HH:mm";
        for (int i = 0; i <= 4; i++)
        {
            var t = from.AddSeconds(span * i / 4);
            var label = Text(t.ToString(tf), Theme.Muted, 10);
            double x = X(t) - label.Width / 2;
            x = Math.Clamp(x, plot.Left, plot.Right - label.Width);
            dc.DrawText(label, new Point(x, plot.Bottom + 4));
        }

        var pos = new StreamGeometry();
        var neg = new StreamGeometry();
        using (var pc = pos.Open())
        using (var nc = neg.Open())
        {
            for (int i = 1; i < pts.Count; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                if ((b.T - a.T).TotalSeconds > GapSeconds) continue;
                var ctx = (a.V + b.V) / 2 < 0 ? nc : pc;
                ctx.BeginFigure(new Point(X(a.T), Y(a.V)), false, false);
                ctx.LineTo(new Point(X(b.T), Y(b.V)), true, false);
            }
        }
        dc.PushClip(new RectangleGeometry(new Rect(plot.Left, plot.Top - 2, plot.Width, plot.Height + 4)));
        dc.DrawGeometry(null, new Pen(PositiveBrush, 2) { LineJoin = PenLineJoin.Round }, pos);
        dc.DrawGeometry(null, new Pen(NegativeBrush, 2) { LineJoin = PenLineJoin.Round }, neg);
        dc.Pop();

        if (mouse is Point m && plot.Contains(m))
        {
            var target = from.AddSeconds((m.X - plot.Left) / plot.Width * span);
            var near = pts.MinBy(p => Math.Abs((p.T - target).TotalSeconds));
            double x = X(near.T), y = Y(near.V);
            dc.DrawLine(CursorPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            dc.DrawEllipse(near.V < 0 ? NegativeBrush : PositiveBrush, null, new Point(x, y), 4, 4);
            var label = Text($"{near.T.ToString(span > 86400 * 14 ? "MMM d HH:mm" : span > 86400 ? "ddd HH:mm" : "HH:mm:ss")}  ·  {HoverLabel(near.V)}", Theme.Text, 11);
            double lx = Math.Clamp(x + 8, plot.Left, plot.Right - label.Width - 12);
            var box = new Rect(lx, plot.Top, label.Width + 12, label.Height + 6);
            dc.DrawRoundedRectangle(Theme.Tooltip, null, box, 5, 5);
            dc.DrawText(label, new Point(box.Left + 6, box.Top + 3));
        }
    }
}

public static class Theme
{
    static SolidColorBrush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static readonly SolidColorBrush Text = B(0xFFE8EAF0);
    public static readonly SolidColorBrush Muted = B(0xFF8A90A0);
    public static readonly SolidColorBrush Charge = B(0xFF60A5FA);
    public static readonly SolidColorBrush Drain = B(0xFFFBBF24);
    public static readonly SolidColorBrush Good = B(0xFF4ADE80);
    public static readonly SolidColorBrush Warn = B(0xFFFBBF24);
    public static readonly SolidColorBrush Bad = B(0xFFF87171);
    public static readonly SolidColorBrush Hot = B(0xFFF87171);
    public static readonly SolidColorBrush Tooltip = B(0xF0303542);

    public static SolidColorBrush ForDrain(double w) => w < 7 ? Good : w < 11 ? Warn : Bad;
    public static SolidColorBrush ForTemp(double c) => c < 50 ? Good : c < 75 ? Warn : Bad;
}
