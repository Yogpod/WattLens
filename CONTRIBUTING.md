# Contributing

## Setup

Install the .NET 11 SDK on Windows. `global.json` pins the SDK and selects Microsoft Testing Platform.

```
dotnet build WattLens.slnx -c Release
dotnet test --solution WattLens.slnx -c Release
```

## Guidelines

- Branch from `main` and open a pull request. CI must pass before merging.
- CI treats compiler warnings as errors.
- Keep logic separate from WPF and hardware access where practical, and add tests for it.
- Tests must not depend on the machine's battery, sensors, power plans, or user profile.
- Add user-visible changes to `CHANGELOG.md`.

## Privacy

Don't commit build output, local data, secrets, or real battery history. Screenshots must come from `WattLens.exe --snapshot <dir>` without `--live-sensors`. Check every image before committing it.

## Releases

1. Update `<Version>` in `src/WattLens/WattLens.csproj` and `CHANGELOG.md`, then merge to `main`.
2. Optionally run the **Release** workflow manually. Manual runs are dry runs that upload a 3-day artifact and publish nothing.
3. Push a tag matching the version, such as `v2.1.0`. A suffix such as `v2.1.0-rc.1` creates a prerelease.

The workflow rejects tags that don't match the project version or aren't on `main`.
