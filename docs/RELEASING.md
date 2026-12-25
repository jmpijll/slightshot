# Releasing Slightshot

The release workflow validates and packages Windows x64/ARM64 downloads, builds
and Apple-notarises the macOS DMG, signs and verifies the Sparkle update feed,
and publishes the GitHub release and GitHub Pages feed in a separate job.

Historical published-file checksum and metadata records live in
[review/releases/](review/releases/). Regular CI produces unsigned/ad-hoc review
artifacts; see [CI.md](CI.md).

## Prepare a release

Use the next unpublished `MAJOR.MINOR.PATCH` version (`<version>` below):

1. Update `<Version>` in [Windows/Slightshot/Slightshot.csproj](../Windows/Slightshot/Slightshot.csproj)
   to `<version>` before tagging. The Windows release workflow rejects any
   mismatch between the project version and the release tag.
2. For a local macOS preview before tagging, run `make app VERSION=<version>`.
   Leave `CFBundleVersion` to full Git history (`git rev-list --count HEAD`);
   `Scripts/bundle.sh` and `release.yml` use the same counter.
3. Verify the next release's build counter against the published appcast:

```bash
python3 Scripts/release_metadata.py --version <version> --appcast public/appcast.xml
```

4. After the release is live, [update Homebrew](#update-homebrew) using the
   published, stapled DMG from GitHub Releases.

## Set up Apple notarisation locally

Create an app-specific password at [account.apple.com](https://account.apple.com/)
under **Sign-In and Security → App-Specific Passwords** for the Apple account in
the developer team, then store it in Keychain:

```bash
xcrun notarytool store-credentials slightshot --team-id PAW49RLWAA
xcrun notarytool history --keychain-profile slightshot
```

For local bundles that embed the Sparkle public key without setting
`SPARKLE_PUBLIC_KEY` in the environment, place the base64 Ed25519 public key in
`.sparkle-public-key` at the repository root (gitignored).

## Configure GitHub releases

Export the **Developer ID Application** certificate with its private key from
Keychain Access as a password-protected `.p12`, and configure these repository
secrets in [GitHub Actions settings](https://github.com/jmpijll/slightshot/settings/secrets/actions):

| Secret | Value |
| --- | --- |
| `MACOS_CERTIFICATE` | Base64-encoded `.p12` certificate |
| `MACOS_CERTIFICATE_PASSWORD` | Password for that export |
| `KEYCHAIN_PASSWORD` | Random password for the temporary CI keychain |
| `APPLE_ID` | Developer Apple account email |
| `TEAM_ID` | `PAW49RLWAA` |
| `APP_PASSWORD` | Apple app-specific password |
| `SPARKLE_PRIVATE_KEY` | Existing Sparkle EdDSA private key |
| `SPARKLE_PUBLIC_KEY` | Matching EdDSA public key |

Keep the existing Sparkle key pair so installed macOS copies can verify updates.
Never commit the private key.

```bash
base64 -i /path/to/Certificates.p12 | gh secret set MACOS_CERTIFICATE
```

Use `gh secret set SECRET_NAME` for the remaining secrets. The workflow stores
temporary credentials in `$RUNNER_TEMP`, restores the runner's previous default
keychain, and deletes `build.keychain` on exit.

Enable **Settings → Pages → Source: GitHub Actions** for the update feed.

## Verify GitHub signing before publication

Run the Release workflow on any branch with `publish=false`:

```bash
gh workflow run release.yml --ref BRANCH -f version=<version> -F publish=false
```

A successful verification run confirms:

- Windows x64/ARM64 portable ZIPs and Inno Setup installers build cleanly,
  native smoke tests pass via `Slightshot.SmokeTests.exe`, extracted portable
  x64 `Slightshot.exe` launches cleanly from a path with spaces, and x64
  installer lifecycle checks pass.
- macOS Developer ID signing, app and DMG notarisation, ticket stapling, and
  Gatekeeper assessment pass.
- The pinned Sparkle CLI version matches `Package.swift` and its archive matches
  a pinned SHA-256 before receiving `SPARKLE_PRIVATE_KEY`.
- A CryptoKit check verifies the new appcast enclosure's URL, byte length, and
  Ed25519 signature against both `SPARKLE_PUBLIC_KEY` and `SUPublicEDKey` in the
  built app's `Info.plist`.

No tag, GitHub release, appcast commit, or Pages deployment is created in
verification mode. Download `Slightshot-macos-signed-dmg` and Windows artifacts
from the run (retained for seven days).

### Release assets

| Platform / Arch | Asset |
| --- | --- |
| macOS (Apple silicon, 15.0+) | `Slightshot-<version>.dmg` (signed & notarised) |
| Windows x64 | `Slightshot-windows-x64-setup.exe`, `Slightshot-windows-x64.zip` |
| Windows ARM64 | `Slightshot-windows-arm64-setup.exe`, `Slightshot-windows-arm64.zip` |

Windows packages are currently unsigned previews and update manually.

## Publish a version

Commit and push release changes to `main`, then push a tag on `main`:

```bash
git tag v<version>
git push origin v<version>
```

Never replace an existing release's downloads: Sparkle signatures and Homebrew
checksums are bound to the published bytes.

A `v*` tag publishes automatically; manual runs publish only when `publish=true`
on `main`. Before building, publishing runs verify `HEAD` is an ancestor of
`origin/main` and extend `public/appcast.xml` fetched from `origin/main` so an
older checkout cannot drop published entries.

The `publish` job runs after both Windows and macOS verification succeed:

1. Verifies that `v<version>` does not already point to a different commit.
2. Creates or updates a draft release with all five assets, checks every
   uploaded asset's SHA-256 against the verified build artifact, and publishes
   the release.
3. Waits until every enclosure in the new appcast is publicly reachable over
   HTTPS (HTTP 200 after redirects) at its exact byte length.
4. Commits the updated `public/appcast.xml` onto `origin/main` (retrying up to
   five times if `main` moved, and stopping if `public/appcast.xml` changed on
   `main` since generation).
5. Dispatches `pages.yml` and waits for GitHub Pages deployment to succeed.

### If publication fails

Do not start a new Release run if `publish` fails partway through. Open the
failed run within seven days and select **Re-run failed jobs**: each step in
`publish` converges using the same verified artifacts.

### Local macOS release

```bash
NOTARY_PROFILE=slightshot make release VERSION=<version>
```

Produces a signed, notarised local disk image without publishing a GitHub
release or updating `public/appcast.xml`.

### If Apple rejects a submission

`Scripts/notarize.sh` writes `*.notary-result.json` and, when a submission ID is
present, `*.notary-log.json` next to the target (uploaded in CI as
`notarisation-diagnostics`). Inspect an existing submission before retrying:

```bash
xcrun notarytool info SUBMISSION_ID --keychain-profile slightshot
xcrun notarytool log SUBMISSION_ID --keychain-profile slightshot notary-log.json
```

Only `Accepted` submissions can be stapled, and ZIP files cannot be stapled
directly (pass `.app` or `.dmg`).

## Update Homebrew

After the GitHub release is public, download the published, stapled DMG and
compute its SHA-256, then update `version` and `sha256` in
[Casks/slightshot.rb](../Casks/slightshot.rb):

```bash
curl -fsSLO "https://github.com/jmpijll/slightshot/releases/download/v<version>/Slightshot-<version>.dmg"
shasum -a 256 "Slightshot-<version>.dmg"
```

## Future Windows distribution

- **Code signing**: enroll in [SignPath Foundation](https://signpath.org/) for
  free open-source Authenticode signing of Windows installers and portable
  binaries so SmartScreen warnings are eliminated.
- **Package managers**: once signed releases are established, publish manifests
  to **Winget** (`microsoft/winget-pkgs`) and **Scoop** (`ScoopInstaller/Extras`
  or a dedicated bucket) referencing the versioned GitHub Release downloads and
  their SHA-256 checksums.

## Check release scripts

```bash
python3 -m unittest discover -s Tests -v
shellcheck Scripts/*.sh
actionlint -shellcheck "$(command -v shellcheck)"
```

Every action in `.github/workflows/` is pinned to a full commit SHA with a
version comment; Dependabot proposes weekly updates for Actions, SwiftPM, and
NuGet dependencies.
