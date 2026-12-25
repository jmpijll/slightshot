# Next steps

Released versions, changelogs, and binaries are published on
[GitHub Releases](https://github.com/jmpijll/slightshot/releases). Historical
release verification JSON records are kept in [review/releases/](review/releases/).

## Remaining distribution & platform work

- **Windows code signing**: enroll in [SignPath Foundation](https://signpath.org/)
  so Windows installers and portable binaries carry a trusted Authenticode
  signature without SmartScreen warnings.
- **Windows package managers**: publish and automate **Winget** and **Scoop**
  manifests alongside GitHub Releases (see [RELEASING.md](RELEASING.md#future-windows-distribution)).
- **Native Windows ARM64 acceptance**: verify the cross-built ARM64 installer
  and portable binary on physical Windows on Arm hardware.

## Guiding principles

- Keep capture, annotation, and recording fast, native, and focused.
- Prioritize fixes for real capture, editor, export, or performance issues found
  in daily use, verified on the affected native platform.
- Keep review harnesses and smoke tests in dedicated test targets
  (`Tests/SlightshotTests`, `Windows/Slightshot.SmokeTests`) — never in shipping
  app binaries — and attach visual review evidence directly to pull requests
  rather than committing binary media into git.
- Cloud uploads, capture history databases, and audio recording remain out of
  scope unless real usage justifies them.
