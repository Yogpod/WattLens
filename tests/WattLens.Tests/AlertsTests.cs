using Xunit;

namespace WattLens.Tests;

public class AlertsTests
{
    static readonly DateTime T0 = new(2026, 3, 4, 12, 0, 0);

    static AppSettings Only(Action<AppSettings> enable)
    {
        var c = new AppSettings { AlertHighDrain = false, AlertChargeLimit = false, AlertLowBattery = false, AlertHot = false };
        enable(c);
        return c;
    }

    static Sample Battery(double pct = 50) => new()
    {
        HasBattery = true, Percent = pct, RemainingWh = 20, FullWh = 40, DischargeW = 15, Discharging = true,
    };

    static Sample Charging(double pct) => new()
    {
        HasBattery = true, Percent = pct, ChargeW = 20, Charging = true, PowerOnline = true,
    };

    static Sample Plugged() => new() { HasBattery = true, Percent = 50, PowerOnline = true };

    [Fact]
    public void High_drain_waits_two_minutes_then_repeats_after_fifteen()
    {
        var a = new Alerts();
        var c = Only(x => x.AlertHighDrain = true);

        Assert.Empty(a.Check(Battery(), 15, c, T0));
        Assert.Empty(a.Check(Battery(), 15, c, T0.AddSeconds(119)));
        Assert.Equal("High battery drain", Assert.Single(a.Check(Battery(), 15, c, T0.AddMinutes(2))).Title);
        Assert.Empty(a.Check(Battery(), 15, c, T0.AddMinutes(16)));
        Assert.Single(a.Check(Battery(), 15, c, T0.AddMinutes(17)));
    }

    [Fact]
    public void High_drain_timer_resets_when_drain_drops()
    {
        var a = new Alerts();
        var c = Only(x => x.AlertHighDrain = true);

        a.Check(Battery(), 15, c, T0);
        a.Check(Battery(), 5, c, T0.AddMinutes(1));
        Assert.Empty(a.Check(Battery(), 15, c, T0.AddMinutes(2)));
    }

    [Fact]
    public void Charge_limit_fires_once_until_unplugged()
    {
        var a = new Alerts();
        var c = Only(x => { x.AlertChargeLimit = true; x.ChargeLimitPct = 80; });

        Assert.Empty(a.Check(Charging(79), 0, c, T0));
        Assert.Single(a.Check(Charging(80), 0, c, T0));
        Assert.Empty(a.Check(Charging(85), 0, c, T0));
        a.Check(Battery(85), 0, c, T0);
        Assert.Single(a.Check(Charging(85), 0, c, T0));
    }

    [Fact]
    public void Low_battery_fires_once_until_plugged_in()
    {
        var a = new Alerts();
        var c = Only(x => { x.AlertLowBattery = true; x.LowBatteryPct = 15; });

        Assert.Empty(a.Check(Battery(16), 10, c, T0));
        var alert = Assert.Single(a.Check(Battery(15), 10, c, T0));
        Assert.Contains("2h 00m", alert.Body);
        Assert.Empty(a.Check(Battery(14), 10, c, T0));
        a.Check(Plugged(), 0, c, T0);
        Assert.Single(a.Check(Battery(14), 10, c, T0));
    }

    [Fact]
    public void Hot_alert_has_a_ten_minute_cooldown_and_ignores_implausible_sensors()
    {
        var a = new Alerts();
        var c = Only(x => { x.AlertHot = true; x.HotC = 85; });
        Sample Hot(double celsius, bool plausible) => new()
        {
            Thermals = new[] { new ThermalReading { Name = "TZ00", Celsius = celsius, Plausible = plausible } },
        };

        Assert.Empty(a.Check(Hot(200, false), 0, c, T0));
        Assert.Single(a.Check(Hot(90, true), 0, c, T0));
        Assert.Empty(a.Check(Hot(90, true), 0, c, T0.AddMinutes(9)));
        Assert.Single(a.Check(Hot(90, true), 0, c, T0.AddMinutes(10)));
    }

    [Fact]
    public void Disabled_alerts_stay_silent()
    {
        var c = Only(_ => { });
        Assert.Empty(new Alerts().Check(Battery(1), 99, c, T0));
    }
}
