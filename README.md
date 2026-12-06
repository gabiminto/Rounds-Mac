# ROUNDS Mac Patcher & Unlimited Continue (Steam 1.1.2)

Native macOS patcher, BepInEx mods, and a Windows friend installer for Steam `ROUNDS` (`1.1.2`, Unity `2022.3.34f1`). It lets Mac and Windows players stay on the default Steam `1.1.2` branch with working Steam Invites, Room Codes, and infinite Continue past 5 rounds while keeping all stacked cards.

## How to Use (macOS)

1. Make sure `ROUNDS` on Steam is on the default public `1.1.2` branch (do not switch to `old-rounds-for-mods`).
2. Download `RoundsMacPatcher-macOS.zip` from Releases, unzip it, and open `RoundsMacPatcher.app` (Apple Silicon `arm64`, macOS 14 or newer).
   - Because the app is ad-hoc signed, Gatekeeper may block it on first launch. Right-click `RoundsMacPatcher.app` and choose Open, or run `xattr -cr RoundsMacPatcher.app` in Terminal.
3. Check that `ROUNDS.app` is detected automatically, or click `Choose ROUNDS.app…` to point to it.
4. Click `Patch / Update ROUNDS`.
5. Click `Copy Steam Launch Option`, then open Steam, go to `ROUNDS` -> `Properties` -> `General` -> `Launch Options`, and paste it in. This lets Steam load its overlay alongside BepInEx so Steam Invites work.
6. Launch `ROUNDS` from Steam (or click `Launch ROUNDS via Steam` in the app).

Optional features inside `RoundsMacPatcher.app`:
- (Experimental) Drop any Thunderstore `.zip` mod onto the window to install it into `BepInEx/plugins`, then enable, disable, or remove it from the plugins list. Most Thunderstore mods target the older `old-rounds-for-mods` Unity 2019 branch or DirectX shaders and may not work on Steam `1.1.2` macOS.
- Adjust Continue round counts and macOS Metal performance settings in the config view and click `Save Config`.
- Click `Export Windows Friend Installer…` to generate a `RoundsUnlimited-Windows-Installer.zip` pre-configured with your Continue settings.
- Click `Restore Vanilla` at any time to remove the patch and restore the original game files.

## How to Use (Windows)

1. Make sure `ROUNDS` on Steam is on the default public `1.1.2` branch.
2. Download `RoundsUnlimited-Windows-Installer.zip` from Releases (or get the exported zip from your Mac friend) and extract all files into a folder.
3. Double-click `Install-RoundsMod.bat` and click `Install / Update Mod`.
4. Launch `ROUNDS` normally from Steam and join or invite via Steam Invite or Room Code.

To go back to vanilla on Windows, run `Install-RoundsMod.bat` and click `Uninstall / Restore Vanilla`.

## What Is Included

### `RoundsMacPatcher.app`
A native SwiftUI app (`patcher-mac/`) that detects `ROUNDS.app`, verifies vanilla `Assembly-CSharp.dll`, installs BepInEx 5.4.23.6 macOS Universal (arm64 Doorstop 4.6.0 with an optional Rosetta `x86_64` toggle), strips quarantine attributes, sets `UNITY_USE_METAL_DISPLAY_LINK=0`, and manages plugins and config files.

### `RoundsUnlimitedContinue.dll` (Mac + Windows 1.1.2)
Replaces the game-over rematch prompt with a Photon-synced Continue (`RPCA_PlayAgain`) that adds 5 rounds by default and returns to card picking with all stacked cards intact. It also fixes `RoundCounter.Clear` deferred-`Destroy` index corruption, wraps and caps HUD round pips past 15 rounds, clamps `GetPointPos` to avoid out-of-bounds errors, and compacts `CardBar` when stacking many cards.

### `RoundsMacFixes.dll` (macOS 1.1.2)
Fixes macOS Unity 2022 Metal rendering and performance issues:
- `SFRenderer` Metal GPU fix: replaces `RenderTextureFormat.ARGB1555` with Metal-supported formats (`ARGBHalf`/`ARGB32`), scales lightmap and shadowmap resolution, and caps dynamic `SFLight` passes per frame.
- `DynamicParticles` material leak fix: uses `MaterialPropertyBlock` instead of cloning `renderer.material` per hit.
- `GeneralParticleSystem` slow-mo fix: corrects the `Time.unscaledTime` vs `Time.time` mismatch that spawned UI particle coroutines every frame during slow motion.
- Metal frame pacing: adds configurable FPS cap, VSync override, Retina `ScalableBufferManager` render scale, incremental Mono GC slice tuning, and ProMotion resolution deduplication.
- Stability and compatibility: fixes `MapManager.RPCA_LoadLevel` `sceneLoaded` subscription races and `WaitForMapToBeLoaded` soft-locks, and includes an optional runtime Metal shader fallback for third-party Thunderstore AssetBundles.

### `RoundsUnlimited-Windows-Installer.zip`
A self-contained PowerShell WinForms installer (`installer-win/`) that locates Steam `ROUNDS` across all Steam libraries (`libraryfolders.vdf` and the Windows Registry), installs Windows BepInEx 5.4.23.6 and `RoundsUnlimitedContinue.dll`, and supports one-click uninstall.

## Building from Source

Game binaries and toolchains are gitignored (`ROUNDS.app/`, `backups/`, `.tools/`, `.nuget/`, `dist/`), so you need to provide the local dependencies before building.

### Prerequisites
- macOS 14 or newer with Xcode Command Line Tools (`swiftc`, `swift`, `xcrun`, `codesign`), `python3`, and `zip`
- .NET SDK installed at `.tools/dotnet/` (used by `build-all.sh`)
- A vanilla copy of Steam `ROUNDS.app` (`1.1.2`) placed at `backups/ROUNDS-vanilla.app` (`mods/Directory.Build.props` reads `Assembly-CSharp.dll`, `Photon*.dll`, and `UnityEngine*.dll` from `backups/ROUNDS-vanilla.app/Contents/Resources/Data/Managed`)
- BepInEx 5.4.23.6 archives placed in `.tools/bepinex/`:
  - `.tools/bepinex/BepInEx_macos_universal_5.4.23.6.zip`, also extracted to `.tools/bepinex/macos/` so `BepInEx.dll` and `0Harmony.dll` are available in `.tools/bepinex/macos/BepInEx/core/`
  - `.tools/bepinex/BepInEx_win_x64_5.4.23.6.zip`

### Build Commands

Build the C# mods, the Windows installer zip, and `RoundsMacPatcher.app` into `dist/`:

```bash
bash build-all.sh
```

Build and publish a GitHub release (requires `gh` CLI authenticated):

```bash
bash release.sh v1.0.1
```

## Project Layout

- `mods/` (`RoundsMods.sln`, `RoundsUnlimitedContinue`, `RoundsMacFixes`): C# BepInEx 5 plugins targeting `netstandard2.1`
- `patcher-mac/`: SwiftUI macOS patcher source and `build-app.sh`
- `installer-win/`: Windows batch/PowerShell installer and `build-windows-bundle.sh`
- `docs/decompilation-audit.md`: Notes from auditing the `1.1.2` game assemblies
- `build-all.sh` and `release.sh`: Full build and GitHub release scripts

## AI Disclosure

Parts of this project, including the C# BepInEx plugins, SwiftUI patcher, Windows installer, and documentation, were written and audited with AI coding assistants.
