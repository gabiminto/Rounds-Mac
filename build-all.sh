#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export DOTNET_ROOT="$ROOT_DIR/.tools/dotnet"
export DOTNET_CLI_HOME="$ROOT_DIR/.dotnet"
export NUGET_PACKAGES="$ROOT_DIR/.nuget/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

echo "==> 1/3 Building C# BepInEx mods (RoundsUnlimitedContinue + RoundsMacFixes + RoundsNeuralBot + RoundsScriptedBot + RoundsTraceRecorder)..."
"$DOTNET_ROOT/dotnet" build "$ROOT_DIR/mods/RoundsMods.sln" -c Release --no-restore -m:1 -p:UseSharedCompilation=false

echo "==> 2/3 Building Windows 1-Click Friend Installer..."
bash "$ROOT_DIR/installer-win/build-windows-bundle.sh"

echo "==> 3/3 Building RoundsMacPatcher.app..."
bash "$ROOT_DIR/patcher-mac/build-app.sh"

echo ""
echo "All deliverables ready in $ROOT_DIR/dist:"
ls -lh "$ROOT_DIR/dist"
