# Slightshot for Windows

The Windows app is a native .NET 10 WPF tray application. It starts from the
same capture workflow as the Mac app, with floating controls, matching tool
order, colours, selection geometry and familiar keyboard interactions. Use a
supported Windows 11 release on x64 or ARM64. The app's Windows API baseline is
Windows 10 version 2004 (build 19041); that is not a promise of support for every
Windows 10 edition. Microsoft's [.NET 10 supported operating systems](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md)
limit Windows 10 support to certain Enterprise/LTSC editions.

## Download and updates

The [latest release](https://github.com/jmpijll/slightshot/releases/latest) offers
[x64 setup](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-x64-setup.exe)
and [ARM64 setup](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-arm64-setup.exe).
Choose x64 for an Intel/AMD PC or ARM64 for a Windows on Arm PC, quit any running
Slightshot copy, then run setup. See [Installer](#installer) for upgrades and
switching from portable to installed.

Portable [x64 ZIP](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-x64.zip)
and [ARM64 ZIP](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-arm64.zip)
downloads remain available. Extract the ZIP and double-click its only file,
`Slightshot.exe`. Setup and the portable app both bundle the .NET runtime;
you do not need to install it separately.

The ARM64 payload is cross-built and inspected; it has not yet received native
ARM64 desktop acceptance.

Windows preview binaries, including setup, are unsigned. An installer does not
remove Windows security warnings. Updates are downloaded manually from
[Releases](https://github.com/jmpijll/slightshot/releases).
**Check for Updates…** in the tray menu or General settings sends one request to
GitHub's latest-release API, waits at most 10 seconds, and compares its
`MAJOR.MINOR.PATCH` tag with the running version. It reports that Slightshot is
up to date, or names the newer version and offers to open its release page.
Prerelease tags are never offered. A network failure, timeout or unexpected
response says so and offers the Releases page instead. The request has no
authentication and carries only a `Slightshot/<version>` User-Agent; there is
no background polling. About and Settings show the version embedded in the
running executable.
See the [update check dialogs and native validation](review/windows-update-check/README.md).

See the [1.7.0 published-file validation and native editor evidence](review/releases/v1.7.0/README.md).

## Installer

Setup installs to `%LOCALAPPDATA%\Programs\Slightshot` for the current user,
without administrator rights. It adds a Start menu shortcut and offers an
optional desktop shortcut. Launch at login remains an opt-in setting inside
the app; setup does not enable it.

Quit Slightshot from its notification-area menu before installing, upgrading or
uninstalling. Setup refuses to continue while the app is running, so an active
screenshot or recording is not forcibly closed. Run a newer setup over the
existing installation to upgrade. Reinstalling the same version is allowed;
downgrades are rejected. Settings live separately in
`%LOCALAPPDATA%\Slightshot\settings.json` and are preserved, as are saved
screenshots and recordings.

If that file cannot be read, Slightshot copies it to
`settings.corrupt-<date>-<time>.json` in the same folder, starts with the
defaults and shows a notification once. Individual invalid values, such as an
empty shortcut, an unknown image format or a line width outside 1–12, are reset
or brought into range while the other settings are kept. The original file is
copied the same way, and the notification names the changed settings.

Remove the installed app through **Windows Settings › Apps › Installed apps**.
Uninstall removes the installed program, its shortcuts and a launch-at-login
entry that points to that installation. It leaves settings and saved captures
in place. A launch-at-login entry for a different portable copy is not removed
or silently moved. When switching from portable to installed, turn launch at
login off in the portable app before quitting it, then enable it in the
installed app if desired.

For development builds, download the `Slightshot-windows-installers` artifact
from a successful Windows workflow run. These unsigned setup packages use the
same packaging path as the published releases; use the versioned downloads above
for a released build.
Native x64 installation, upgrade and uninstall checks are recorded in the
`windows-installer-evidence` artifact. The ARM64 installer is built and inspected
on the x64 runner; running it requires an ARM64 Windows PC.

See the [actual light/dark setup screenshots and lifecycle validation](review/windows-installer/README.md)
for the reviewed installer build.

## Run and build

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on
Windows, then run from this repository:

```powershell
dotnet run --project Windows/Slightshot
```

Slightshot appears in the notification area. Double-click its icon or press
**Ctrl+Shift+9** to select an area. **Ctrl+Shift+8** saves the display under the
pointer; **Ctrl+Shift+7** copies it. These shortcuts can be changed in Settings.
If another app owns a shortcut, the tray reports it and remains available.
On first launch, a notification names the capture shortcut.

Starting Slightshot again while it runs, for example from the Start menu when
its icon is hidden in the notification-area overflow, starts an area capture in
the running app. `Slightshot.exe --capture-area`, `--capture-full` and
`--copy-full` select an area, save the display under the pointer or copy it.
A second launch forwards the command to the running app and exits; a first
launch runs it after starting. Other arguments are ignored on a first launch;
a second launch with them exits without a command.

If Slightshot hits an unexpected error, it closes the open capture, shows one
message and keeps running in the notification area with its shortcuts.
Errors are logged to `%LOCALAPPDATA%\Slightshot\Logs\errors.log`.

To change a global shortcut, click its field in **Settings → Shortcuts** and
press a key with Ctrl, Shift, Alt or Win. Both Windows keys work, and modifiers
can be combined. Print Screen also works on its own, as in Lightshot's default.
Windows 11 opens its own screen capture on Print Screen unless **Settings →
Accessibility → Keyboard → Use the Print screen key to open screen capture** is
off. That setting is on by default in Windows 11, and Windows keeps the key even
though another app registered it. While it is on, Slightshot reports Print Screen
as unavailable, and Settings explains the setting and links to it. Close Settings to activate the new shortcuts. Escape clears
the focused field; pressing a modifier alone keeps the existing assignment.
Windows-reserved combinations may remain unavailable.

Create a portable app that includes its runtime:

```powershell
dotnet publish Windows/Slightshot -c Release -r win-x64 -p:PublishProfile=Portable -o Windows/artifacts/win-x64
dotnet publish Windows/Slightshot -c Release -r win-arm64 -p:PublishProfile=Portable -o Windows/artifacts/win-arm64
python Scripts/package_windows.py Windows/artifacts/win-x64 Windows/artifacts/Slightshot-windows-x64.zip --architecture x64
python Scripts/package_windows.py Windows/artifacts/win-arm64 Windows/artifacts/Slightshot-windows-arm64.zip --architecture arm64
```

The publish profile creates one `Slightshot.exe`, including its managed assemblies,
native libraries and .NET runtime. The package script rejects loose dependencies,
missing executables and mismatched architectures before creating a ZIP with that
one file at its root. CI uses the same profile for review artifacts and releases.

The portable `Slightshot.exe` runs from any folder without administrator rights.
On first launch, .NET extracts bundled native libraries into its cache
under `%TEMP%/.net`; later launches reuse that cache. Launch at login is available
in Settings. It starts the copy you enabled it from, and the switch shows as on
only in that copy. If you move a portable copy, or run a different one, the
switch shows as off; turn it on again to start that copy at login instead. See [Microsoft's single-file deployment documentation](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview).

### Build an installer

Install [Inno Setup 7.1.0](https://jrsoftware.org/isdl.php) on Windows and use
[PowerShell 7](https://learn.microsoft.com/en-us/powershell/scripting/install/installing-powershell-on-windows).
After the portable publish above, wrap each architecture's executable in setup:

```powershell
$version = ([xml](Get-Content Windows/Slightshot/Slightshot.csproj -Raw)).Project.PropertyGroup.Version
./Scripts/build_windows_installer.ps1 -Runtime win-x64 -Version $version -PublishDirectory Windows/artifacts/win-x64 -OutputDirectory Windows/artifacts/installers -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
./Scripts/build_windows_installer.ps1 -Runtime win-arm64 -Version $version -PublishDirectory Windows/artifacts/win-arm64 -OutputDirectory Windows/artifacts/installers -CompilerPath 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

Use the version embedded in the published app; the builder rejects a mismatch.
Outputs are `Slightshot-windows-x64-setup.exe` and
`Slightshot-windows-arm64-setup.exe`. CI downloads the exact 7.1.0 compiler,
checks its SHA-256 and Authenticode signature, and uses this script for review
and release builds. Setup does not install .NET separately: it packages the same
self-contained app as the ZIP.

## Mac parity

The overlay uses 30-point buttons, 18-point shared original vector icons, 6-point button corners,
9-point panel corners, 2-point button spacing, 4-point panel padding and 8-point
spacing from the selection. Tool order is Pen, Line, Arrow, Rectangle, Marker,
Text, Blur, Pixelate, Numbered steps, Colour, Undo, Redo. Actions are Print, Copy, Save, Record and Close. The twelve swatches,
1–12-point thickness range, 45% dimming, selection handles, dimension badge and
136×174-point pixel loupe follow the Mac source. A frozen-screenshot blur and dark
tint reproduce the Mac HUD panel treatment without adding a WebView.

Selections can be moved, resized through all eight handles, nudged with arrows
(Shift moves ten points), made square with Shift, or copied on Ctrl-drag release.
Line/arrow/rectangle endpoints follow the Mac 45° constraint. Clicking outside
the current selection starts a new one and clears annotations. Enter or
double-click uses the configured default action; rapid clicks with Numbered steps
keep stamping. Esc/right-click cancels.

| While capturing | Action |
| --- | --- |
| Ctrl+A | Select this display |
| Ctrl+C | Copy selection |
| Ctrl+S | Save without prompting |
| Ctrl+Shift+S | Save as… |
| Ctrl+P | Print |
| Ctrl+Z | Undo annotation |
| Ctrl+Y / Ctrl+Shift+Z | Redo annotation |
| Ctrl+X / Esc | Cancel |
| Ctrl+Enter while typing | Finish the text annotation |
| Enter while typing | Insert a newline |
| Esc while typing | Discard the draft |

The drawing tools share their renderer between the live canvas and exports, including
Catmull–Rom pen smoothing, arrowhead geometry and 35%-opacity highlighter strokes.
Copy includes a native bitmap and PNG clipboard representation. PNG, JPEG (90%
default quality) and LZW TIFF are supported. Save defaults to Pictures/Screenshots
and the same filename tokens as Mac; existing files receive `(2)`, `(3)` suffixes.
Optional copy-after-save, cursor inclusion, full display resolution, sound,
notifications, remembered tools and custom save directory are available.

Blur and Pixelate obscure a dragged rectangle using the frozen screenshot and
earlier annotations. The live preview, committed image and export share the
same compositor; later marks remain on top, and Undo removes the last effect.
Blur uses an 8-point radius and pixelation uses 12-point blocks, scaled for the
monitor's DPI. The cached committed image is reused while dragging. For recordings,
add these effects in the [recording editor](#screen-recording) after capture.

Redo restores the original committed annotation, including text, raster effects and
step numbers. A new committed annotation or new selection clears Redo. The text
field retains native text Undo/Redo while typing.

Numbered steps stamps one circle per gesture at the press position, using the
current colour and starting at 1 for each screenshot. Undo restores the next
number. Circles start at 32 points and grow for extra digits; their size is
independent of the thickness slider. Live steps reuse the same cached pixels as
the committed image and export, including earlier raster edits.

Each monitor gets its own frozen image and overlay; negative desktop coordinates
and per-monitor DPI are retained. Native Win32 positions the borderless windows
in physical pixels, while selection/annotation coordinates use display points.
Focus goes to the display under the pointer after every overlay is presented.

Screenshot output temporarily hides every overlay so native dialogs can take
focus. Cancelling Save As or Print, or failing a write, restores the same frozen
display, selection and annotations. Text committed for export remains undoable.
Retry from the restored toolbar or shortcut; successful output or explicit
Escape releases the editor. Capture shortcuts stay blocked while the editor is
retained. Settings stays blocked during modal output; afterwards it dismisses
the editor and opens normally, so an invalid save directory can be corrected.
Modal output rejects duplicate actions.

## Validation and evidence

```powershell
dotnet run --project Windows/Slightshot.Core.Tests -c Release
dotnet build Windows/Slightshot -c Release
Start-Process Windows/Slightshot/bin/Release/net10.0-windows10.0.19041.0/Slightshot.exe -ArgumentList '--smoke-test', 'Windows/artifacts/parity' -Wait
Start-Process Windows/Slightshot/bin/Release/net10.0-windows10.0.19041.0/Slightshot.exe -ArgumentList '--recording-smoke-test', 'Windows/artifacts/recording' -Wait
Start-Process Windows/Slightshot/bin/Release/net10.0-windows10.0.19041.0/Slightshot.exe -ArgumentList '--shortcut-smoke-test', 'Windows/artifacts/shortcuts' -Wait
Start-Process Windows/Slightshot/bin/Release/net10.0-windows10.0.19041.0/Slightshot.exe -ArgumentList '--instance-smoke-test', 'Windows/artifacts/instance' -Wait
```

The Windows workflow builds with warnings treated as errors, checks selection and
toolbar edge cases, renders native WPF overlay/settings fixtures, verifies export
sizes and numbered-step live/export pixels at 100%, 125%, 150% and 200%, and
decodes PNG/JPEG/TIFF output. It uploads the
rendered images, a validation report and portable x64/ARM64 executables. For each
architecture, it creates and extracts the release ZIP, checks that it contains
only `Slightshot.exe`, and verifies the executable's architecture and version.
It runs screenshot, recording and global-shortcut smoke tests against the extracted x64 app
from a folder containing spaces. ARM64 is cross-built and inspected, but is not
executed by the x64 CI runner.

The shortcut fixture sends native keyboard input to the real Settings fields,
checking both Windows keys, Ctrl/Shift/Alt combinations, bare modifiers,
duplicates and Escape. It roundtrips the settings JSON, closes Settings and
verifies production global hotkey callbacks, including no activation when Win
is omitted. With Windows' Print Screen screen capture turned on, it checks that
Print Screen is reported unavailable and captures the Settings explanation. It
then turns that setting off, records Print Screen alone and registers it while
other bare keys stay rejected. The original setting is restored afterwards.
On the CI desktop, Windows kept opening its own capture for injected Print
Screen after the registry value was cleared, and no global hotkey callback
arrived. The report records each injected form and the window that took the
foreground; the Print Screen callback itself needs a check with a physical key
after turning the setting off in Windows Settings. [Saved shortcut screenshots and native/portable reports](review/windows-key-shortcuts/README.md)
identify the fixture inputs, platform and exact source commit.

The instance fixture holds the production session mutex and command pipe, then
starts the real executable with no arguments, each command argument and an
unknown argument, checking exit codes and the forwarded commands. It then raises
fixture exceptions with a real overlay open and checks that the overlay closes,
one message is reported, nested and unobserved task failures are logged and the
dispatcher keeps running. [Print Screen and second-launch evidence](review/windows-launch-hotkeys/README.md).

The screenshot smoke test also drives the retained-session coordinator, real
WPF text/export/Undo paths and image output service through Save As cancellation,
a real filesystem write failure and a successful retry. It checks two retained
overlay windows, Blur/Pixelate/text pixels, selection dimensions, duplicate
capture/output/recording rejection and Escape. Native dialog focus still needs a
desktop check: annotate a selection, cancel Save As, fail a write to an unwritable
destination, then Undo and save successfully. Confirm the restored overlay takes
keyboard focus and another capture shortcut leaves the selection intact.
The smoke test also exercises the actual Settings route during output and after
a failed directory write, verifying that the idle editor is dismissed and the
Output folder chooser remains accessible.

[Saved native Windows review evidence](review/windows-parity/README.md) includes
the overlay, light/dark settings fixtures, DPI/export results and the successful
Windows workflow run. These are synthetic native renderer checks.

On macOS, the platform-independent tests and Windows cross-compilation can run:

```bash
dotnet run --project Windows/Slightshot.Core.Tests -c Release
dotnet build Windows/Slightshot -c Release
```

The fixtures use synthetic content. They are native renderer evidence, not a
video of a person using the Windows desktop. Recording CI encodes moving synthetic
BGRA frames through the real Windows H.264 media pipeline, decodes video frames,
verifies every quality preset, cancellation, retry and temporary-file cleanup,
instantiates the actual recording HUD/save/progress windows and checks that their
native handles accept and retain capture exclusion. It renders timer/Stop and
light/dark save-time quality slider fixtures, and uploads images, MP4s and a report.
These verify native media and display-affinity registration, rather than desktop
capture or manual interaction. On 8 October 2026, the maintainer verified the
Windows app on a real Windows PC and reported that capture and recording worked
as expected, matching the Mac workflow. That acceptance did not include a
separate per-case record for clipboard/print/tray, mixed-DPI multi-monitor dragging
or keyboard focus. The Mac cannot run WPF.

Settings follow the Windows light/dark app preference with grouped panels,
rounded segmented tabs, switch controls and matching subdued colours. CI renders
both themes. The tray reuses the Mac menu artwork (tinted for the taskbar theme)
and the Windows executable icon is converted from the existing Mac app artwork.

Windows uses Segoe UI and the same original toolbar glyphs as Mac. The shared
source is `Resources/UI/icons.json`; Apple's system fonts remain platform-specific. Frosted material and text shadow are
approximations of AppKit rather than identical OS rendering. Windows update
checks run on request and delivery is manual. Setup packages provide installation and upgrades; code signing
and an automatic updater are not yet provided. GDI screen capture targets the ordinary desktop; protected video
and HDR-specific colour management are outside this first version.

## Screen recording

Select an area, then click **Record** in the existing action bar. The frozen
overlay closes and a compact timer/Stop control appears beside the live area.
Stop opens the **Edit recording** window. **Save MP4…** opens a save dialog with
file name, destination and a compression slider. The choice is remembered for
the next recording. This matches the Mac workflow without extra setup before
capture. Recording is silent; the existing cursor and full-resolution capture
preferences apply.

To cut the start or end, drag the two **Trim** handles above the playhead or
type exact start and end times in seconds. The trim starts as the whole
recording, so saving without touching it keeps every frame. Play and scrubbing
stay inside the trim, Undo and Redo include trim changes, and **Keep whole
recording** resets the trim. Annotations keep their times; any part outside
the trim is left out of the saved MP4, and timing inside it shifts with the new
start. Every quality saves only the trimmed range. See the
[native Windows editor with trim and annotation timing](review/video-trim/windows-editor-trim.png).

| Quality | Maximum side | Frame rate |
| --- | --- | --- |
| Small & fast | 1280 pixels | 15 fps |
| Balanced | 1920 pixels | 24 fps |
| High quality | 4096 pixels | 30 fps |

The source stays at up to 4096 pixels/30 fps until save succeeds or you explicitly
discard it. H.264 MP4 capture/export use the native Windows media encoder; no
external executable is required. All Slightshot windows are excluded through
Windows display affinity, including recording controls. The selected region is
cropped in physical monitor pixels; capture stays paced with a bounded pool of up to four BGRA
buffers, returned only after the native encoder has processed each sample. Disconnected displays report an error.
H.264 needs even dimensions, so an odd-sized area drops its last pixel column or
row and is copied pixel for pixel; the recording boundary shows that cropped
area. Only areas wider than 4096 pixels, or
point-resolution recordings on HiDPI displays, are resampled.

Saving writes beside the destination, then replaces it after a complete MP4 is
finalized. Cancel or export failure keeps the source available for retry;
capture shortcuts are blocked while recording or saving. Quit cancels the
encoder, waits for its resources, and removes the temporary source directory.

Each source directory in `%TEMP%` holds an exclusive owner lock while
Slightshot uses it. At startup, Slightshot deletes `Slightshot-Recording-*`
directories whose lock is no longer held, so a crash or power loss does not
leave recordings behind.

Signing out, restarting or shutting down while a recording or the video editor
is open cancels the session end. Windows lists Slightshot with "An unsaved
recording is open in Slightshot." so you can return and save. Windows can still
end the session when you choose to sign out anyway, or for a forced update
restart, and may close Slightshot right after it answers. So before answering,
Slightshot stops a running recording, waits up to three seconds for its MP4 to
be finalized, and marks the source to be kept. At the next launch it checks that
the kept recording still decodes and offers to reopen it in the editor;
declining deletes it, and an unplayable source is deleted without asking. The Mac app asks Save,
Discard or Cancel instead, but Windows does not allow dialogs during sign-out.
The maintainer's 8 October 2026 desktop acceptance covers the overall recording
workflow. Exclusion under real Windows composition, mixed-DPI region placement
and cursor capture were not separately documented in that run.

The HUD uses an opaque native window with a rounded region. This avoids the
Windows 10 conflict between WPF per-pixel transparency and display affinity while
retaining the compact rounded timer/Stop styling.

Review the [recording controls, save-time quality dialog and native validation
report](review/windows-recording/README.md). Encoded video fixtures are available
in the linked Windows CI artifact; the evidence page states the desktop-capture
checks that remain unverified.

Native media references: [MediaStreamSource/MediaTranscoder recording](https://learn.microsoft.com/en-us/windows/uwp/audio-video-camera/screen-capture-video),
[excluding windows from capture](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity).

References: [Windows targeting from macOS](https://learn.microsoft.com/en-us/dotnet/core/tools/sdk-errors/netsdk1100),
[Microsoft's DPI guidance](https://learn.microsoft.com/en-us/windows/win32/hidpi/high-dpi-desktop-application-development-on-windows),
[WPF per-monitor DPI sample](https://github.com/microsoft/WPF-Samples/tree/main/PerMonitorDPI).
