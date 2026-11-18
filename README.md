# WattLens

A lightweight battery and power monitor for Windows laptops. It shows the power the
battery reports instead of Windows' estimates. It was inspired by
[MiniWatts](https://github.com/ResistanceTo/MiniWatts) for iOS.

## Features

- **Power**: live watts into or out of the battery, a 1-minute average, time left or time to full, and a 15-minute chart
- **Thermal**: every firmware thermal zone, with throttling shown and implausible readings left out
- **Battery**: health (full charge ÷ design capacity), cycle count, chemistry, and capacity history built from Windows' event log
- **Adapter**: charging power, charging speed, the current session's charge curve, and plug history from the Kernel-Power event log
- **Apps**: estimated power per app, worked out from each app's share of CPU time
- **History**: 1 hour to 7 days of power and battery level, plus a session log saved as CSV in `%LOCALAPPDATA%\WattLens\history`
- **Tray icon** showing live wattage, and an **always-on-top mini meter**
- **Alerts**: high drain, low battery, overheating, and a charge limit you set
- **Power plan switcher**, and an option to start with Windows

WattLens uses about 0.1% CPU while its window is open. In the tray it updates every 10 s.

## Limitations

Windows doesn't let apps read the charger's rated wattage, its voltage and current, or the USB-C Power Delivery
contract. While plugged in, WattLens only sees the power going into the battery, not the laptop's total draw.

## Build

Requires the .NET 8 SDK.

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

`WattLens.exe --snapshot <dir>` renders every tab to a PNG and exits, which is handy for checking UI changes.
