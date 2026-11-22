using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;

namespace WattLens;

public sealed class ThermalReading
{
    public string Name { get; init; } = "";
    public double Celsius { get; init; }
    public uint PassiveLimit { get; init; }
    public uint ThrottleReasons { get; init; }
    public bool Plausible { get; init; }
}

public sealed class Sample
{
    public DateTime Time { get; init; } = DateTime.Now;
    public bool HasBattery { get; init; }
    public double Percent { get; init; }
    public double RemainingWh { get; init; }
    public double FullWh { get; init; }
    public double Volts { get; init; }
    public double ChargeW { get; init; }
    public double DischargeW { get; init; }
    public bool PowerOnline { get; init; }
    public bool Charging { get; init; }
    public bool Discharging { get; init; }
    public IReadOnlyList<ThermalReading> Thermals { get; init; } = Array.Empty<ThermalReading>();

    /// <summary>Positive = into the battery, negative = drawn from it.</summary>
    public double NetW => Charging ? ChargeW : Discharging ? -DischargeW : 0;

    public ThermalReading? Hottest => Thermals.Where(t => t.Plausible).OrderByDescending(t => t.Celsius).FirstOrDefault();
    public double? MaxTempC => Hottest?.Celsius;

    /// <summary>Plugged in, not charging, not full: Windows/Surface is holding the charge. Inferred, not reported.</summary>
    public bool OnHold => PowerOnline && !Charging && Percent < 97;
}

public sealed class BatteryInfo
{
    public double? DesignWh { get; set; }
    public string DesignSource { get; set; } = "";
    public double? FullWh { get; set; }
    public int? Cycles { get; set; }
    public string Manufacturer { get; set; } = "";
    public string Device { get; set; } = "";
    public string Chemistry { get; set; } = "";
    public string Model { get; set; } = "";
    public double? HealthPct => DesignWh is > 0 && FullWh is > 0 ? FullWh / DesignWh * 100 : null;
}

public sealed class Sensors : ISensorSource
{
    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);

    readonly ManagementScope wmi = new(@"root\wmi");
    readonly ManagementScope cimv2 = new(@"root\cimv2");
    double cachedFullWh;
    int readCount;

    static List<ManagementBaseObject> Query(ManagementScope scope, string query)
    {
        var list = new List<ManagementBaseObject>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query));
            foreach (var o in searcher.Get()) list.Add(o);
        }
        catch { /* class missing or driver error: treat as no data */ }
        return list;
    }

    static double Num(ManagementBaseObject o, string prop)
    {
        try { var v = o[prop]; return v == null ? 0 : Convert.ToDouble(v); } catch { return 0; }
    }

    static bool Flag(ManagementBaseObject o, string prop)
    {
        try { return o[prop] is bool b && b; } catch { return false; }
    }

    static string Str(ManagementBaseObject o, string prop)
    {
        try { return o[prop]?.ToString()?.Trim() ?? ""; } catch { return ""; }
    }

    internal static double SaneRate(double mw) => mw is > 0 and < 250_000 ? mw / 1000.0 : 0;

    public Sample Read()
    {
        GetSystemPowerStatus(out var ps);
        var status = Query(wmi, "SELECT * FROM BatteryStatus");
        bool hasBattery = status.Count > 0 && ps.BatteryFlag != 128;

        double remaining = 0, charge = 0, discharge = 0, volts = 0;
        bool online = ps.ACLineStatus == 1, charging = false, discharging = false;
        foreach (var o in status)
        {
            remaining += Num(o, "RemainingCapacity");
            charge += SaneRate(Num(o, "ChargeRate"));
            discharge += SaneRate(Num(o, "DischargeRate"));
            volts = Math.Max(volts, Num(o, "Voltage") / 1000.0);
            charging |= Flag(o, "Charging");
            discharging |= Flag(o, "Discharging");
            online |= Flag(o, "PowerOnline");
        }

        if (readCount++ % 30 == 0 || cachedFullWh <= 0)
        {
            double full = Query(wmi, "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity").Sum(o => Num(o, "FullChargedCapacity"));
            if (full > 0) cachedFullWh = full / 1000.0;
        }

        double remainingWh = remaining / 1000.0;
        double percent = ps.BatteryLifePercent <= 100 ? ps.BatteryLifePercent
                       : cachedFullWh > 0 ? Math.Clamp(remainingWh / cachedFullWh * 100, 0, 100) : 0;

        return new Sample
        {
            Time = DateTime.Now,
            HasBattery = hasBattery,
            Percent = percent,
            RemainingWh = remainingWh,
            FullWh = cachedFullWh,
            Volts = volts,
            ChargeW = charging ? charge : 0,
            DischargeW = discharging ? discharge : 0,
            PowerOnline = online,
            Charging = charging && charge > 0,
            Discharging = discharging && discharge > 0,
            Thermals = ReadThermals(),
        };
    }

    List<ThermalReading> ReadThermals()
    {
        var result = new List<ThermalReading>();
        foreach (var o in Query(cimv2, "SELECT Name, HighPrecisionTemperature, PercentPassiveLimit, ThrottleReasons FROM Win32_PerfFormattedData_Counters_ThermalZoneInformation"))
        {
            result.Add(ParseThermal(Str(o, "Name"), Num(o, "HighPrecisionTemperature"),
                (uint)Num(o, "PercentPassiveLimit"), (uint)Num(o, "ThrottleReasons")));
        }
        return result.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static ThermalReading ParseThermal(string rawName, double tenthsK, uint passiveLimit, uint throttleReasons)
    {
        double c = tenthsK / 10.0 - 273.15;
        string name = rawName;
        int dot = name.LastIndexOf('.');
        if (dot >= 0) name = name[(dot + 1)..];
        name = name.TrimStart('\\');
        return new ThermalReading
        {
            Name = name,
            Celsius = c,
            PassiveLimit = passiveLimit,
            ThrottleReasons = throttleReasons,
            // Zero or absurd readings are kept for display but excluded from "hottest".
            Plausible = tenthsK > 0 && c > -10 && c < 125,
        };
    }

    /// <summary>The battery driver reports chemistry as four ASCII bytes, e.g. "LION".</summary>
    internal static string DecodeChemistry(double raw)
    {
        uint v = (uint)raw;
        var chars = new[] { (char)(v & 0xFF), (char)((v >> 8) & 0xFF), (char)((v >> 16) & 0xFF), (char)(v >> 24) };
        string code = new string(chars).Trim((char)0, ' ').ToUpperInvariant();
        if (code.Length == 0 || code.Any(c => c < 32 || c > 126)) return "";
        return code switch
        {
            "LION" or "LI-I" => "Lithium-ion", "LIP" or "LIPO" => "Lithium polymer", "PBAC" => "Lead acid",
            "NICD" => "Nickel cadmium", "NIMH" => "Nickel metal hydride", "NIZN" => "Nickel zinc", "RAM" => "Alkaline",
            _ => code,
        };
    }

    public BatteryInfo ReadInfo(AppSettings settings)
    {
        var info = new BatteryInfo();

        var full = Query(wmi, "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity").Sum(o => Num(o, "FullChargedCapacity"));
        if (full > 0) info.FullWh = full / 1000.0;

        var cycles = Query(wmi, "SELECT CycleCount FROM BatteryCycleCount").Select(o => (int)Num(o, "CycleCount")).Where(c => c > 0).ToList();
        if (cycles.Count > 0) info.Cycles = cycles.Max();

        info.Model = Query(cimv2, "SELECT Model FROM Win32_ComputerSystem").Select(o => Str(o, "Model")).FirstOrDefault() ?? "";

        var stat = Query(wmi, "SELECT * FROM BatteryStaticData");
        double design = stat.Sum(o => Num(o, "DesignedCapacity"));
        foreach (var o in stat)
        {
            info.Manufacturer = Str(o, "ManufactureName");
            info.Device = Str(o, "DeviceName");
            info.Chemistry = DecodeChemistry(Num(o, "Chemistry"));
        }

        if (settings.DesignWhOverride is > 0)
        {
            info.DesignWh = settings.DesignWhOverride;
            info.DesignSource = "entered in Settings";
        }
        else if (design > 0)
        {
            info.DesignWh = design / 1000.0;
            info.DesignSource = "reported by the battery";
        }
        else if (info.Model.Contains("Surface Laptop 5", StringComparison.OrdinalIgnoreCase))
        {
            info.DesignWh = 47.4;
            info.DesignSource = "Microsoft spec for Surface Laptop 5 (the battery didn't report it)";
        }
        else
        {
            info.DesignSource = "not reported by the battery; enter it in Settings";
        }

        if (string.IsNullOrEmpty(info.Device))
        {
            foreach (var o in Query(cimv2, "SELECT Name, Chemistry FROM Win32_Battery"))
            {
                info.Device = Str(o, "Name");
                info.Chemistry = (int)Num(o, "Chemistry") switch
                {
                    3 => "Lead acid", 4 => "Nickel cadmium", 5 => "Nickel metal hydride",
                    6 => "Lithium-ion", 7 => "Zinc air", 8 => "Lithium polymer", _ => "",
                };
            }
        }
        return info;
    }
}
