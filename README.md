# TrayHub

![TrayHub updates window](docs/screenshot.png)

A free, open-source tray app for Windows, inspired by Vorssaint on macOS: one icon for **every app and
package update**, plus quick access to your everyday utilities.

## What it does

- **Updates in one place.** It checks winget (which covers most installed desktop apps), Scoop, Chocolatey and
  global npm packages. You get one list with a checkbox per update, plus **Update selected** and **Update all**.
  A red badge on the tray icon shows the count, and a notification appears when new updates show up.
  Background checks run every 1, 3, 6, 12 or 24 hours (6 by default).
  - winget upgrades run silently, one package at a time. Installers that need admin rights show their own UAC prompt.
  - Chocolatey upgrades run together in one admin window, so you approve UAC once.
  - **Ignore selected** hides an update you don't want, and Settings → Clear ignored list brings it back.
  - It also lists packages that `winget upgrade --all` skips (for example Android Studio), and updates them by id.
- **Utilities menu.** It launches PowerToys (Command Palette, Awake, FancyZones…), EarTrumpet (per-app volume),
  Ditto (clipboard history), Espanso (text snippets), DropPoint (file shelf), Bulk Crap Uninstaller,
  UniGetUI and WinPulse. Any tool that isn't installed appears as **Install …**, which installs it with winget.
- **Windows shortcuts.** It opens Windows Update, Installed apps, Startup apps, Volume mixer, Storage, Power and Task Manager.
- **Keep awake.** This toggle stops the PC and screen from sleeping. The icon turns green while it's on.

Package managers you don't have are detected and skipped. There is no telemetry and no account. Settings are in
`%APPDATA%\TrayHub\settings.json`.

## Footprint

TrayHub is built to sit in the tray all day:

- **About 8 MB of working set at idle**, measured on an XPS 15 at 200% scaling. The updates window and the menu are
  thrown away when you close them, and memory is handed back to Windows after each burst of work.
- **No CPU at idle** (0.000 s over 30 s). The process runs in Windows efficiency mode (EcoQoS) at below-normal priority.
  Efficiency mode is switched off only while updates install, so installers aren't slowed down.
- **No polling.** A timer compares timestamps every 15 minutes. Package managers only run when a check is due.
- **Battery aware.** On battery, background checks wait until you plug in, unless the last check is over a day old.

## Install

Requires the .NET 8 Desktop Runtime (`winget install Microsoft.DotNet.DesktopRuntime.8`).

```powershell
.\Install.ps1              # build, install per-user, start with Windows, launch
.\Install.ps1 -Uninstall   # remove
```

Left-click the tray icon to open the updates window. Right-click it for everything else.

## Testing

- `TrayHub.exe --dump out.txt` runs every check without the UI and writes what it found.
- `TrayHub.exe --snapshot out.png` renders the updates window after a real check.

## Licence

MIT
