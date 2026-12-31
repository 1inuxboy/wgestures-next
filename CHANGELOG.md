# Changelog

All notable changes to **WGestures Next** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.9.0] - TBD (First Release of WGestures Next)

> Forked from [`qinxs/WGestures`](https://github.com/qinxs/WGestures) (`v1.8.4.0` / commit `ca610ee`, originally created by [YingDev](https://github.com/yingDev/WGestures)) under **GNU GPL v2.0**.

### Added
- **Modern .NET SDK build & unit test suite**: Migrated all projects to SDK-style `.csproj` targeting `.NET Framework 4.8` with `PackageReference` (`Newtonsoft.Json 13.0.3`, `NLua 1.7.3`) and added the `WGestures.Tests` xUnit test suite (87 tests).
- **Dynamic app path matching (`AppPathMatcher`)**: Added optional process-name fallback and dynamic path matching for MSIX and auto-updating Electron apps (e.g., Discord, Slack, VS Code), disabled by default to preserve backward compatibility.
- **Per-Monitor V2 DPI support**: Added Per-Monitor V2 DPI awareness and safe display-change handling for multi-monitor mixed-scaling Windows 10/11 setups.
- **ZIP config backup & transactional restore**: Added UI and service support to export `user-data` as a validated ZIP archive and restore with same-volume atomic replacement, pre-restore in-memory/disk backup, and rollback on failure (including hotkey conflict rollback).
- **Corrupted config auto-backup**: Automatically archives unreadable or incompatible `config.plist` / `gestures.wg2` files to `*.bak.<timestamp>` before resetting to defaults; preserves originals when locked or inaccessible.
- **Timed tray pause**: Added preset timed pause options in the system tray menu with automatic resume.
- **On-demand UAC elevation & UIPI hint**: Added a tray menu action to restart as administrator via standard UAC confirmation, plus a once-per-session gentle hint when gesturing over elevated windows.
- **GitHub Actions CI & portable release pipeline**: Added `.github/workflows/build.yml` for automated Release builds, unit tests, portable ZIP packaging, `SHA256SUMS.txt` generation, and tag-triggered GitHub Releases.

### Changed
- **Removed test root certificate & `uiAccess` requirement**: Removed build-time self-signing, `YingDevCA.cer` / `YingDevSPC.pfx` installation flow, and `uiAccess="true"` manifest requirement so the portable build runs directly as a standard user without modifying system trusted root certificates.
- **Disabled legacy auto-update endpoint**: Cleared legacy `yingdev.com` update check URL (`CheckForUpdateUrl=""`) and defaulted `AutoCheckForUpdate` to `false`.
- **Portable documentation & attribution**: Updated `README.md` and `绿色版使用说明.txt` with GPL-2.0 attribution, migration instructions, and UIPI security boundaries.

### Fixed
- **Legacy `gestures.wg2` path compatibility**: Normalized duplicate backslashes (`\\`) in legacy application paths during matching while keeping 100% compatibility with `config.plist` (v1) and `gestures.wg2` (v3).
- **Multi-monitor & diagonal gesture stability**: Fixed trajectory canvas offset on multi-monitor setups, diagonal gesture recognition drift, and gesture override hint issues.
- **Portable autostart self-healing**: Validated and atomically repaired startup shortcut executable paths and working directories after moving the portable folder, and guarded Settings UI against elevated scheduled tasks.

## [1.8.4.0] - Upstream Baseline (`qinxs/WGestures` @ `ca610ee`)

- Upstream portable green-edition baseline by `qinxs/WGestures`, based on `yingDev/WGestures` `1.8.4.0`.
