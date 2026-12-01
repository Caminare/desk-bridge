#!/usr/bin/env bash
# Builds libdeskbridge_mac.dylib (universal: arm64 + x86_64) from DeskBridgeMac.swift. Needs Xcode's command line tools.
# Usage: native/build.sh [output-dir]   (default: native/out)
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="${1:-$here/out}"
mkdir -p "$out"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
for arch in arm64 x86_64; do
  xcrun swiftc -O -swift-version 5 -emit-library -module-name DeskBridgeMac \
    -target "$arch-apple-macos13.0" \
    -framework ScreenCaptureKit -framework CoreMedia -framework CoreVideo -framework CoreGraphics -framework ImageIO -framework IOKit -framework ApplicationServices -framework UniformTypeIdentifiers \
    -Xlinker -install_name -Xlinker @rpath/libdeskbridge_mac.dylib \
    "$here/DeskBridgeMac.swift" -o "$work/libdeskbridge_mac-$arch.dylib"
done
lipo -create "$work/libdeskbridge_mac-arm64.dylib" "$work/libdeskbridge_mac-x86_64.dylib" -output "$out/libdeskbridge_mac.dylib"
codesign --force --sign - "$out/libdeskbridge_mac.dylib"
echo "Built $out/libdeskbridge_mac.dylib"
