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
  - **Live progress.** The Status column and the tray tooltip show download and install progress (for example
    `45 MB / 210 MB`).
  - **One operation at a time**, even across TrayHub processes. App Installer, which replaces winget itself, always
    runs last and is checked afterwards to confirm it really updated.
  - A package that prints nothing for 15 minutes is stopped and marked failed, so one bad installer can't block the
    rest. **Stop** in the window or the tray menu cancels the whole run.
  - Errors show winget's own message, not just an exit code.

## Dependencies

TrayHub sets up what it needs:

- **Package dependencies.** winget, Scoop, Chocolatey and npm each install the dependencies a package declares
  (VC++ runtimes, .NET, MSIX frameworks, Windows features, node modules) as part of the update.
- **Missing package managers.** Settings → Package managers offers **Install …** for each one that is missing:
  winget (it repairs App Installer and its frameworks), Scoop (also adds git, which it needs for buckets),
  Chocolatey and Node.js/npm. If winget itself is missing, a warning at the top of the tray menu offers to install it.
- **Utilities.** **Install …** in the Utilities menu installs winget first if it's missing, then the tool.
- **TrayHub's own needs.** `Install.ps1` installs winget and the .NET 8 Desktop Runtime if they're missing. If the
  .NET SDK isn't installed either, it downloads the prebuilt release instead of building from source.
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

Clone the repo, or download it as a ZIP, then run:

```powershell
.\Install.ps1              # install dependencies, install per-user, start with Windows, launch
.\Install.ps1 -Uninstall   # remove
```

No admin rights are needed.

Left-click the tray icon to open the updates window. Right-click it for everything else.

## Testing

- `TrayHub.exe --dump out.txt` runs every check without the UI and writes what it found.
- `TrayHub.exe --snapshot out.png` renders the updates window after a real check.
- `TrayHub.exe --upgrade <package id> log.txt` updates one package through the same code path as the window,
  writing progress and the result to `log.txt`.

## Licence

MIT
