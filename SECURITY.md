# Security Policy

## Supported versions

Only the latest release receives security fixes.

## Reporting a vulnerability

Please don't describe vulnerabilities in a public place or a regular issue. Contact the repository owner directly through GitHub and include the affected version, steps to reproduce, and the likely impact.

Remove personal data from reports, including battery history, logs, device identifiers, and local file paths.

## Scope

WattLens runs with your normal user permissions and has no networking code. It reads battery, thermal, process, and event-log information, runs `powercfg`, stores data in `%LOCALAPPDATA%\WattLens`, and can add itself to your user startup entries when you ask it to.
