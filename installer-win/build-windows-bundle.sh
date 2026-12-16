#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WIN_DIR="$ROOT_DIR/installer-win"
STAGE_DIR="$ROOT_DIR/dist/win-installer-stage/RoundsUnlimited-Windows-Installer"
OUT_ZIP="$ROOT_DIR/dist/RoundsUnlimited-Windows-Installer.zip"

BEPINEX_WIN_ZIP="$ROOT_DIR/.tools/bepinex/BepInEx_win_x64_5.4.23.6.zip"
MOD_DLL="$ROOT_DIR/dist/plugins/RoundsUnlimitedContinue.dll"
NEURAL_BOT_DLL="$ROOT_DIR/dist/plugins/RoundsNeuralBot.dll"
TRACE_RECORDER_DLL="$ROOT_DIR/dist/plugins/RoundsTraceRecorder.dll"

if [[ ! -f "$BEPINEX_WIN_ZIP" ]]; then
  echo "Error: Missing $BEPINEX_WIN_ZIP" >&2
  exit 1
fi
if [[ ! -f "$MOD_DLL" ]]; then
  echo "Error: Missing $MOD_DLL (build mods/RoundsMods.sln first)" >&2
  exit 1
fi

rm -rf "$STAGE_DIR" "$OUT_ZIP"
mkdir -p "$STAGE_DIR/payload"

cp "$WIN_DIR/Install-RoundsMod.bat" "$STAGE_DIR/"
cp "$WIN_DIR/installer.ps1" "$STAGE_DIR/"
cp "$WIN_DIR/README.txt" "$STAGE_DIR/"
cp "$BEPINEX_WIN_ZIP" "$STAGE_DIR/payload/BepInEx_win_x64.zip"
cp "$MOD_DLL" "$STAGE_DIR/payload/RoundsUnlimitedContinue.dll"
if [[ -f "$NEURAL_BOT_DLL" ]]; then
  cp "$NEURAL_BOT_DLL" "$STAGE_DIR/payload/RoundsNeuralBot.dll"
fi
if [[ -f "$ROOT_DIR/mods/RoundsNeuralBot/Payloads/best.json" ]]; then
  cp "$ROOT_DIR/mods/RoundsNeuralBot/Payloads/best.json" "$STAGE_DIR/payload/best.json"
fi
if [[ -f "$ROOT_DIR/mods/RoundsNeuralBot/Payloads/card-synergies.json" ]]; then
  cp "$ROOT_DIR/mods/RoundsNeuralBot/Payloads/card-synergies.json" "$STAGE_DIR/payload/card-synergies.json"
fi
if [[ -f "$TRACE_RECORDER_DLL" ]]; then
  cp "$TRACE_RECORDER_DLL" "$STAGE_DIR/payload/RoundsTraceRecorder.dll"
fi

cat > "$STAGE_DIR/payload/com.roundsmac.rounds.unlimitedcontinue.cfg" << 'CFG_EOF'
[Continue]
Enabled = true
InitialRoundsToWin = 5
ExtraRoundsPerContinue = 5
OfferRematchOnDecline = true
OnlineSyncTimeoutSeconds = 20

[UI]
MaxVisibleRoundPips = 15
CompactCardBarThreshold = 8

[Stability]
FixFirstSlotCardFilter = false
CFG_EOF

(cd "$(dirname "$STAGE_DIR")" && zip -qr "$OUT_ZIP" "$(basename "$STAGE_DIR")")
rm -rf "$(dirname "$STAGE_DIR")"

echo "Built Windows friend installer: $OUT_ZIP ($(du -h "$OUT_ZIP" | awk '{print $1}'))"
