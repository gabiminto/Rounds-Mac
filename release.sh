#!/usr/bin/env bash
set -euo pipefail

if [[ $# -lt 1 ]]; then
  echo "Usage: bash release.sh <tag> [title]" >&2
  echo "Example: bash release.sh v1.0.1" >&2
  exit 1
fi

TAG="$1"
TITLE="${2:-"$TAG — ROUNDS Mac Patcher & Windows Installer"}"
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

cd "$ROOT_DIR"

echo "==> Building all deliverables..."
bash "$ROOT_DIR/build-all.sh"

MAC_ZIP="$ROOT_DIR/dist/RoundsMacPatcher-macOS.zip"
WIN_ZIP="$ROOT_DIR/dist/RoundsUnlimited-Windows-Installer.zip"

echo "==> Packaging RoundsMacPatcher.app..."
rm -f "$MAC_ZIP"
ditto -c -k --sequesterRsrc --keepParent "$ROOT_DIR/dist/RoundsMacPatcher.app" "$MAC_ZIP"

echo "==> Publishing GitHub release $TAG..."
gh release create "$TAG" \
  "$MAC_ZIP" \
  "$WIN_ZIP" \
  --title "$TITLE" \
  --generate-notes

echo "==> Done! Release $TAG published."
