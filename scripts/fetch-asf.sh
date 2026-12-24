#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
version=6.3.9.6
expected=5fd371e56a94f162222837e2880f7c62b53734dbf6ee58504df0e9a7331d62c4
dest=runtime/asf
if [[ -d "$dest" && -n "$(ls -A "$dest")" ]]; then
  echo 'Refusing to overwrite existing runtime/asf; back it up or use a clean checkout.' >&2; exit 1
fi
tmp=$(mktemp -d)
trap 'rm -rf -- "$tmp"' EXIT
curl --fail --show-error --silent --location --proto '=https' "https://github.com/JustArchiNET/ArchiSteamFarm/releases/download/$version/ASF-generic.zip" -o "$tmp/ASF-generic.zip"
if command -v sha256sum >/dev/null; then actual=$(sha256sum "$tmp/ASF-generic.zip" | cut -d' ' -f1); else actual=$(shasum -a 256 "$tmp/ASF-generic.zip" | cut -d' ' -f1); fi
[[ "$actual" == "$expected" ]] || { echo 'ASF checksum mismatch; refusing to extract.' >&2; exit 1; }
mkdir -p "$tmp/unpacked"
unzip -q "$tmp/ASF-generic.zip" -d "$tmp/unpacked"
for dll in ArchiSteamFarm.dll SteamKit2.dll System.Composition.AttributedModel.dll; do
  [[ -f "$tmp/unpacked/$dll" ]] || { echo "Expected assembly absent: $dll" >&2; exit 1; }
done
mkdir -p runtime
if [[ -d "$dest" ]]; then rmdir "$dest"; fi
mv "$tmp/unpacked" "$dest"
echo 'Pinned ASF runtime prepared.'
