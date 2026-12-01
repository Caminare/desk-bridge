#!/usr/bin/env bash
# Publishes the macOS agent for one runtime and packs the release zip: a DeskBridge folder holding the agent, the
# Swift shim, "Read me first.txt" and the third-party licenses.
#
# CI runs this on every Mac agent change (version 0.0.0-ci) and on agent-vX.Y.Z tags (version X.Y.Z), where the zips
# become GitHub release assets that the Host tab links to. The zip names have no version in them, so
# releases/latest/download/deskbridge-agent-macos-arm64.zip always resolves.
#
# The zip holds one folder, DeskBridge, so double-clicking it in Finder (or Safari's auto-unzip) gives a folder with
# that name. Needs macOS (ditto) and native/out/libdeskbridge_mac.dylib (native/build.sh).
#
# Usage: eng/package-release.sh <version> <osx-arm64|osx-x64> [output-dir]
set -euo pipefail

version="${1:?usage: package-release.sh <version> <osx-arm64|osx-x64> [output-dir]}"
rid="${2:?usage: package-release.sh <version> <osx-arm64|osx-x64> [output-dir]}"
root="$(cd "$(dirname "$0")/.." && pwd)"
out="${3:-$root/artifacts/release}"

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
  echo "Version '$version' is not X.Y.Z or X.Y.Z-suffix." >&2
  exit 2
fi
case "$rid" in
  osx-arm64) zip_name="deskbridge-agent-macos-arm64.zip" ;;
  osx-x64) zip_name="deskbridge-agent-macos-x64.zip" ;;
  *) echo "Unknown runtime '$rid' (osx-arm64 or osx-x64)." >&2; exit 2 ;;
esac

shim="$root/native/out/libdeskbridge_mac.dylib"
if [[ ! -f "$shim" ]]; then
  echo "$shim is missing. Run native/build.sh first." >&2
  exit 2
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
stage="$work/DeskBridge"

dotnet publish "$root/src/DeskBridge.Agent.Mac.App" -c Release -r "$rid" --self-contained \
  -p:Version="$version" -o "$stage" --nologo

for file in DeskBridge.Agent libdeskbridge_mac.dylib DeskBridge.Agent.deps.json; do
  [[ -f "$stage/$file" ]] || { echo "Published output lacks $file." >&2; exit 1; }
done

# The runtime pack the publish used, from deps.json, so the bundled .NET license always matches the runtime.
pack_id="Microsoft.NETCore.App.Runtime.$rid"
pack_version="$(python3 -c '
import json, sys
libraries = json.load(open(sys.argv[1]))["libraries"]
prefix = "runtimepack." + sys.argv[2] + "/"
print(next(name[len(prefix):] for name in libraries if name.startswith(prefix)))
' "$stage/DeskBridge.Agent.deps.json" "$pack_id")"
packages="${NUGET_PACKAGES:-$(dotnet nuget locals global-packages --list | sed -E 's/^global-packages:[[:space:]]*//')}"
netcore="${packages%/}/$(echo "$pack_id" | tr '[:upper:]' '[:lower:]')/$pack_version"

# Every file is required: a release without its notices must fail, not ship.
copy() {
  local source="$1" target="$stage/$2"
  [[ -f "$source" ]] || { echo "Missing release file: $source" >&2; exit 1; }
  mkdir -p "$(dirname "$target")"
  cp "$source" "$target"
}
copy "$root/READ-ME-FIRST.txt" "Read me first.txt"
copy "$root/THIRD-PARTY-NOTICES.txt" "THIRD-PARTY-NOTICES.txt"
copy "$netcore/LICENSE.TXT" "licenses/dotnet/LICENSE.TXT"
copy "$netcore/THIRD-PARTY-NOTICES.TXT" "licenses/dotnet/THIRD-PARTY-NOTICES.TXT"
copy "$root/../windows/licenses/Concentus.txt" "licenses/Concentus.txt"

mkdir -p "$out"
zip="$(cd "$out" && pwd)/$zip_name"
rm -f "$zip"
# ditto keeps the executable bits and symlinks, and packs the folder itself (--keepParent), as Finder's Compress does.
ditto -c -k --sequesterRsrc --keepParent "$stage" "$zip"
echo "Packed $zip (agent $version, $rid)"
