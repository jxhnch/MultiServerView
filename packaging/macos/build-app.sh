#!/usr/bin/env bash
# Builds MultiServerView.app (ad-hoc signed), a .zip and a .dmg from a published osx folder.
# usage: build-app.sh <publish-dir> <version> <arch: arm64|x64> <out-dir>
set -euo pipefail
PUB=$(cd "$1" && pwd); VER="$2"; ARCH="$3"; OUT="$4"
if [[ ! "$VER" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
  echo "Invalid version: $VER" >&2
  exit 1
fi
HERE=$(cd "$(dirname "$0")" && pwd)
ICON="$HERE/../../docs/screenshots/icon.png"
mkdir -p "$OUT"
OUT=$(cd "$OUT" && pwd)
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

APP="$WORK/MultiServerView.app"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUB"/. "$APP/Contents/MacOS/"
chmod 755 "$APP/Contents/MacOS/multiserverview" "$APP/Contents/MacOS/msv"

case "$ARCH" in
  arm64) SWIFT_ARCH=arm64 ;;
  x64) SWIFT_ARCH=x86_64 ;;
  *) echo "Unknown architecture: $ARCH" >&2; exit 1 ;;
esac
xcrun swiftc -O -emit-library -module-name msvtouchid -target "$SWIFT_ARCH-apple-macos12.0" \
  -import-objc-header "$HERE/touchid/shm.h" "$HERE/touchid/touchid.swift" \
  -Xlinker -install_name -Xlinker @rpath/libmsvtouchid.dylib \
  -o "$APP/Contents/MacOS/libmsvtouchid.dylib"

ICONSET="$WORK/icon.iconset"
mkdir -p "$ICONSET"
for size in 16 32 64 128 256 512; do
  sips -z $size $size "$ICON" --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
  double=$((size * 2))
  if [ "$double" -le 1024 ]; then sips -z $double $double "$ICON" --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null; fi
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/multiserverview.icns"

sed "s/__VERSION__/$VER/g" "$HERE/Info.plist" > "$APP/Contents/Info.plist"

codesign --force --deep --sign - "$APP"
codesign --verify --deep --strict "$APP"

NAME="MultiServerView-$VER-macos-$ARCH"
(cd "$WORK" && ditto -c -k --keepParent MultiServerView.app "$OUT/$NAME.zip")

DMG="$WORK/dmg"
mkdir -p "$DMG"
cp -R "$APP" "$DMG/"
tiffutil -cathidpicheck "$HERE/dmg-background.png" "$HERE/dmg-background@2x.png" -out "$WORK/background.tiff"
if command -v create-dmg >/dev/null 2>&1 && create-dmg \
    --volname "MultiServerView" \
    --background "$WORK/background.tiff" \
    --window-pos 200 120 --window-size 660 400 \
    --icon-size 112 \
    --icon "MultiServerView.app" 170 205 \
    --hide-extension "MultiServerView.app" \
    --app-drop-link 490 205 \
    --no-internet-enable \
    "$OUT/$NAME.dmg" "$DMG"; then
  :
else
  echo "create-dmg is not available or failed: building a plain disk image" >&2
  rm -f "$OUT/$NAME.dmg"
  ln -s /Applications "$DMG/Applications"
  hdiutil create -volname "MultiServerView" -srcfolder "$DMG" -ov -format UDZO "$OUT/$NAME.dmg" >/dev/null
fi
ls -la "$OUT"
