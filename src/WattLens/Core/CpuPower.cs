using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WattLens;

/// <summary>Measured CPU power over one sampling interval. <see cref="PackageW"/> includes <see cref="GpuW"/>.</summary>
public sealed record CpuPower(double PackageW, double GpuW);

public interface ICpuPowerSource
{
    /// <summary>Power since the previous call, or null on the first call or when the reading is unusable.</summary>
    CpuPower? Read();
}

/// <summary>
/// Reads the CPU's own energy counters (Intel/AMD RAPL), which Windows exposes as the "Energy Meter"
/// performance counters. No admin rights needed. Missing on most ARM devices and in many VMs.
/// </summary>
public sealed class RaplMeter : ICpuPowerSource, IDisposable
{
    /// <summary>The Energy counter counts picowatt-hours.</summary>
    internal const double PicowattHourToJoule = 3.6e-9;

    IntPtr query, energy, time;
    Dictionary<string, (long Energy, long TimeMs)>? prev;

    RaplMeter() { }

    /// <summary>Returns a working meter, or null if this PC has no CPU energy counters.</summary>
    public static RaplMeter? TryCreate()
    {
        var m = new RaplMeter();
        try
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out m.query) == 0
                && PdhAddEnglishCounterW(m.query, @"\Energy Meter(*)\Energy", IntPtr.Zero, out m.energy) == 0
                && PdhAddEnglishCounterW(m.query, @"\Energy Meter(*)\Time", IntPtr.Zero, out m.time) == 0
                && PdhCollectQueryData(m.query) == 0)
            {
                m.prev = m.Snapshot();
                if (m.prev.Keys.Any(IsPackage)) return m;
            }
        }
        catch (Exception ex) { Log.Write(ex); }
        m.Dispose();
        return null;
    }

    public CpuPower? Read()
    {
        try
        {
            if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0) return null;
            var cur = Snapshot();
            var result = prev == null ? null : Compute(prev, cur);
            prev = cur;
            return result;
        }
        catch (Exception ex) { Log.Write(ex); return null; }
    }

    internal static bool IsPackage(string name) => name.EndsWith("_pkg", StringComparison.OrdinalIgnoreCase);
    static bool IsGpu(string name) => name.EndsWith("_pp1", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Turns two raw readings into watts. Sums all packages (multi-socket desktops) and treats "pp1" as the
    /// integrated GPU. Skips counters that went backwards (reset or wrap) and absurd values.
    /// </summary>
    internal static CpuPower? Compute(
        IReadOnlyDictionary<string, (long Energy, long TimeMs)> before,
        IReadOnlyDictionary<string, (long Energy, long TimeMs)> after)
    {
        double pkg = 0, gpu = 0;
        bool any = false;
        foreach (var (name, (e1, t1)) in after)
        {
            if (!before.TryGetValue(name, out var b)) continue;
            long de = e1 - b.Energy, dt = t1 - b.TimeMs;
            if (de < 0 || dt <= 0) continue;
            double w = de * PicowattHourToJoule / (dt / 1000.0);
            if (w > 1000) continue;
            if (IsPackage(name)) { pkg += w; any = true; }
            else if (IsGpu(name)) gpu += w;
        }
        return any ? new CpuPower(pkg, Math.Min(gpu, pkg)) : null;
    }

    Dictionary<string, (long, long)> Snapshot()
    {
        var e = ReadRaw(energy);
        var t = ReadRaw(time);
        var result = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in e)
            if (t.TryGetValue(name, out var ms)) result[name] = (value, ms);
        return result;
    }

    static Dictionary<string, long> ReadRaw(IntPtr counter)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        uint size = 0;
        uint status = PdhGetRawCounterArrayW(counter, ref size, out _, IntPtr.Zero);
        if (status != PDH_MORE_DATA || size == 0) return result;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetRawCounterArrayW(counter, ref size, out uint count, buf) != 0) return result;
            int stride = Marshal.SizeOf<PDH_RAW_COUNTER_ITEM>();
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PDH_RAW_COUNTER_ITEM>(buf + i * stride);
                string? name = Marshal.PtrToStringUni(item.Name);
                if (!string.IsNullOrEmpty(name) && item.Raw.CStatus == 0) result[name] = item.Raw.FirstValue;
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return result;
    }

    public void Dispose()
    {
        if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
    }

    const uint PDH_MORE_DATA = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    struct PDH_RAW_COUNTER
    {
        public uint CStatus;
        public uint TimeStampLow, TimeStampHigh; // FILETIME: two DWORDs, 4-byte aligned
        public long FirstValue, SecondValue;
        public uint MultiCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PDH_RAW_COUNTER_ITEM
    {
        public IntPtr Name;
        public PDH_RAW_COUNTER Raw;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetRawCounterArrayW(IntPtr counter, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);
}

/// <summary>The lowest CPU power seen recently: what the CPU costs with nothing running. Learned, not guessed.</summary>
internal sealed class IdleFloor
{
    readonly TimeSpan window;
    readonly List<(DateTime T, double W)> points = new();

    public IdleFloor(TimeSpan? window = null) => this.window = window ?? TimeSpan.FromMinutes(30);

    public double Update(DateTime now, double w)
    {
        points.Add((now, w));
        points.RemoveAll(p => p.T < now - window);
        return points.Min(p => p.W);
    }

    /// <summary>How much time the readings cover. A short span means the floor may still be too high.</summary>
    public TimeSpan Span => points.Count > 1 ? points[^1].T - points[0].T : TimeSpan.Zero;
}

/// <summary>Where the power is going right now.</summary>
public sealed class AppsReport
{
    public List<ProcUsage> Apps { get; init; } = new();
    public double TotalCpuPct { get; init; }
    /// <summary>True when CPU watts come from the CPU's energy counters, false when they are estimated.</summary>
    public bool Measured { get; init; }
    public PowerSplit Split { get; init; }
    /// <summary>The idle floor has under a minute of readings, so app power may read low.</summary>
    public bool FloorSettling { get; set; }
}

/// <summary>
/// Battery draw broken into parts. <see cref="RestW"/> (screen, Wi-Fi, memory, storage, board) is only known
/// on battery, because Windows reports no system draw while plugged in.
/// </summary>
public readonly record struct PowerSplit(double AppsW, double CpuIdleW, double GpuW, double? RestW, double? BatteryW)
{
    /// <summary>Measured: apps get CPU power above the idle floor; the GPU and the rest are their own lines.</summary>
    internal static PowerSplit FromMeter(CpuPower cpu, double floorW, double batteryW, bool appsUsedCpu)
    {
        double cpuW = Math.Max(0, cpu.PackageW - cpu.GpuW);
        double apps = appsUsedCpu ? Math.Max(0, cpuW - floorW) : 0;
        double? battery = batteryW > 0 ? batteryW : null;
        double? rest = battery is double b ? Math.Max(0, b - cpu.PackageW) : null;
        return new PowerSplit(apps, cpuW - apps, cpu.GpuW, rest, battery);
    }

    /// <summary>No meter: battery draw above a fixed baseline goes to apps, as before. Nothing to split when plugged in.</summary>
    internal static PowerSplit Estimated(double batteryW, double baselineW, bool appsUsedCpu)
    {
        if (batteryW <= 0) return new PowerSplit(0, 0, 0, null, null);
        double apps = appsUsedCpu ? Math.Max(0, batteryW - baselineW) : 0;
        return new PowerSplit(apps, 0, 0, batteryW - apps, batteryW);
    }
}
