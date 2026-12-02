#!/usr/bin/env bash
# Explo, MIT License. See LICENSE.
# Builds Explo.app for macOS and zips it, on a Mac (iconutil, codesign and ditto are macOS tools):
#   scripts/make-macos-app.sh [osx-arm64|osx-x64] [signing identity]
# Writes dist/Explo-<version>-macos-<arm64|x64>.zip. Without an identity the app is signed ad hoc ("-"): it runs,
# but Gatekeeper asks the user to confirm the first start (it is not notarized). Self-contained: no .NET needed.
set -euo pipefail
rid="${1:-osx-arm64}"
identity="${2:--}"
root="$(cd "$(dirname "$0")/.." && pwd)"
props="$root/Directory.Build.props"
version="$(sed -n 's:.*<VersionPrefix>\(.*\)</VersionPrefix>.*:\1:p' "$props")"
suffix="$(sed -n 's:.*<VersionSuffix>\(.*\)</VersionSuffix>.*:\1:p' "$props")"
[ -n "$suffix" ] && version="$version-$suffix"
arch="${rid#osx-}"
work="$root/dist/work/$rid"
app="$work/Explo.app"
rm -rf "$work"; mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"

echo "Explo $version, $rid"
dotnet publish "$root/src/Explo.App/Explo.App.csproj" -c Release -r "$rid" --self-contained true \
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:GenerateDocumentationFile=false \
  -nologo -v q -o "$app/Contents/MacOS"
chmod +x "$app/Contents/MacOS/Explo"

# The icon from the artwork in icons/ (named as an .iconset already).
iconset="$work/Explo.iconset"
mkdir -p "$iconset"
cp "$root"/icons/icon_*.png "$iconset/"
iconutil -c icns "$iconset" -o "$app/Contents/Resources/Explo.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Explo</string>
  <key>CFBundleDisplayName</key><string>Explo</string>
  <key>CFBundleIdentifier</key><string>io.github.haiqon.explo</string>
  <key>CFBundleExecutable</key><string>Explo</string>
  <key>CFBundleIconFile</key><string>Explo</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${version%%-*}</string>
  <key>CFBundleVersion</key><string>$version</string>
  <key>LSMinimumSystemVersion</key><string>13.0</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSHumanReadableCopyright</key><string>Copyright (c) 2026 Explo contributors. MIT License.</string>
  <key>NSAppleEventsUsageDescription</key><string>Explo asks Finder to move items to the Trash (so Put Back works) and to show Get Info.</string>
</dict>
</plist>
PLIST

# Apple Silicon refuses unsigned code; an ad hoc signature is enough to run.
codesign --force --deep --sign "$identity" --timestamp=none "$app"
codesign --verify --deep --strict "$app"

out="$root/dist/Explo-$version-macos-$arch.zip"
mkdir -p "$root/dist"
rm -f "$out"
ditto -c -k --sequesterRsrc --keepParent "$app" "$out"
echo "$out"
