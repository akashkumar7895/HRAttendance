#!/usr/bin/env bash
set -euo pipefail

# Run on macOS to generate signed .app, .dmg, and .pkg installers
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"
APP_NAME="HR Attendance Desktop"
BUNDLE_ID="com.hrattendance.desktop"
VERSION="1.0.0"

SIGN_APP_IDENTITY="${SIGN_APP_IDENTITY:-}"        # e.g. "Developer ID Application: Your Company (TEAMID)"
SIGN_INSTALLER_IDENTITY="${SIGN_INSTALLER_IDENTITY:-}" # e.g. "Developer ID Installer: Your Company (TEAMID)"
NOTARY_PROFILE="${NOTARY_PROFILE:-}"              # Keychain notarytool profile name

DIST_DIR="$PROJECT_DIR/dist/macos"
APP_DIR="$DIST_DIR/$APP_NAME.app"
rm -rf "$DIST_DIR"
mkdir -p "$APP_DIR/Contents/MacOS" "$APP_DIR/Contents/Resources"

dotnet publish "$PROJECT_DIR/HRAttendance.Desktop.csproj" -c Release -r osx-arm64 --self-contained true -o "$DIST_DIR/pub-arm64"
dotnet publish "$PROJECT_DIR/HRAttendance.Desktop.csproj" -c Release -r osx-x64 --self-contained true -o "$DIST_DIR/pub-x64"

cp -R "$DIST_DIR/pub-arm64/"* "$APP_DIR/Contents/MacOS/"
# For universal binary of the main host executable:
lipo -create -output "$APP_DIR/Contents/MacOS/HRAttendance.Desktop" \
  "$DIST_DIR/pub-arm64/HRAttendance.Desktop" \
  "$DIST_DIR/pub-x64/HRAttendance.Desktop"

cat > "$APP_DIR/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>$APP_NAME</string>
  <key>CFBundleDisplayName</key><string>$APP_NAME</string>
  <key>CFBundleIdentifier</key><string>$BUNDLE_ID</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>HRAttendance.Desktop</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
</dict>
</plist>
EOF

chmod +x "$APP_DIR/Contents/MacOS/HRAttendance.Desktop"

if [[ -n "$SIGN_APP_IDENTITY" ]]; then
  codesign --deep --force --options runtime --timestamp --sign "$SIGN_APP_IDENTITY" "$APP_DIR"
fi

PKG_PATH="$DIST_DIR/HRAttendanceDesktop-$VERSION.pkg"
if [[ -n "$SIGN_INSTALLER_IDENTITY" ]]; then
  productbuild --component "$APP_DIR" /Applications --sign "$SIGN_INSTALLER_IDENTITY" "$PKG_PATH"
else
  productbuild --component "$APP_DIR" /Applications "$PKG_PATH"
fi

DMG_PATH="$DIST_DIR/HRAttendanceDesktop-$VERSION.dmg"
hdiutil create -volname "$APP_NAME" -srcfolder "$APP_DIR" -ov -format UDZO "$DMG_PATH"

if [[ -n "$NOTARY_PROFILE" ]]; then
  xcrun notarytool submit "$PKG_PATH" --keychain-profile "$NOTARY_PROFILE" --wait
  xcrun stapler staple "$PKG_PATH"
fi

echo "macOS build complete: $DIST_DIR"
