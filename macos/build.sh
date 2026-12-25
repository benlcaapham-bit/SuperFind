#!/bin/bash
# Tạo build/SuperFind.app. Cần macOS 13+ và Command Line Tools (xcode-select --install).
#   ./build.sh          tạo app
#   ./build.sh test     tạo app rồi chạy kiểm thử
set -euo pipefail
cd "$(dirname "$0")"
OUT=build
APP=$OUT/SuperFind.app
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources" $OUT/icon.iconset $OUT/obj

ARCHS="${ARCHS:-arm64 x86_64}"
for a in $ARCHS; do
  swiftc -O -wmo -swift-version 5 -target "$a-apple-macos13.0" Core/*.swift App/*.swift -o "$OUT/obj/SuperFind-$a"
done
lipo -create $(for a in $ARCHS; do echo "$OUT/obj/SuperFind-$a"; done) -output "$APP/Contents/MacOS/SuperFind"

for s in 16 32 128 256 512; do
  sips -z $s $s icon.png --out "$OUT/icon.iconset/icon_${s}x${s}.png" >/dev/null
  sips -z $((s * 2)) $((s * 2)) icon.png --out "$OUT/icon.iconset/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns $OUT/icon.iconset -o "$APP/Contents/Resources/AppIcon.icns"
cp Info.plist "$APP/Contents/Info.plist"
codesign --force --sign - "$APP"
echo "Xong: macos/$APP"

if [ "${1:-}" = test ]; then
  swiftc -O -wmo -swift-version 5 Core/*.swift Tests/main.swift -o $OUT/tests
  mkdir -p $OUT/test-work
  $OUT/tests "$PWD/$OUT/test-work"
fi
