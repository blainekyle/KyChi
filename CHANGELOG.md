# Changelog

All notable changes to **KyChi** will be documented in this file.

## [0.1.1] — Custom Chrome, Brand Refresh & Navigation Fixes

### Added & Improved
- **Updated Brand Artwork & Dual Multi-Resolution Icons:** Baked in refined full-color (`kychi.color.svg` &rarr; `kychi.ico`) and monochrome (`kychi.02.svg` &rarr; `kychi-mono.ico`) vector marks across executables, shortcuts, inline header SVG (`paint-order="stroke fill"` for crisp rendering at `1×` DPI), and active/idle system tray icons.
- **Custom App-Chrome Windows Titlebar:** Adopted an integrated frameless Windows 11 DWM titlebar with full-height top-right **Minimize / Maximize-Restore / Close** controls aligned with the toolbar, Fitts's-law top-right corner Close targeting, multi-monitor taskbar-aware maximize bounds, and smooth `120 Hz` edge/corner resizing across the full desktop.
- **Refined Copy & Autolaunch Info Popover:** Replaced "autopilot" terminology throughout the app, HUD, and docs with **autolaunch / autolauncher**, tightened section sublines, and added an inline `(i)` hover/focus popover under *Quick-Launch Games*.

### Fixed
- **Expanded Library Controller & Keyboard Navigation:** Replaced conflicting scroll-snap and off-scrollport 2D hit-testing in *Expand Library* mode with deterministic `(row, col)` grid stepping and focus retention across row virtualization boundaries.

## [0.1.0] — Initial Early Preview

### Added
- **Console Frontend & Clean Teardown Lifecycle:** Native Windows `.NET 8` + Evergreen `WebView2` dashboard that shuts down `WebView2` once `chiaki-ng` starts streaming, falling back to a lightweight (&lt;10MB) background tray listener.
- **Automatic `chiaki-ng` Stream-Exit Cleanup:** Detects when a `chiaki-ng` stream ends, disconnects, or fails to connect and automatically closes the leftover `chiaki-ng` menu window before restoring KyChi (or exiting completely, per user preference).
- **Guided `chiaki-ng` Detection & Onboarding:** Scans `PATH`, default install directories, WinGet packages, and Windows Registry; offers guided official GitHub Release download or user-approved 1-click `winget install --id=StreetPea.chiaki-ng -e`.
- **1-Click Profile Discovery:** Discovers existing `chiaki-ng` registry profiles and Auto-Connect status in read-only mode (without reading PSN tokens, PINs, or registration keys).
- **Standard-User Multi-Monitor Placement:** Remembers your chosen monitor (defaulting to the monitor KyChi is on) and launches `chiaki-ng` directly on that display without administrator privileges.
- **PSN Recent Games Shelf & Row Virtualization:** Optional PSN account sync (OAuth refresh token encrypted locally via Windows DPAPI) with local thumbnail disk cache, trimmed 1-row default shelf, and row-virtualized expanded library that unloads off-screen artwork from RAM.
- **Closed-Loop PS5 OCR Game Autolauncher & Robot HUD:** Navigates PS5 Switcher, Home Screen Games row, and Game Library first-letter search using offline `Windows.Media.Ocr` (English PS5 UI, SDR & HDR normalized), complete with a click-through 6-frame animated Robot + DualSense HUD, temporary keyboard/mouse input shield, and instant `Esc` / gamepad takeover.
- **Official Branding & Windows Installer:** Custom `KyChi` geometric vector logo, multi-resolution Windows `.ico` (`16px`–`256px`), in-app Desktop/Start Menu shortcut generator, and per-user Inno Setup 6 Windows installer (`KyChi-Setup-v0.1.0-win-x64.exe`).
