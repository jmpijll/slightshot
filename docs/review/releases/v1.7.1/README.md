# Slightshot 1.7.1 verification

[Release](https://github.com/jmpijll/slightshot/releases/tag/v1.7.1) · [Release workflow](https://github.com/jmpijll/slightshot/actions/runs/51039216208) · [Pages deployment](https://github.com/jmpijll/slightshot/actions/runs/51041771153) · [Checksums and metadata](../v1.7.1-validation.json)

Annotated tag `v1.7.1` points to `d438d7717a4a53aa0549d7620e51008a48488a80`.
The full history at that commit gives Mac build 361, up from 350.

## Changes

- macOS retries cleanup of abandoned recording export folders on a later
  launch when a drive was unavailable or a folder could not be removed.
- The release download check applies its deadline while reading HTTP headers.
- The [README](../../../../README.md) shows the native capture and video editors.

See the [cleanup and download regressions](../../backlog-reliability/README.md),
[workflow dependency checks](../../github-actions-refresh/README.md) and
[Mac screenshot inputs and automation](../../../screenshots/README.md).

## Published files

All five public downloads match GitHub's SHA-256 digests and sizes.
The Mac disk image and app passed signature, stapled ticket and Gatekeeper
checks. The arm64 app reports 1.7.1 (361) and uses the hardened runtime.
The verified DMG SHA-256 is `f7c1ee00ec268ab229165d2bdc11041c1be7e871b0f32b28087fcca16fa8de0e`.
Homebrew fetched the same bytes and the cask passed its style check. The
checks used an identical cask in a temporary local tap with an isolated trust
configuration. No app was installed or replaced.

The [live Sparkle feed](https://jmpijll.github.io/slightshot/appcast.xml)
matched the feed committed at `0e1cd31ba5c6188d7f0d8ec32c164345798a77b1`.
The download check passed for every entry. The 1.7.1 signature verified
against the project and embedded public keys.

Both portable ZIPs contain one Slightshot.exe of the expected architecture.
Their ProductVersion includes the tagged source commit. Both setup programs
report 1.7.1. The release workflow exercised the x64 portable app and installer
on Windows. The ARM64 build was cross-compiled and inspected. Windows builds
remain unsigned previews. No live Sparkle upgrade was performed.
