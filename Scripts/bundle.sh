#!/usr/bin/env bash
# Builds Slightshot.app from the SwiftPM executable, signing it if a
# Developer ID identity is available.
#
#   VERSION            marketing version          (default: git describe, else 0.0.0)
#   BUILD              CFBundleVersion            (default: git commit count)
#   SIGN_IDENTITY      codesign identity          (default: auto-detect Developer ID)
#   OUTPUT_DIR         directory for .app output  (default: build)
#   SPARKLE_FEED_URL   appcast URL                (default: GitHub Pages for signed builds; omitted for ad-hoc)
#   SPARKLE_PUBLIC_KEY EdDSA public key           (default: read .sparkle-public-key)
#   ARCHS              space-separated arch list  (default: arm64)
set -euo pipefail

cd "$(dirname "$0")/.."
ROOT="$PWD"
APP_NAME="Slightshot"
BUNDLE_ID="com.jmpijll.slightshot"
BUILD_DIR="${OUTPUT_DIR:-$ROOT/build}"
APP="$BUILD_DIR/$APP_NAME.app"

VERSION="${VERSION:-$(git describe --tags --abbrev=0 2>/dev/null | sed 's/^v//' || echo 0.0.0)}"
BUILD="${BUILD:-$(git rev-list --count HEAD 2>/dev/null || echo 1)}"
EXPLICIT_FEED_URL="${SPARKLE_FEED_URL:-}"
ARCHS="${ARCHS:-arm64}"

if [[ -z "${SPARKLE_PUBLIC_KEY:-}" && -f "$ROOT/.sparkle-public-key" ]]; then
  SPARKLE_PUBLIC_KEY="$(tr -d '[:space:]' < "$ROOT/.sparkle-public-key")"
fi

if [[ -z "${SIGN_IDENTITY:-}" ]]; then
  SIGN_IDENTITY="$(security find-identity -v -p codesigning 2>/dev/null \
    | awk -F'"' '/Developer ID Application/ {print $2; exit}')"
fi
if [[ -z "$SIGN_IDENTITY" ]]; then
  SIGN_IDENTITY="-"
fi

if [[ -n "$EXPLICIT_FEED_URL" ]]; then
  SPARKLE_FEED_URL="$EXPLICIT_FEED_URL"
elif [[ "$SIGN_IDENTITY" != "-" ]]; then
  SPARKLE_FEED_URL="https://jmpijll.github.io/slightshot/appcast.xml"
else
  SPARKLE_FEED_URL=""
fi

# Never overwrite an app bundle that is currently running from this exact path.
# Replacing a running bundle on disk breaks Sparkle's Autoupdate helper and code-signing checks.
TARGET_EXEC="$APP/Contents/MacOS/$APP_NAME"
if [[ -e "$TARGET_EXEC" ]] && ps -Ao command= | awk -v target="$TARGET_EXEC" '$0 == target || index($0, target " ") == 1 { found = 1; exit } END { exit !found }'; then
  echo "error: $APP is currently running. Quit Slightshot first, or set OUTPUT_DIR to build elsewhere." >&2
  exit 1
fi

echo "==> $APP_NAME $VERSION ($BUILD) for: $ARCHS"

# ---------------------------------------------------------------- build
ARCH_FLAGS=()
for arch in $ARCHS; do ARCH_FLAGS+=(--arch "$arch"); done
swift build -c release "${ARCH_FLAGS[@]}"

BIN="$(swift build -c release "${ARCH_FLAGS[@]}" --show-bin-path)"
[[ -x "$BIN/$APP_NAME" ]] || { echo "error: $BIN/$APP_NAME not found"; exit 1; }

# ---------------------------------------------------------------- layout
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" "$APP/Contents/Frameworks"

cp "$BIN/$APP_NAME" "$APP/Contents/MacOS/$APP_NAME"
cp "$ROOT/Resources/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns"
cp "$ROOT/Resources/MenuBarTemplate.png" "$APP/Contents/Resources/MenuBarTemplate.png"
printf 'APPL????' > "$APP/Contents/PkgInfo"

SPARKLE_PREFERRED="$ROOT/.build/artifacts/sparkle/Sparkle/Sparkle.xcframework/macos-arm64_x86_64/Sparkle.framework"
if [[ -d "$SPARKLE_PREFERRED" ]]; then
  SPARKLE_SRC="$SPARKLE_PREFERRED"
else
  SPARKLE_SRC="$(find "$ROOT/.build" -type d -name Sparkle.framework -path '*xcframework/macos-*' | LC_ALL=C sort | head -n 1)"
fi
[[ -n "$SPARKLE_SRC" ]] || { echo "error: Sparkle.framework not found in .build"; exit 1; }
cp -R "$SPARKLE_SRC" "$APP/Contents/Frameworks/Sparkle.framework"
# Headers are dead weight in a shipping bundle and only slow signing down.
rm -rf "$APP/Contents/Frameworks/Sparkle.framework/Versions/B/Headers" \
       "$APP/Contents/Frameworks/Sparkle.framework/Versions/B/PrivateHeaders" \
       "$APP/Contents/Frameworks/Sparkle.framework/Versions/B/Modules" \
       "$APP/Contents/Frameworks/Sparkle.framework/Headers" \
       "$APP/Contents/Frameworks/Sparkle.framework/PrivateHeaders" \
       "$APP/Contents/Frameworks/Sparkle.framework/Modules"

# ---------------------------------------------------------------- Info.plist
PLIST="$APP/Contents/Info.plist"
cat > "$PLIST" <<PLISTEOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleDevelopmentRegion</key>          <string>en</string>
  <key>CFBundleExecutable</key>                 <string>$APP_NAME</string>
  <key>CFBundleIconFile</key>                   <string>AppIcon</string>
  <key>CFBundleIdentifier</key>                 <string>$BUNDLE_ID</string>
  <key>CFBundleInfoDictionaryVersion</key>      <string>6.0</string>
  <key>CFBundleName</key>                       <string>$APP_NAME</string>
  <key>CFBundleDisplayName</key>                <string>$APP_NAME</string>
  <key>CFBundlePackageType</key>                <string>APPL</string>
  <key>CFBundleShortVersionString</key>         <string>$VERSION</string>
  <key>CFBundleVersion</key>                    <string>$BUILD</string>
  <key>CFBundleURLTypes</key>
  <array>
    <dict>
      <key>CFBundleURLName</key>                <string>$BUNDLE_ID.capture</string>
      <key>CFBundleTypeRole</key>               <string>Viewer</string>
      <key>CFBundleURLSchemes</key>
      <array><string>slightshot</string></array>
    </dict>
  </array>
  <key>LSApplicationCategoryType</key>          <string>public.app-category.productivity</string>
  <key>LSMinimumSystemVersion</key>             <string>15.0</string>
  <key>LSUIElement</key>                        <true/>
  <key>NSHighResolutionCapable</key>            <true/>
  <key>NSPrincipalClass</key>                   <string>NSApplication</string>
  <key>NSHumanReadableCopyright</key>           <string>MIT licensed.</string>
  <key>SUEnableInstallerLauncherService</key>   <false/>
</dict>
</plist>
PLISTEOF

if [[ -n "$SPARKLE_FEED_URL" ]]; then
  /usr/libexec/PlistBuddy -c "Add :SUFeedURL string $SPARKLE_FEED_URL" "$PLIST"
fi

if [[ -n "${SPARKLE_PUBLIC_KEY:-}" ]]; then
  /usr/libexec/PlistBuddy -c "Add :SUPublicEDKey string $SPARKLE_PUBLIC_KEY" "$PLIST"
  echo "==> Embedded Sparkle public key"
else
  echo "==> No Sparkle public key; updates will not verify (see docs/RELEASING.md)"
fi
plutil -lint "$PLIST" > /dev/null

# ---------------------------------------------------------------- signing
if [[ "$SIGN_IDENTITY" == "-" ]]; then
  echo "==> Ad-hoc signing (production update feed disabled unless SPARKLE_FEED_URL is set)"
else
  echo "==> Signing as: $SIGN_IDENTITY"
fi

# No arrays here on purpose: expanding an empty one under `set -u` is an error
# in bash 3.2, which is what /bin/bash still is on macOS and on CI runners.
sign() {
  if [[ "$SIGN_IDENTITY" == "-" ]]; then
    # Review builds have no Team ID. Hardened Runtime's library validation
    # rejects their ad-hoc Sparkle framework before the app can start.
    codesign --force --sign - "$@"
  else
    codesign --force --options runtime --timestamp --sign "$SIGN_IDENTITY" "$@"
  fi
}

SPARKLE="$APP/Contents/Frameworks/Sparkle.framework"
# Innermost first: XPC services, then the helpers, then the framework, then the app.
for xpc in "$SPARKLE/Versions/B/XPCServices/"*.xpc; do
  [[ -e "$xpc" ]] && sign "$xpc"
done
sign "$SPARKLE/Versions/B/Updater.app"
sign "$SPARKLE/Versions/B/Autoupdate"
sign "$SPARKLE/Versions/B"
sign "$SPARKLE"
sign "$APP"

codesign --verify --deep --strict --verbose=2 "$APP"
echo "==> Built $APP"
