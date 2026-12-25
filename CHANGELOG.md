# Changelog

All notable changes to **KyChi** will be documented in this file.

## [0.1.0] — Initial Early Preview

### Added
- **Zero-Overhead Console Frontend & Lifecycle:** Native Windows `.NET 8` + Evergreen `WebView2` dashboard that completely tears down `WebView2` (`0% GPU` / `0 MB WebView RAM`) as soon as `chiaki-ng` starts streaming, falling back to a zero-polling background tray listener.
- **Automatic `chiaki-ng` Stream-Exit Cleanup:** Detects when a `chiaki-ng` stream ends, disconnects, or fails to connect and automatically closes the leftover `chiaki-ng` menu window before restoring KyChi (or exiting completely, per user preference).
- **Guided `chiaki-ng` Detection & Onboarding:** Scans `PATH`, default install directories, WinGet packages, and Windows Registry; offers guided official GitHub Release download or user-approved 1-click `winget install --id=StreetPea.chiaki-ng -e`.
- **1-Click Profile Discovery:** Discovers existing `chiaki-ng` registry profiles and Auto-Connect status in read-only mode (without reading PSN tokens, PINs, or registration keys).
- **Zero-Privilege Multi-Monitor Placement:** Remembers your chosen monitor (defaulting to the monitor KyChi is on) and launches `chiaki-ng` directly on that display without admin privileges.
- **PSN Recent Games Shelf & Row Virtualization:** Optional PSN account sync (OAuth refresh token encrypted locally via Windows DPAPI) with local thumbnail disk cache, trimmed 1-row default shelf, and row-virtualized expanded library that unloads off-screen artwork from RAM.
- **Closed-Loop PS5 OCR Game Autopilot & Robot HUD:** Navigates PS5 Switcher, Home Screen Games row, and Game Library first-letter search using offline `Windows.Media.Ocr` (English PS5 UI, SDR & HDR normalized), complete with a click-through 6-frame animated Robot + DualSense HUD, temporary keyboard/mouse input shield, and instant `Esc` / gamepad takeover.
- **Official Branding & Windows Installer:** Custom `KyChi` geometric vector logo, multi-resolution Windows `.ico` (`16px`–`256px`), in-app Desktop/Start Menu shortcut generator, and per-user Inno Setup 6 Windows installer (`KyChi-Setup-v0.1.0-win-x64.exe`).
