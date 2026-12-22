<p align="center">
  <img src="docs/icon.png" width="88" alt="">
</p>
<h1 align="center">Slightshot</h1>
<p align="center">
  Native screenshots and screen recordings for macOS and Windows.<br>
  Select an area, add an arrow and paste the result into chat.
</p>
<p align="center">
  <a href="#get-started"><strong>Download</strong></a> ·
  <a href="#capture-an-area">Screenshots</a> ·
  <a href="#record-an-area">Recording</a> ·
  <a href="#shortcuts">Shortcuts</a>
</p>

![Slightshot on macOS with a white arrow and “Meet here at 7” pointing to a cabin in the Dolomites. Drawing tools sit beside the selection and actions below it.](docs/screenshots/capture.webp)

## Get started

| Platform | Download the latest release |
| --- | --- |
| macOS 27+ · Apple silicon | [Signed and notarised DMG](https://github.com/jmpijll/slightshot/releases/latest) |
| Windows 11 · Intel or AMD | [x64 setup](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-x64-setup.exe) · [Portable ZIP](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-x64.zip) |
| Windows 11 · Arm | [ARM64 setup](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-arm64-setup.exe) · [Portable ZIP](https://github.com/jmpijll/slightshot/releases/latest/download/Slightshot-windows-arm64.zip) |

**Mac** · Open the DMG, drag Slightshot to Applications and launch it.
Allow screen recording in **System Settings → Privacy & Security → Screen &
System Audio Recording**, then relaunch Slightshot. Look for its menu bar icon.

<details>
<summary>Install with Homebrew</summary>

```bash
brew tap jmpijll/slightshot https://github.com/jmpijll/slightshot
brew install --cask jmpijll/slightshot/slightshot
```

If Homebrew asks you to trust the cask, review the
[cask file](Casks/slightshot.rb) first. To allow just this cask, run
`brew trust --cask jmpijll/slightshot/slightshot`, then repeat the install command.

</details>

**Windows** · Run setup for your user, or extract the ZIP and open
`Slightshot.exe`. Both include .NET. Slightshot lives in the notification
area. If the icon is hidden, launch Slightshot again to start a capture.
Quit from the tray before upgrading.

Windows builds are **unsigned previews** and may trigger a security warning.
Capture and recording have been tested on an x64 PC. ARM64 builds are
cross-compiled and still need native desktop testing. See the
[Windows guide](docs/windows.md) for installation and compatibility details.

## Capture an area

Press <kbd>⌘⇧9</kbd> on Mac or <kbd>Ctrl+Shift+9</kbd> on Windows. Drag to select
part of one display. Use the magnifier to line up an edge, then drag a handle
to adjust the selection.

- **Copy immediately** by holding <kbd>⌘</kbd> or <kbd>Ctrl</kbd> as you start the drag.
- **Capture a menu or tooltip** with **Capture Area in 5 Seconds** from the menu bar or tray. Open the menu before the countdown ends.
- **Mark up the selection** with a pen, line, arrow, rectangle, marker or text. Choose **Numbered steps** and click to label a sequence. Drag **Blur** or **Pixelate** over a region to obscure it.
- **Adjust the next mark** by scrolling over the selection. Scroll up for a thicker stroke or larger text and down for a smaller one. A circle at the pointer previews the size. Existing marks keep their size.

Click **Copy** to paste the result into another app, **Save** for PNG, JPEG or
TIFF, or **Print**. Cancelling Save As or Print returns you to the editor.

### Edit an image from the clipboard

Already copied an image? Choose **Edit Image from Clipboard** in the menu bar
or tray. Use **Fit** to see the whole image or **100%** to inspect individual
pixels. Crop, annotate and copy it again, or save or print the result.

## Record an area

Select an area and click **Record** below it. Slightshot records the live
screen inside that rectangle, without audio. Click **Stop** beside the timer
to open the recording editor.

![Slightshot’s Mac recording editor paused on an elevation profile. An orange arrow marks a steep climb. The yellow trim range keeps seconds 1–7 and the blue range shows the note during seconds 3–6.](docs/screenshots/recording.webp)

1. **Trim the clip** on Mac or Windows. Drag the yellow handles or enter start
   and end times in seconds. **Keep whole recording** resets the trim.
2. **Add a note** while paused. By default, each annotation is visible for
   the whole video. Select it to change when it appears and disappears.
   In the example, the clip keeps seconds 1–7 and the “Steep climb” note
   appears from second 3 to second 6 of the original recording.
3. Click **Save MP4…** to export the trimmed clip with your annotations.
   Choose **Small & fast**, **Balanced** or **High quality**. Cancelling the
   export returns you to the editor with your changes intact.

Annotations stay at fixed positions. If you blur or pixelate something that
moves, check the full clip before sharing it.

## Shortcuts

Change the three capture shortcuts in **Settings**. To use Print Screen on
Windows, first turn off **Use the Print screen key to open screen capture**
in **Settings → Accessibility → Keyboard**.

| Action | macOS | Windows |
| --- | --- | --- |
| Capture an area | <kbd>⌘⇧9</kbd> | <kbd>Ctrl+Shift+9</kbd> |
| Save the display under the pointer | <kbd>⌘⇧8</kbd> | <kbd>Ctrl+Shift+8</kbd> |
| Copy the display under the pointer | <kbd>⌘⇧7</kbd> | <kbd>Ctrl+Shift+7</kbd> |

### In the screenshot editor

| Action | macOS | Windows |
| --- | --- | --- |
| Select the whole display | <kbd>⌘A</kbd> | <kbd>Ctrl+A</kbd> |
| Copy to clipboard | <kbd>⌘C</kbd> | <kbd>Ctrl+C</kbd> |
| Save to file | <kbd>⌘S</kbd> | <kbd>Ctrl+S</kbd> |
| Save as | <kbd>⌘⇧S</kbd> | <kbd>Ctrl+Shift+S</kbd> |
| Print | <kbd>⌘P</kbd> | <kbd>Ctrl+P</kbd> |
| Undo the last annotation | <kbd>⌘Z</kbd> | <kbd>Ctrl+Z</kbd> |
| Redo the last undone annotation | <kbd>⌘⇧Z</kbd> | <kbd>Ctrl+Y</kbd> or <kbd>Ctrl+Shift+Z</kbd> |
| Finish typing a note | <kbd>⌘Return</kbd> | <kbd>Ctrl+Enter</kbd> |
| Confirm, copying by default | <kbd>Return</kbd> | <kbd>Enter</kbd> |
| Cancel | <kbd>Esc</kbd> or <kbd>⌘X</kbd> | <kbd>Esc</kbd> or <kbd>Ctrl+X</kbd> |
| Move the selection by one point | Arrow keys | Arrow keys |
| Move the selection by ten points | <kbd>Shift</kbd> + arrow keys | <kbd>Shift</kbd> + arrow keys |

Hold <kbd>Shift</kbd> for a square selection or a constrained line. While
typing, Undo and Redo apply to the text being edited.

## Privacy and updates

Captures stay on your computer or clipboard. Slightshot has no upload service,
accounts or app telemetry.

- **Mac** uses Sparkle for in-app updates. You can also update via Homebrew.
- **Windows** checks only when you choose **Check for Updates…** in the tray
  or Settings. It requests the latest release from GitHub and offers to open
  the download page. Install the update manually.

## macOS scripting

Open a URL from Shortcuts, Alfred, Raycast or a terminal to start a capture,
even when Slightshot is already running.

```bash
open 'slightshot://capture-area'
open 'slightshot://capture-full'
open 'slightshot://copy-full'
```

Only these exact URLs work. Slightshot ignores commands during an active
capture or recording. If you have multiple copies installed, target one with
`open -a '/Applications/Slightshot.app' 'slightshot://capture-area'`.

The executable also accepts `--capture-area`, `--capture-full` and `--copy-full`
at launch. Use URLs for an already running app because macOS does not deliver
new launch arguments to it.

## Build from source

```bash
git clone https://github.com/jmpijll/slightshot.git
cd slightshot
```

| Platform | Tools | Run |
| --- | --- | --- |
| macOS | macOS 27 and Xcode 27 command line tools | `make run` |
| Windows | [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) | `dotnet run --project Windows/Slightshot` |

The Mac app uses Swift, AppKit and ScreenCaptureKit. The Windows app uses C#,
WPF, Win32 and the Windows media pipeline. See [Contributing](CONTRIBUTING.md)
for layout and checks, [Windows builds](docs/windows.md#run-and-build) for
packaging and [Releasing](docs/RELEASING.md) for publication.

## License and credits

Slightshot is [MIT licensed](LICENSE). It was inspired by Lightshot and is
independently developed, with no Lightshot code or affiliation.

The Mac screenshots show Slightshot editing a
[Dolomites photograph by Sarmat Batagov](https://unsplash.com/photos/wooden-huts-on-golden-meadow-bpWilHprnHg)
([Unsplash License](https://unsplash.com/license)) and a sample elevation
profile. [Capture details](docs/screenshots/README.md).
