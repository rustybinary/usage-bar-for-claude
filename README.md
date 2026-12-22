<p align="center">
  <img src="docs/icon.png" width="128" alt="Usage Bar for Claude icon">
</p>

<h1 align="center">Usage Bar for Claude</h1>

<p align="center">
  A tiny app for the macOS menu bar and the Windows taskbar that shows your<br>
  Claude plan usage at a glance: the current 5-hour session and the weekly limit.
</p>

<p align="center">
  <img alt="macOS 13+" src="https://img.shields.io/badge/macOS-13%2B-black">
  <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4">
  <img alt="Swift" src="https://img.shields.io/badge/Swift-5-orange">
  <img alt="C#" src="https://img.shields.io/badge/C%23-.NET%208-512BD4">
  <img alt="MIT License" src="https://img.shields.io/badge/license-MIT-blue">
</p>

> **Unofficial.** This is an independent project. It is not affiliated with, endorsed by,
> or supported by Anthropic. "Claude" is a trademark of Anthropic.

---

## Get it

| | Where it shows | How to install |
|---|---|---|
| **Windows 10 / 11** | In the taskbar, left of the clock | Run `UsageBarForClaude-Setup.exe` from [Releases](https://github.com/rustybinary/usage-bar-for-claude/releases) · [details](#install-on-windows) |
| **macOS 13+** | In the menu bar | Build from source with one command · [details](#install-on-macos) |

Both sign in to your Claude account once, refresh every 30 seconds, use the same colour
bands, and never use up any of your usage.

**Jump to:** [macOS](#what-it-shows-macos) · [Windows](#windows)

## What it shows (macOS)

```
◎ 5h 50%  7d 21%
```

- **◎** two rings that fill up as you use Claude: the **outer ring is the session**, the **inner ring is the week**, each in its colour band
- **5h** the current session (the rolling 5-hour window)
- **7d** the weekly limit across all models

Each number is colour-coded (the same bands are used on Windows):

| Usage | Colour |
|---|---|
| 0–50% | 🟢 Green |
| 51–75% | 🟡 Yellow |
| 76–90% | 🟠 Orange |
| 91–100% | 🔴 Red |

Click it for a dropdown with a progress bar and reset time for every limit your plan
has (for example per-model weekly limits or extra usage), plus Refresh, Sign In / Sign Out
and Launch at Login.

Figures refresh every 30 seconds, after the Mac wakes, and on demand (⌘R in the dropdown).

## Requirements (macOS)

- macOS 13 Ventura or later (Apple silicon or Intel)
- Apple's Command Line Tools, to compile it. Install them once with:
  ```
  xcode-select --install
  ```
- A Claude account that you can sign in to at claude.ai (built and tested with a paid plan)

## Install on macOS

```bash
git clone https://github.com/rustybinary/usage-bar-for-claude.git
cd usage-bar-for-claude
bash build.sh
```

`build.sh` compiles the app, signs it for your Mac only, installs it as
`~/Applications/UsageBarForClaude.app` and starts it. Run the same command again after
pulling updates.

There is no prebuilt download: building it yourself means macOS trusts it without
any "unidentified developer" warning, and you can read every line that runs.

## First run (macOS)

1. A **Sign in to Claude** window opens. Sign in exactly as you would on claude.ai.
2. The window closes by itself once you are in, and the numbers appear in the menu bar.
3. To place it next to another menu bar icon, hold **⌘** and drag it. macOS remembers the spot.
4. Optional: choose **Launch at Login** in the dropdown.

**If "Continue with Google" does not work inside the app**, use the email sign-in, or
choose **Sign In with Session Key…** from the dropdown:

1. Sign in to claude.ai in your normal browser.
2. Open Developer Tools → Application (Chrome) or Storage (Safari/Firefox) → Cookies → `https://claude.ai`.
3. Copy the value of `sessionKey` and paste it into the app.

## Windows

On Windows it sits right in the taskbar, just left of the clock, styled like the clock:

```
5h  36%  ▬▬▬|──────   resets 11:00 PM         ^  ENG  🔊  7:09 PM
7d   6%  ▬─|────────   resets Sat 2:30 PM                    30-11-2026
```

- **5h** the current session, **7d** the weekly limit, each with its % in its colour band
- when each one **resets**, written the way claude.ai's usage page writes it
- the **bar** is how much you've used; the **tick** is how much of that 5-hour or 7-day window has passed
- bar past the tick means you're using it faster than time passes; the panel then estimates
  **when you'd hit the limit** at this pace
- it follows the taskbar's light or dark mode and your display scaling

**Click** it for a panel with every limit, its bar, reset time and pace estimate, plus Refresh
and the usage page. **Right-click** for settings (sign in or out, Start with Windows, Quit). **Drag** it to move
it along the taskbar; it remembers the spot.

### Requirements (Windows)

- Windows 10 or 11, 64-bit
- Microsoft Edge WebView2 Runtime. It is built into Windows 11; on Windows 10 the app offers
  the download link if it is missing.

### Install on Windows

**Option 1: installer (easiest).** Open [Releases](https://github.com/rustybinary/usage-bar-for-claude/releases),
download `UsageBarForClaude-Setup.exe` and run it. It installs for your Windows account only (no
admin needed), adds a Start menu entry, can start the app when you sign in, and shows up in
**Settings → Apps** for uninstalling.

Windows may say **"Windows protected your PC"**, because the app is not signed with a paid
code-signing certificate. Click **More info → Run anyway**, or build it yourself instead.
(A portable `UsageBarForClaude-windows-x64.zip` is on the same page if you'd rather not install.)

**Option 2: build it yourself.**

1. Install the .NET 8 SDK once: `winget install Microsoft.DotNet.SDK.8`
2. Download this repo (**Code → Download ZIP**) and unzip it.
3. Double-click `windows\build.cmd`. It compiles the app, installs it to
   `%LOCALAPPDATA%\Programs\UsageBarForClaude` and starts it.

### First run (Windows)

A **Sign in to Claude** window opens. Sign in as you would on claude.ai; the window closes
by itself and the numbers appear in the taskbar. Right-click it and choose **Start with Windows**
if you want it there after every restart. The session-key sign-in works the same as on the Mac.

If your taskbar is on the side of the screen (Windows 10), it shows as a small floating card
just above the clock instead.

## How it works

The app keeps a hidden web view signed in to claude.ai. On each refresh it asks claude.ai
for the same figures that **Settings → Usage** shows:

```
GET https://claude.ai/api/organizations/{organization-id}/usage
```

The response contains a utilisation percentage and a reset time for each window
(`five_hour`, `seven_day`, and any others your plan has). The organisation ID is looked up
once with `GET /api/organizations` and remembered.

**Does it use up my limits?** No. It never sends a message to a model; it only reads the
usage figures, like opening the Usage page does.

> ⚠️ This endpoint is **not a documented or public API**. Anthropic can change or remove it at
> any time, and the app will then show `–` (macOS) or "Can't refresh" (Windows) until it is updated. Please review
> [Anthropic's Terms of Service](https://www.anthropic.com/legal/consumer-terms) and decide for
> yourself whether to use it. Use at your own risk.

## Privacy

- The only network requests go to `claude.ai`. There is no analytics, telemetry or server of any kind.
- Your sign-in stays on your computer, in the app's own web data:
  - macOS: `~/Library/WebKit/io.github.rustybinary.usage-bar-for-claude`
  - Windows: `%LOCALAPPDATA%\UsageBarForClaude\WebView2`
- Besides that, the app remembers only your organisation ID (so it can skip a lookup) and, on
  Windows, where you dragged the widget.
- **Sign Out** (the dropdown on macOS, the right-click menu on Windows) deletes the app's
  cookies and web data. Uninstalling on Windows removes them too.

## Settings

Edit the constants at the top of [`Sources/App.swift`](Sources/App.swift) (macOS) or in
[`windows/Settings.cs`](windows/Settings.cs) (Windows) and build again:

| macOS | Windows | Default | Meaning |
|---|---|---|---|
| `refreshInterval` | `RefreshSeconds` | `30` | Seconds between refreshes |
| `signedOutInterval` | `SignedOutRefreshSeconds` | `300` | Seconds between checks while signed out |
| `greenUpTo` | `GreenUpTo` | `50` | Highest percentage shown in green |
| `yellowUpTo` | `YellowUpTo` | `75` | Highest percentage shown in yellow |
| `orangeUpTo` | `OrangeUpTo` | `90` | Highest percentage shown in orange; above this is red |

If the dropdown or panel ever shows **"Last refresh failed: … HTTP 429"**, claude.ai is asking for
fewer requests. Raise `refreshInterval`.

## Troubleshooting

| You see | Try |
|---|---|
| `Sign in` in the menu bar | Choose **Sign In to Claude…** from the dropdown |
| `–` in the menu bar | Open the dropdown to see the error; check your connection, then **Refresh Now** |
| `…` for a long time | **Refresh Now**; if it persists, **Sign Out** and sign in again |
| `xcrun: error` when building | Install the Command Line Tools: `xcode-select --install` |
| "failed with error -600" at the end of the build | The app was still quitting; run `open ~/Applications/UsageBarForClaude.app` |
| Windows: it covers part of the taskbar | Drag it to a free spot, or right-click → **Reset position (next to the clock)** |
| Windows: "Sign in to Claude" on the taskbar | Click it and sign in |
| Windows: "Can't refresh" on the taskbar | Click it to see the error, then **Refresh** |
| Windows: "Windows protected your PC" | **More info → Run anyway**, or build it yourself |
| Windows: something else | Errors are written to `%LOCALAPPDATA%\UsageBarForClaude\error.log` |

## Project layout

```
Sources/App.swift          macOS: menu bar item, dropdown, sign-in, usage requests
Sources/Entry.swift        macOS: app entry point
Info.plist                 macOS: app metadata (menu bar only, no Dock icon)
AppIcon.icns               macOS: app icon
build.sh                   macOS: compile, sign, install and start

windows/TaskbarWidget.cs   Windows: the display inside the taskbar (numbers, pace bars, dragging)
windows/UsagePanel.cs      Windows: the panel that opens when you click it
windows/TrayApp.cs         Windows: runs the app: refreshing, sign-in flow, settings menu
windows/BrowserForm.cs     Windows: hidden WebView2 that talks to claude.ai
windows/Usage.cs           Windows: parsing, colours, pace forecast, the usage request
windows/Ui.cs              Windows: theme, shapes and the session-key dialog
windows/Native.cs          Windows: the Windows API calls for living in the taskbar
windows/Settings.cs        Windows: constants, settings file, Start with Windows
windows/build.cmd          Windows: compile, install and start
windows/installer.iss      Windows: the installer (Inno Setup)
.github/workflows/windows.yml   builds the Windows app and installer on GitHub and attaches them to releases
```

macOS: no Xcode project and no third-party packages, just AppKit, WebKit and ServiceManagement.
Windows: .NET 8 Windows Forms plus Microsoft's WebView2 package.

## Uninstall

**macOS**

1. Choose **Quit Usage Bar for Claude** from the dropdown (turn off **Launch at Login** first if you enabled it).
2. Delete `~/Applications/UsageBarForClaude.app`.
3. Optionally delete its data:
   ```bash
   rm -rf ~/Library/WebKit/io.github.rustybinary.usage-bar-for-claude
   defaults delete io.github.rustybinary.usage-bar-for-claude
   ```

**Windows**

If you used the installer: **Settings → Apps → Installed apps → Usage Bar for Claude → Uninstall**.
That removes the app, its Start menu entry, "Start with Windows" and its data. Otherwise:

1. Right-click it, untick **Start with Windows** if you enabled it, then choose **Quit Usage Bar for Claude**.
2. Delete `UsageBarForClaude.exe` (in `%LOCALAPPDATA%\Programs\UsageBarForClaude` if you used `build.cmd`).
3. Optionally delete its data folder: `%LOCALAPPDATA%\UsageBarForClaude`

## Contributing

Issues and pull requests are welcome, especially if the usage response format changes.

## License

[MIT](LICENSE) © 2026 rustybinary
