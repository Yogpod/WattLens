<img src="src/WattLens/Assets/wattlens.svg" alt="WattLens icon: a lightning bolt inside a magnifying lens" width="96" height="96">

# WattLens

[![CI](https://github.com/Yogpod/WattLens/actions/workflows/ci.yml/badge.svg)](https://github.com/Yogpod/WattLens/actions/workflows/ci.yml)

A lightweight battery and power monitor for Windows laptops. It shows the power the
battery reports instead of Windows' estimates. It was inspired by
[MiniWatts](https://github.com/ResistanceTo/MiniWatts) for iOS.

![Power tab showing live battery draw, time left, energy, temperature, and a 15-minute chart](docs/screenshots/power.png)

*All screenshots use made-up sample data.*

## Features

- **Power**: live watts into or out of the battery, a 1-minute average, time left or time to full, and a 15-minute chart
- **Thermal**: every firmware thermal zone, with throttling shown and implausible readings left out of the hottest-sensor figure
- **Battery**: health (full charge ÷ design capacity), cycle count, chemistry, and capacity history built from Windows' event log
- **Adapter**: charging power, charging speed, the current session's charge curve, and plug history from the Kernel-Power event log
- **Apps**: where the power goes (apps, CPU idle, graphics, and screen & rest of the laptop), with CPU power per app measured by the processor's own energy counters
- **History**: 1 hour to 7 days of power and battery level, plus a session log saved as CSV
- **Tray icon** showing live wattage, and an **always-on-top mini meter**
- **Alerts**: high drain, low battery, overheating, and a charge limit you set
- **Power plan switcher**, and an option to start with Windows

| Battery | Adapter |
| --- | --- |
| ![Battery tab](docs/screenshots/battery.png) | ![Adapter tab](docs/screenshots/adapter.png) |

| Thermal | Apps |
| --- | --- |
| ![Thermal tab](docs/screenshots/thermal.png) | ![Apps tab](docs/screenshots/apps.png) |

| History | Settings |
| --- | --- |
| ![History tab](docs/screenshots/history.png) | ![Settings tab](docs/screenshots/settings.png) |

Mini meter: ![Mini meter](docs/screenshots/mini.png)

## Requirements

- 64-bit Windows on a laptop with a battery. WattLens is developed and tested on Windows 11.
- The [.NET 11 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/11.0). Release builds are framework-dependent, which keeps the download small, so this runtime must be installed separately.

## Install

### Installer (recommended)

1. Download `WattLens-<version>-win-x64-setup.exe` and its `.sha256` file from [Releases](https://github.com/Yogpod/WattLens/releases).
2. Check the download in PowerShell and compare the result with the `.sha256` file:

   ```powershell
   Get-FileHash .\WattLens-<version>-win-x64-setup.exe -Algorithm SHA256
   ```

3. Run the setup. It doesn't need admin rights and installs to `%LOCALAPPDATA%\Programs\WattLens`. If the .NET runtime is missing, it offers to open the download page.

To update, run a newer setup. It closes WattLens, replaces it, and keeps your settings and history. To remove WattLens, uninstall it from **Settings > Apps > Installed apps**. Your settings and history stay in place, as described in [Your data](#your-data).

If you're moving from the zip version, exit the old copy from the tray before installing. If you use **Start with Windows**, turn it off and on again in the installed copy, then delete the old folder.

### Portable zip

1. Download `WattLens-<version>-win-x64.zip` and its `.sha256` file from [Releases](https://github.com/Yogpod/WattLens/releases), and check it the same way.
2. Extract the zip to a permanent folder and run `WattLens.exe`.

To upgrade the zip version, exit it from the tray and replace `WattLens.exe`.

### Good to know

The installer and executable aren't code-signed, so Windows SmartScreen may warn you. WattLens doesn't check for updates or update itself.

Closing the window keeps WattLens running in the tray. Use **Exit** in the tray menu to quit. Only one copy runs at a time, and starting it again opens the existing window. Run `WattLens.exe --tray` to start without opening the window.

**Start with Windows** stores the current path of the executable in your user `Run` registry key, so turn it off and on again if you move the file.

## Your data

WattLens has no networking code, accounts, or telemetry. It stores these files in `%LOCALAPPDATA%\WattLens`:

| File | Contents | Retention |
| --- | --- | --- |
| `settings.json` | Your settings and the mini meter's position | Until you delete it |
| `history\YYYY-MM-DD.csv` | About every 10 s: time, battery %, net watts, on AC, hottest temperature, remaining Wh | 30 days by default (1 to 365), pruned when WattLens starts |
| `log.txt` | Errors, including stack traces | Grows until you delete it |

App names on the Apps tab are read live and never saved. To remove all stored data, exit WattLens and delete the folder. If you turned on **Start with Windows**, turn it off first.

## How it works

- **Battery**: WMI classes in `root\wmi` (`BatteryStatus`, `BatteryFullChargedCapacity`, `BatteryCycleCount`, `BatteryStaticData`), plus `GetSystemPowerStatus`.
- **Temperature**: the `Win32_PerfFormattedData_Counters_ThermalZoneInformation` performance counters.
- **Plug and capacity history**: Kernel-Power event 105 in the Windows System log.
- **Power plans**: `powercfg /list` and `/setactive`.
- **App power**: the CPU's energy counters (Intel/AMD RAPL, exposed as the `Energy Meter` performance counters, no admin needed). CPU power above a learned idle floor is split by each app's share of CPU time; graphics is the GPU plane; screen & rest is battery draw minus CPU package power. Without energy counters (most ARM devices and VMs), WattLens falls back to splitting (battery draw − idle baseline) by CPU share.

Sensors update every 2 s while a WattLens window is visible and every 10 s in the tray. Both intervals are configurable.

## Limitations

- Windows doesn't let apps read the charger's rated wattage, its voltage and current, or the USB-C Power Delivery contract.
- While plugged in, WattLens only sees the power going into the battery, not the laptop's total draw.
- CPU power is measured, but each app's share of it is still apportioned by CPU time. Screen, Wi-Fi and GPU use can't be traced to a single app, and screen & rest only appears on battery.
- The CPU idle floor is learned while WattLens runs, so app power may read low for the first minute.
- "Charge on hold" is inferred when the laptop is plugged in, not charging, and below 97%.
- History is only recorded while WattLens is running.
- Available sensors and battery details vary by laptop and driver.

## Development

Requires the .NET 11 SDK. `global.json` pins the version and selects Microsoft Testing Platform.

```
dotnet build WattLens.slnx -c Release
dotnet test --solution WattLens.slnx -c Release
dotnet publish src/WattLens/WattLens.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

To build the installer, install [Inno Setup 6](https://jrsoftware.org/isinfo.php), publish as shown above, and run `ISCC installer\WattLens.iss`. The setup file is written to `artifacts\installer`. It installs per user without admin rights, and running a newer setup updates the existing install.

`WattLens.exe --snapshot <dir>` renders every tab to a PNG and exits. It uses made-up data and a temporary folder, so it doesn't touch your settings, history, or power plan. Add `--live-sensors` to render real readings, and don't share those images.

The app icon is in `src/WattLens/Assets`. `wattlens.svg` is the main artwork, `wattlens-16.svg` is a simplified drawing for 16 px, and `wattlens.ico` is the multi-size icon built into the executable.

See [CONTRIBUTING.md](CONTRIBUTING.md), [SECURITY.md](SECURITY.md), and [CHANGELOG.md](CHANGELOG.md).

## License

[MIT](LICENSE)
