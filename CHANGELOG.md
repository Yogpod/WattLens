# Changelog

Notable changes to WattLens. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [2.2.0] - 2026-12-31

### Added

- WattLens is now open source under the MIT license. The installer and zip include a copy.

### Changed

- The Apps tab now measures CPU power with the processor's energy counters instead of estimating it from battery draw, and shows where the power goes: apps, CPU idle, graphics, and screen & rest of the laptop. CPU power is also measured while plugged in.
- The idle baseline setting is now only used on PCs whose processor has no energy counters.

### Fixed

- A nearly idle app (often WattLens itself) no longer gets blamed for most of the battery draw. Screen and system power was being split between whatever apps used any CPU.

## [2.1.0] - 2026-11-22

### Added

- WattLens now has its own app icon for the executable, taskbar, and windows.
- An Inno Setup installer that installs per user, updates an existing install, and closes a running copy first.

## [2.0.0] - 2026-11-22

### Changed

- **Breaking:** WattLens now requires the .NET 11 Desktop Runtime (x64) instead of .NET 8.
- Updated `System.Management` to 11.0.0.
- `--snapshot` now uses made-up sample data by default. Use `--live-sensors` for real readings.

### Added

- Automated tests, CI, and tagged releases with a SHA-256 checksum.
- Project documentation, issue forms, and weekly dependency updates.

### Fixed

- `--snapshot` no longer writes to real history or saves changed settings.
- `--snapshot` now exits with an error file if rendering fails instead of hanging.
- Numeric settings now ignore `NaN` and infinity.

## 1.0.0

Initial version. It was not published as a GitHub release.

[2.2.0]: https://github.com/Yogpod/WattLens/releases/tag/v2.2.0
[2.1.0]: https://github.com/Yogpod/WattLens/releases/tag/v2.1.0
[2.0.0]: https://github.com/Yogpod/WattLens/releases/tag/v2.0.0
