# Builds and runners

Regular CI builds and checks macOS, Windows, and shared packaging scripts on
every push to `main` and every pull request. Review artifacts are retained for
seven days and never modify public releases or the Sparkle update feed.

## Workflows

### Portable checks (Linux)

Runs on `ubuntu-latest` for pull requests, or an optional self-hosted Linux
runner configured via the `LINUX_CI_RUNNER` repository variable for trusted
pushes and manual runs:

- `shellcheck` on `Scripts/*.sh` and `actionlint` across `.github/workflows/`
- `python3 Scripts/generate_ui_icons.py --check` to ensure Swift and C# icon
  sources match `Resources/UI/icons.json`
- `python3 -m unittest discover -s Tests -v` for notarisation, release
  metadata, Windows packaging, and icon catalogue tests
- `dotnet run --project Windows/Slightshot.Core.Tests -c Release`
- `dotnet build Windows/Slightshot -c Release` cross-compilation check

### macOS (`xcode-27`)

Builds for macOS 15.0 (Sequoia) and later using Swift 6.2+ on the `xcode-27`
runner:

- Caches `.build` keyed on `Package.swift` and `Package.resolved`
- Runs Python release/packaging tests and `generate_ui_icons.py --check`
- Runs `swift test`
- Builds and ad-hoc-signs `build/Slightshot.app` via `Scripts/bundle.sh`
- Verifies `codesign --verify --deep --strict`, `plutil -lint`, and
  `Slightshot --verify-runtime-linkage`
- Runs `swiftlint --strict --quiet`
- Packages and verifies an ad-hoc-signed review DMG (`Slightshot-macos-review-dmg`)

Ad-hoc review builds omit Hardened Runtime because embedded frameworks have no
Developer ID Team ID for library validation. `--verify-runtime-linkage` catches
loader issues before packaging without creating windows or requesting
permissions. Developer ID release builds retain Hardened Runtime and secure
timestamps.

### Windows (`windows-latest`)

Triggers on changes to `Windows/`, shared UI icons, Windows scripts, or
`windows.yml`, and is called directly by `release.yml`:

- Verifies `generate_ui_icons.py --check`, `Tests/test_windows_package.py`, and
  `Windows/Slightshot.Core.Tests`
- When called for a release (`release_assets: true`), enforces that
  `Windows/Slightshot/Slightshot.csproj` `<Version>` matches the release tag
- Builds both `Windows/Slightshot` and `Windows/Slightshot.SmokeTests` in
  Release with warnings treated as errors
- Runs all native UI, shortcut, single-instance, clipboard, recording, timed
  video editor, 4K benchmark, and delayed-capture smoke tests through
  `Slightshot.SmokeTests.exe` (smoke harnesses are never compiled into the
  shipping `Slightshot.exe`)
- Publishes self-contained single-file x64 and ARM64 binaries once, packages
  each as a portable ZIP (`Scripts/package_windows.py`) and as a per-user
  Inno Setup 7.1.0 installer (`Scripts/build_windows_installer.ps1`) using a
  SHA-256 and Authenticode-verified compiler download
- Verifies the extracted portable x64 `Slightshot.exe` from a path containing
  spaces (PE architecture, `ProductVersion`, `Local\Slightshot` mutex creation,
  and exit code `2` for unknown arguments)
- Runs full x64 installer lifecycle checks (`Scripts/test_windows_installer.ps1`):
  clean install, upgrade from a lower version, downgrade rejection, repair,
  running-app guard, shortcuts, `slightshot://` URL scheme registration when
  present, settings/capture preservation, launch-at-login ownership, and clean
  uninstallation

ARM64 binaries and installers are cross-built and inspected on the x64 runner;
native ARM64 desktop execution is not covered by CI.

### Release and Pages

`release.yml` orchestrates Windows validation/packaging and macOS Developer ID
signing, Apple notarisation, ticket stapling, and Sparkle appcast generation.
It runs on `xcode-27` (or an optional `MACOS_RELEASE_RUNNER` repository
variable), verifies that its pinned Sparkle CLI version matches `Package.swift`,
and validates the new appcast item's Ed25519 signature with CryptoKit against
both `SPARKLE_PUBLIC_KEY` and the built app's `SUPublicEDKey`.

Manual runs default to verification mode (`publish: false`), retaining the
signed DMG as a seven-day artifact without publishing. Version tags (`v*`) or
manual runs on `main` with `publish: true` run a separate `publish` job that
publishes the GitHub release, waits for every enclosure to be publicly
reachable over HTTPS at its exact byte length, commits `public/appcast.xml` to
`main`, and dispatches `pages.yml`.

`pages.yml` refuses to deploy unless `Scripts/release_metadata.py --check-downloads`
confirms every enclosure in `public/appcast.xml` is publicly downloadable.

See [RELEASING.md](RELEASING.md) for signing secrets, publication order, and
recovery, and [review/releases/](review/releases/) for historical published-file
validation records.
