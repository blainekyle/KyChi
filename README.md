<p align="center"><img src="kychi.color.svg" width="108" height="108" alt="KyChi Logo" /></p>

<h1 align="center">KyChi</h1>

<p align="center"><strong>A modern, disappearing couch-friendly Windows launcher for PlayStation Remote Play (<a href="https://github.com/chiaki-ng/chiaki-ng">chiaki-ng</a>)</strong></p>

<p align="center"><a href="#download--install"><img src="docs/badges/badges.svg" width="804" height="22" alt="Release v0.1.1 | Platform: Windows 10 / 11 x64 | Backend: official chiaki-ng | In-Game Listener: <10 MB | License: MIT" style="max-width:100%;height:auto;" /></a></p>

<p align="center"><a href="#download--install"><strong>Download Installer</strong></a> &bull; <a href="#why-does-kychi-exist"><strong>Why KyChi?</strong></a> &bull; <a href="#how-it-works-in-plain-english"><strong>How It Works</strong></a> &bull; <a href="#first-time-setup"><strong>Quick Setup</strong></a> &bull; <a href="#screenshots"><strong>Screenshots</strong></a></p>

---

<p align="center"><img src="docs/screenshots/dashboard-main.png" width="100%" alt="KyChi Main Console & Quick-Launch Games Dashboard" /></p>

> **Early Preview (`v0.1.1`):** KyChi is functional and actively being polished! Everything you need for daily console & game launching is working today, with additional UI polish and multi-language PS5 OCR support planned for upcoming releases. Bug reports and feedback on [GitHub Issues](https://github.com/blainekyle/KyChi/issues) are very welcome.

---

## Download & Install

Grab the latest **`v0.1.1`** build from the [**GitHub Releases Page**](https://github.com/blainekyle/KyChi/releases/latest):

| Package | Best For | Details |
| :--- | :--- | :--- |
| **[`KyChi-Setup-v0.1.1-win-x64.exe`](https://github.com/blainekyle/KyChi/releases/latest)** | **Most Users (Recommended)** | Standard Windows installer. Installs cleanly with **no admin UAC prompt**, creates Start Menu & optional Desktop shortcuts, and **includes everything needed** (no separate `.NET` download required). |
| **[`KyChi-Portable-v0.1.1-win-x64.zip`](https://github.com/blainekyle/KyChi/releases/latest)** | **Portable / USB / No-Install** | Self-contained folder—just unzip anywhere and run `KyChi.exe`. No `.NET` install required. |
| **[`KyChi-Lite-net8-v0.1.1-win-x64.zip`](https://github.com/blainekyle/KyChi/releases/latest)** | **Power Users (~7 MB)** | Lightweight archive if you already have the Microsoft [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) installed. |

*System requirements: Windows 10 (version 2004+) or Windows 11 (64-bit). Windows 10/11's built-in Microsoft Edge WebView2 runtime is used for the UI.*

---

## Why Does KyChi Exist?

[**`chiaki-ng`**](https://github.com/chiaki-ng/chiaki-ng) is an open-source PlayStation 5 and PlayStation 4 Remote Play client for PC—fast, low-latency, and HDR-capable.

However, if you play regularly from a couch controller or a multi-monitor Windows desk, `chiaki-ng` on its own has a few everyday friction points:

1. **It always opens on Monitor 1:** Move `chiaki-ng` to a secondary TV or side monitor, close it, and next session it snaps right back to your primary display.
2. **You can't click a game on PC and wake straight into it:** You connect to the console first, wait, and navigate PlayStation menus yourself every time.
3. **Leftover menu windows when you finish playing:** Closing or disconnecting a Remote Play stream drops back to `chiaki-ng`'s small setup window instead of closing cleanly.
4. **Typical game launchers hog memory while you play:** Most modern launchers wrap a heavy Electron/Chromium browser that stays open in the background eating hundreds of megabytes of RAM and GPU resources during your game.

**KyChi fixes all four—without modifying, forking, or bundling `chiaki-ng`.**

KyChi sits in front of your official `chiaki-ng` installation as a sleek, controller-ready dashboard. You pick your console or game, KyChi launches `chiaki-ng` on the right screen, and then KyChi fully exits its own UI window to liberate system resources for smooth streaming, leaving a tiny (&lt;10MB) listener to re-open itself when your stream ends.

---

## How It Works (In Plain English)

### 1. The "Disappearing" Launcher
When KyChi is open on your screen, it draws a gamepad-friendly interface using Windows' built-in WebView2 engine. Once you launch a stream:
- KyChi hands focus cleanly to `chiaki-ng` and shuts down WebView2 (every owned graphical browser subprocess exits).
- A tiny silent tray listener waits in the background until your stream ends.
- When you disconnect from your PS5/PS4, KyChi automatically closes `chiaki-ng`'s leftover menu window and either **reopens the KyChi dashboard** or **exits completely**—your choice in Settings.

### 2. Multi-Monitor Placement Memory
Want Remote Play on Monitor 2 or your living-room TV? Just drag KyChi onto that screen (or pick a specific display in Settings) and hit **Play**. KyChi pre-configures `chiaki-ng`'s window geometry before launch so fullscreen streams land on the exact monitor you chose—every session, without requiring administrator privileges.

### 3. Your PlayStation Games Shelf (Optional PSN Sync or Manual Pins)
- **Optional PSN Link:** Sign into PlayStation in your own browser and paste your session token once. KyChi pulls your **Recently Played Games**, playtimes, and official cover art—encrypting your token locally on your PC with **Windows DPAPI** (only your Windows login can decrypt it, and it is never sent anywhere except Sony's official API).
- **Smart Memory Trimming:** By default, KyChi shows a clean single row of your latest games. Expanding your full library loads **one row at a time**, preloading neighbor rows from a local disk cache while unloading hidden rows from RAM.
- **No PSN? No Problem:** You can also pin any PS5/PS4 game title manually without connecting a PSN account.

### 4. One-Click Direct Game Autolaunch (PS5)

<p align="center"><img src="docs/screenshots/autolaunch-hud.png" width="100%" alt="KyChi Robot + DualSense Autolauncher HUD" /></p>

PlayStation doesn't expose a network command to boot a specific game remotely—so KyChi includes a clean screen-guided autolauncher:
- When you click **Launch Game** on a game card, KyChi connects via `chiaki-ng` and displays a transparent **Robot + DualSense HUD** at the top of the stream (temporarily shielding stray keyboard/mouse clicks so you don't bump it).
- Using Windows' built-in offline screen reader (**Windows OCR**—no cloud uploads, works in both SDR and HDR), KyChi reads the PS5 menus step-by-step and verifies every move:
  1. **Fastest — PS5 Switcher:** Checks your Control Center **Switcher** first and selects *Resume Game* / *Play Game* (safely ignoring *Close Game*).
  2. **Fallback — PS5 Home Row:** If the game isn't in your Switcher, hops to the PS5 **Games** home row (automatically backing out of sub-cards or switching off the *Media* tab if needed).
  3. **Deep Library — First-Letter Search:** If the game isn't on your Home row, enters **Game Library**, selects **Search**, types just the **first letter** of the game to pull up a short filtered list, verifies the game's title page & active **Play Game** button, and launches it!
- Once your game starts, the banner turns green (**`CONTROLLER IS YOURS!`**), releases input locks, and closes the overlay.
- **Manual Takeover Anytime:** Press **`Esc`** or **any button on your controller** at any time and the autolauncher yields control immediately.
- *Note: PS5 Game Autolaunch currently expects your PS5 console language to be set to **English** (multi-language UI support is on the roadmap).*

---

## First-Time Setup

### Step 1: Install Official `chiaki-ng` (Guided on First Launch)
To keep your system safe and up to date, KyChi **never bundles third-party Remote Play binaries**. If `chiaki-ng` isn't on your PC yet, KyChi automatically pops up a friendly setup guide offering two official choices:
1. Open the [Official `chiaki-ng` GitHub Releases](https://github.com/chiaki-ng/chiaki-ng/releases) page in your browser, install it, and click **Continue / Re-check**.
2. Or click **Approve & Install via `winget`** to let Windows Package Manager install the official `StreetPea.chiaki-ng` package for you.

<p align="center"><img src="docs/screenshots/onboarding-modal.png" width="88%" alt="KyChi Guided chiaki-ng Onboarding Modal" /></p>

### Step 2: Turn On "Auto-Connect" in `chiaki-ng` Once
Open `chiaki-ng` once (you can click **Open chiaki-ng** right inside KyChi):
1. Register/pair your PS5 or PS4 if you haven't already.
2. Open `chiaki-ng` **Settings &rarr; Config**, make sure your profile has **Auto-Connect** checked (choose your console under *Auto-Connect Console*), and close `chiaki-ng`.
*(Why? On Windows, `chiaki-ng` selects consoles reliably from the command line by switching `--profile <name>` paired with Auto-Connect!)*

### Step 3: Import & Play!
Click **Re-check** in KyChi—it will automatically detect your `chiaki-ng` profile and offer a **1-click Import** button. Hit **Play** on your console card (or **Launch Game** on any game card) and enjoy!

---

## Screenshots

| Main Dashboard & Game Shelf | Lifecycle & Display Settings |
| :---: | :---: |
| <img src="docs/screenshots/dashboard-main.png" alt="Main Dashboard" /> | <img src="docs/screenshots/settings-drawer.png" alt="Settings Drawer" /> |

| First-Run `chiaki-ng` Setup Guide | Closed-Loop PS5 Autolauncher HUD |
| :---: | :---: |
| <img src="docs/screenshots/onboarding-modal.png" alt="Onboarding Modal" /> | <img src="docs/screenshots/autolaunch-hud.png" alt="Autolauncher HUD" /> |

---

## Controls & Shortcuts Inside KyChi

| Input | Action |
| :--- | :--- |
| **D-Pad / Left Stick / Arrow Keys** | Move across console cards, game cards, and modals |
| **Cross (`A`) / `Enter`** | Launch focused console or game |
| **Triangle (`Y`) / `E`** | Edit focused console card (nickname, cover art, monitor, theme) |
| **Circle (`B`) / `Escape`** | Close active modal/drawer (or collapse expanded game library) |
| **Options (`Start`) / `S`** | Open Launcher Settings drawer |
| **`N`** | Add a new console profile |
| **`R`** | Re-check `chiaki-ng` installation & profiles |

---

## Privacy & Security

- **No Bundled Binaries or Unofficial Mirrors:** KyChi only launches your local official `chiaki-ng` installation and only links to `github.com/chiaki-ng/chiaki-ng` or official `winget` (`StreetPea.chiaki-ng`).
- **Read-Only Registry Discovery:** When discovering existing `chiaki-ng` profiles, KyChi reads only profile names, console nicknames, PS4/PS5 model flags, and Auto-Connect booleans—it **never** reads your `chiaki-ng` registration keys or PSN credentials.
- **Local-Only Encrypted Storage:** Your settings live in plain JSON at `%APPDATA%\KyChi\config.json`. Optional PSN OAuth tokens are encrypted locally via **Windows DPAPI (`CurrentUser`)** in `%APPDATA%\KyChi\psn_tokens.bin`, and OCR runs locally offline via Windows' built-in `Windows.Media.Ocr` engine.

---

<details>
<summary><strong>Technical Architecture &amp; Building From Source (For Developers)</strong></summary>

<br />

### Stack Overview
- **Host:** `.NET 8` (`net8.0-windows10.0.19041.0`) headless WinForms `ApplicationContext` + native Win32 P/Invoke (`SetWindowPos`, `UpdateLayeredWindow`, `SetWindowDisplayAffinity`, `SendInput`, `WH_KEYBOARD_LL`/`WH_MOUSE_LL`, `XInput`).
- **UI:** Vanilla ES2023 HTML/CSS/JS served over a virtual host (`https://kychi.local/`) inside Microsoft Edge **WebView2**—no localhost ports, no Node/npm build chain, and WebView2 teardown during active gameplay.
- **OCR:** Built-in WinRT `Windows.Media.Ocr` (no bundled ML model weights) with custom SDR/HDR contrast normalization and PS5 geometric focus-border detection.

### Build, Test & Package Installer Locally

Prerequisites: [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) on Windows 10/11, plus [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`) if compiling the `.exe` installer.

```powershell
# Run in development
dotnet run --project src/KyChi/KyChi.csproj

# Run the automated xUnit test suite
dotnet test KyChi.sln -c Release

# Build full v0.1.1 release suite (Setup .exe + Portable .zip + Lite .zip + SHA256SUMS.txt in ./dist)
pwsh -File ./scripts/package-release.ps1 -Version 0.1.1
```

</details>

---

## License

Released under the [MIT License](LICENSE). KyChi is an independent community frontend and is not affiliated with Sony Interactive Entertainment or the `chiaki-ng` maintainers.
