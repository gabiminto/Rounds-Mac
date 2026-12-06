# AGENTS.md — Rounds-Mac

## Project Goal
Native macOS `ROUNDS.app` (`1.1.2`, Unity `2022.3.34f1` Universal Mono) mod suite + patcher + Windows friend one-click installer:
1. **`RoundsUnlimitedContinue.dll`** (cross-platform Mac + Windows `1.1.2`): Infinite **Continue** past 5 rounds keeping all stacked cards forever, safe `RoundCounter` & `CardBar` high-round/high-card UI, native Unity 2022 UI (zero DirectX AssetBundles, zero shader glitches), native Steam invites & Photon `1.1.2` sync intact.
2. **`RoundsMacFixes.dll`** (macOS `1.1.2`): Metal Display Link fix (`UNITY_USE_METAL_DISPLAY_LINK=0`), Retina render scale + FPS cap + VSync (fixes Metal input lag), stacked-card combat particle/post-processing/shadow/GC optimizations, clean Harmony fix for `MapManager.WaitForMapToBeLoaded` & macOS input/lobby bugs, plus optional runtime Metal shader fallback for dragged-and-drop Thunderstore AssetBundles.
3. **`RoundsMacPatcher.app`** (native SwiftUI macOS app): Auto-detects `ROUNDS.app`, backup/restore vanilla, 1-click patch/unpatch with macOS BepInEx 5 Universal + Steam Launch Options, drag-and-drop Thunderstore `.zip` installer, live mod/perf settings UI, and 1-click **Export Windows Friend Installer**.
4. **Windows One-Click Installer**: Self-contained Windows `1.1.2` installer (PowerShell WinForms GUI via `Install-RoundsMod.bat`) auto-detecting Steam `ROUNDS`, installing Windows BepInEx 5 + `RoundsUnlimitedContinue.dll` + 1-click uninstall/restore.

## Hard Rules & Constraints
- **Keep everything on the SSD:** `/Volumes/Gabi's SSD/CodingProjects/Rounds-Mac` (use `.tools/dotnet`, `.nuget`, `backups/`, `working-game/`). Do not bloat the internal Mac SSD.
- **Never commit game binaries or toolchains:** `ROUNDS.app/`, `backups/`, `working-game/`, `.tools/`, `.nuget/` are gitignored.
- **Never mutate the live Steam install** unless explicitly instructed by the user; test against `working-game/ROUNDS.app` copied from `backups/ROUNDS-vanilla.app`.
- **Public git repo:** Never commit secrets, personal identifiers, or hardcoded local paths; publish releases via `release.sh`.
- **No desktop notifications** (`BOUNCE_NOTIFY=0`).

## Model & Delegation Policy (User Mandated)
- **Prefer Gemini models**; **NEVER use `xhigh`** thinking/effort models.
- **Hydrogen** (e.g., `gemini-4-hydrogen-high`): patching, binary/config adjustments, quick targeted fixes.
- **Neon** (e.g., `gemini-4-neon-high`): primary code writing (C# mods, SwiftUI app, Windows installer).
- **Carbon**: sanity checks, reviews, and advanced code editing.
- **OpenAI models**: allowed only sparingly / keep limited.

## SSD Toolchain Environment
```bash
export ROUNDS_ROOT="/Volumes/Gabi's SSD/CodingProjects/Rounds-Mac"
export DOTNET_ROOT="$ROUNDS_ROOT/.tools/dotnet"
export DOTNET_CLI_HOME="$ROUNDS_ROOT/.dotnet"
export NUGET_PACKAGES="$ROUNDS_ROOT/.nuget/packages"
export PATH="$DOTNET_ROOT:$ROUNDS_ROOT/.tools/bin:$PATH"
```
