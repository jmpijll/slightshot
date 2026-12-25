# Slightshot for Windows

Slightshot for Windows is a native .NET 10 WPF tray application matching the
macOS 15+ workflow, toolbar layout, shared vector icons, annotation geometry,
clipboard image editor, and timed video editor. It targets Windows 11 on x64 and
ARM64 (API baseline Windows 10 build 19041) with pure WPF and native Win32 APIs
(no `System.Windows.Forms` dependency).

## Download and updates

The [latest release](https://github.com/jmpijll/slightshot/releases/latest)
provides both per-user installers and single-file portable ZIPs:

| Architecture | Per-user installer | Portable ZIP |
| --- | --- | --- |
| x64 (Intel / AMD) | `Slightshot-windows-x64-setup.exe` | `Slightshot-windows-x64.zip` |
| ARM64 (Windows on Arm) | `Slightshot-windows-arm64-setup.exe` | `Slightshot-windows-arm64.zip` |

Both formats bundle the compressed self-contained .NET 10 runtime — no separate
.NET installation is required. ARM64 builds are cross-compiled and inspected in
CI, but have not yet received native ARM64 desktop acceptance.

Windows builds are currently unsigned previews and update manually.
**Check for Updates…** in the tray menu or Settings queries GitHub's latest
release API (10-second timeout, no background polling, prereleases ignored) and
opens the release page when a newer `MAJOR.MINOR.PATCH` version is available.

## Installer

Setup installs per-user into `%LOCALAPPDATA%\Programs\Slightshot` without
administrator rights:

- Adds a Start menu shortcut and an optional desktop shortcut.
- Leaves launch at login opt-in inside the app.
- Refuses to install, upgrade, or uninstall while Slightshot is running
  (`Local\Slightshot` mutex) so an active capture or recording is never closed.
- Allows upgrades and same-version repairs; rejects downgrades.
- Preserves `%LOCALAPPDATA%\Slightshot\settings.json` and saved captures across
  upgrades and uninstalls.
- Uninstall via **Windows Settings → Apps → Installed apps** removes the
  installed app, shortcuts, URL scheme registration, and only a launch-at-login
  entry pointing to that installed copy (leaving a separate portable copy's
  startup entry untouched).

Corrupt or out-of-range settings are backed up to
`settings.corrupt-<date>-<time>.json` and recovered cleanly with a one-time
notification.

## Run and build

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on
Windows and run:

```powershell
dotnet run --project Windows/Slightshot
```

From macOS or Linux, core tests and cross-compilation run without Windows:

```bash
dotnet run --project Windows/Slightshot.Core.Tests -c Release
dotnet build Windows/Slightshot -c Release
```

### Launching, CLI, and `slightshot://` URLs

Slightshot lives in the notification area (`Local\Slightshot` single-instance
mutex). Double-click its tray icon or press a global shortcut:

- **Ctrl+Shift+9**: select area (also triggered by launching `Slightshot.exe` a
  second time)
- **Ctrl+Shift+8**: save display under pointer
- **Ctrl+Shift+7**: copy display under pointer

Command-line flags (`--capture-area`, `--capture-full`, `--copy-full`) and
`slightshot://` URLs (`slightshot://area`, `slightshot://full`,
`slightshot://copy`) forward commands to a running instance or execute on
startup. Unknown arguments on a second launch exit with code `2`.

In **Settings → Shortcuts**, global shortcuts accept Ctrl, Shift, Alt, Win, and
standalone Print Screen (if Windows 11's **Settings → Accessibility → Keyboard →
Use the Print screen key to open screen capture** is turned off). Unexpected
errors dismiss any active overlay, log to
`%LOCALAPPDATA%\Slightshot\Logs\errors.log`, and keep the tray app running.

### Packaging and installer builds

Publish compressed self-contained single-file binaries and package ZIPs:

```powershell
dotnet publish Windows/Slightshot -c Release -r win-x64 -p:PublishProfile=Portable -o Windows/artifacts/win-x64
dotnet publish Windows/Slightshot -c Release -r win-arm64 -p:PublishProfile=Portable -o Windows/artifacts/win-arm64
python Scripts/package_windows.py Windows/artifacts/win-x64 Windows/artifacts/Slightshot-windows-x64.zip --architecture x64
python Scripts/package_windows.py Windows/artifacts/win-arm64 Windows/artifacts/Slightshot-windows-arm64.zip --architecture arm64
```

`Scripts/package_windows.py` verifies the output contains only `Slightshot.exe`
with a valid PE header matching the target architecture.

To compile per-user installers on Windows with
[Inno Setup 7.1.0](https://jrsoftware.org/isdl.php) and PowerShell 7:

```powershell
$version = ([xml](Get-Content Windows/Slightshot/Slightshot.csproj -Raw)).Project.PropertyGroup.Version
./Scripts/build_windows_installer.ps1 -Runtime win-x64 -Version $version -PublishDirectory Windows/artifacts/win-x64 -OutputDirectory Windows/artifacts/installers -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
./Scripts/build_windows_installer.ps1 -Runtime win-arm64 -Version $version -PublishDirectory Windows/artifacts/win-arm64 -OutputDirectory Windows/artifacts/installers -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

## Capture and editor shortcuts

Every monitor receives its own per-monitor-DPI frozen overlay with shared
original vector icons (`Resources/UI/icons.json`), 12 colour swatches, 1–12 pt
thickness (resizable by scroll wheel), 8 selection handles, and a pixel loupe.
Cancelling Save As/Print or hitting a write error restores the frozen selection
and annotations for retry.

| Shortcut | Action |
| --- | --- |
| Ctrl+A | Select active display |
| Ctrl+C | Copy selection (bitmap + PNG) |
| Ctrl+S / Ctrl+Shift+S | Save / Save as… (PNG, JPEG, LZW TIFF) |
| Ctrl+P | Print |
| Ctrl+Z / Ctrl+Y / Ctrl+Shift+Z | Undo / Redo annotation |
| Ctrl+X / Esc / Right-click | Cancel |
| Enter / Ctrl+Enter (typing text) | Newline / commit text |

## Screen recording

Select an area and click **Record** to start a silent H.264 MP4 capture using
the native Windows `MediaStreamSource` / `MediaTranscoder` pipeline (no external
encoder binary). All Slightshot windows are excluded via
`SetWindowDisplayAffinity`.

- **Bounded frame storage**: capture uses a lazy pool of at most 4 exact-sized
  BGRA buffers (~126.56 MiB ceiling at 4K), returning each buffer only from
  `MediaStreamSample.Processed` so long recordings do not churn per-frame
  allocations.
- **Even dimensions**: odd selections drop 1 pixel at the edge rather than
  resampling, matching the recording outline.
- **Video editor**: after Stop, trim start/end, place timed annotations, and
  export in **Small & fast** (1280 px / 15 fps), **Balanced** (1920 px / 24 fps),
  or **High quality** (4096 px / 30 fps).
- **Crash & sign-out recovery**: `%TEMP%\Slightshot-Recording-*` folders hold an
  exclusive lock and are cleaned up on next launch after a crash. On Windows
  sign-out/restart, an active recording is finalized and offered for recovery at
  next launch.

## Validation

Shipping `Slightshot.exe` does not contain smoke tests. Native UI, shortcut,
single-instance, clipboard editor, recording, timed video editor, 4K benchmark,
and delayed-capture harnesses live in the separate `Windows/Slightshot.SmokeTests`
project and run on `windows-latest` in CI:

```powershell
dotnet run --project Windows/Slightshot.Core.Tests -c Release
dotnet build Windows/Slightshot -c Release
dotnet build Windows/Slightshot.SmokeTests -c Release
```
