using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WF = System.Windows.Forms;

namespace WattLens;

/// <summary>Notification-area icon that shows the live wattage as its picture.</summary>
public sealed class Tray : IDisposable
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    readonly WF.NotifyIcon icon;
    Icon? current;
    string lastKey = "";

    public Tray(App app)
    {
        icon = new WF.NotifyIcon { Text = "WattLens", Visible = true };
        SetIcon("…", Color.Gray);

        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Open WattLens", null, (_, _) => app.ShowMain());
        var miniItem = new WF.ToolStripMenuItem("Floating meter");
        miniItem.Click += (_, _) => app.SetMiniMeter(!App.Settings.ShowMiniMeter);
        menu.Items.Add(miniItem);
        var plans = new WF.ToolStripMenuItem("Power plan");
        menu.Items.Add(plans);
        menu.Items.Add("Power && battery settings", null, (_, _) =>
            Process.Start(new ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true }));
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => app.ExitApp());

        menu.Opening += (_, _) =>
        {
            miniItem.Checked = App.Settings.ShowMiniMeter;
            plans.DropDownItems.Clear();
            foreach (var p in PowerPlans.List())
            {
                var item = new WF.ToolStripMenuItem(p.Name) { Checked = p.Active };
                string guid = p.Guid;
                item.Click += (_, _) => { PowerPlans.SetActive(guid); app.MainWin.LoadPlans(); };
                plans.DropDownItems.Add(item);
            }
        };
        icon.ContextMenuStrip = menu;
        icon.MouseClick += (_, e) => { if (e.Button == WF.MouseButtons.Left) app.ShowMain(); };
    }

    static bool LightTaskbar()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
        }
        catch { return false; }
    }

    public void Update(Sample s, double avgDischarge)
    {
        bool light = LightTaskbar();
        string text; Color color; string tip;
        if (!s.HasBattery) { text = "--"; color = Color.Gray; tip = "No battery found"; }
        else if (s.Charging)
        {
            text = Fmt.W(s.ChargeW);
            color = light ? Color.FromArgb(0x1D, 0x4E, 0xD8) : Color.FromArgb(0x60, 0xA5, 0xFA);
            tip = $"Charging {s.ChargeW:0.0} W · {s.Percent:0}%";
        }
        else if (s.PowerOnline)
        {
            text = "AC";
            color = light ? Color.FromArgb(0x40, 0x40, 0x40) : Color.FromArgb(0xC8, 0xCC, 0xD6);
            tip = $"Plugged in · {s.Percent:0}%" + (s.OnHold ? " · charge on hold" : "");
        }
        else
        {
            double w = avgDischarge > 0 ? avgDischarge : s.DischargeW;
            text = Fmt.W(w);
            color = w < 7 ? (light ? Color.FromArgb(0x15, 0x80, 0x3D) : Color.FromArgb(0x4A, 0xDE, 0x80))
                  : w < 11 ? (light ? Color.FromArgb(0xB4, 0x53, 0x09) : Color.FromArgb(0xFB, 0xBF, 0x24))
                  : (light ? Color.FromArgb(0xB9, 0x1C, 0x1C) : Color.FromArgb(0xF8, 0x71, 0x71));
            string left = w > 0 ? $" · {Fmt.Hours(s.RemainingWh / w)} left" : "";
            tip = $"{w:0.0} W · {s.Percent:0}%{left}";
        }
        if (s.MaxTempC is double t) tip += $" · {t:0}°C";
        string full = "WattLens\n" + tip;
        icon.Text = full.Length > 127 ? full[..127] : full;

        string key = text + color.ToArgb();
        if (key != lastKey) { lastKey = key; SetIcon(text, color); }
    }

    void SetIcon(string text, Color color)
    {
        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var sf = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float size = 26;
            Font font;
            while (true)
            {
                font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                if (g.MeasureString(text, font, 100, sf).Width <= 32 || size <= 9) break;
                font.Dispose();
                size -= 1;
            }
            using (font)
            using (var brush = new SolidBrush(color))
                g.DrawString(text, font, brush, new RectangleF(-2, 0, 36, 33), sf);
        }
        IntPtr h = bmp.GetHicon();
        Icon next;
        try { next = (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
        icon.Icon = next;
        current?.Dispose();
        current = next;
    }

    public void Notify(string title, string body) => icon.ShowBalloonTip(6000, title, body, WF.ToolTipIcon.None);

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        current?.Dispose();
    }
}
