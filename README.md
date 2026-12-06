# ROUNDS Mac Patcher & Unlimited Continue (Steam 1.1.2)

Native macOS `ROUNDS.app` (`1.1.2`, Unity `2022.3.34f1` Universal Mono) mod suite, SwiftUI patcher app, and 1-click Windows friend installer — built so Mac and Windows friends stay on default Steam `1.1.2` with working **Steam Invites**, **Room Codes**, **zero DirectX shader glitches**, and **infinite Continue keeping all stacked cards past 5 rounds**.

## Deliverables (`dist/`)

1. **`dist/RoundsMacPatcher.app`** — Standalone native macOS SwiftUI app:
   - Auto-detects `ROUNDS.app`, verifies vanilla `Assembly-CSharp.dll` integrity, and patches/unpatches in 1 click.
   - Installs **BepInEx 5.4.23.6 macOS Universal** (native Apple Silicon `arm64` Doorstop 4.6.0 + optional Rosetta `x86_64` toggle), strips quarantine, sets `UNITY_USE_METAL_DISPLAY_LINK=0`, and provides the exact Steam Launch Option so **Steam Overlay & Steam Invites** work natively.
   - **Drag-and-drop Thunderstore `.zip` installer** (parses `manifest.json`, enables/disables/removes plugins, warns on legacy 2019 `UnboundLib` dependencies, skips Windows `winhttp.dll`).
   - Live configuration editor for Continue rounds and macOS Metal performance settings.
   - **1-Click Export Windows Friend Installer** (pre-bakes your exact Continue round settings into the Windows zip).
2. **`dist/plugins/RoundsUnlimitedContinue.dll`** (Mac + Windows `1.1.2`):
   - Replaces the game-over rematch trap with a Photon-synced **Infinite Continue** (`RPCA_PlayAgain` — zero new RPCs, zero external AssetBundles) that adds `+5` rounds (configurable) and transitions cleanly into card picking with **all stacked cards preserved**.
   - Fixes `RoundCounter.Clear` deferred-`Destroy` index corruption, scales/caps pips safely past 15/50+ rounds, clamps `GetPointPos` to prevent crashes, and compacts `CardBar` when stacking dozens of cards.
3. **`dist/plugins/RoundsMacFixes.dll`** (macOS `1.1.2` Performance & Bug Fixes):
   - **`SFRenderer` Metal GPU fix:** Replaces non-Metal-native `RenderTextureFormat.ARGB1555` with `ARGBHalf`/`ARGB32`, scales lightmap/shadowmap resolution, and caps dynamic `SFLight` passes per frame during chaotic stacked-card fights.
   - **`DynamicParticles` material-leak fix:** Replaces per-hit `renderer.material.color` cloning with `MaterialPropertyBlock`.
   - **`GeneralParticleSystem` slow-mo fix:** Fixes the `Time.unscaledTime` vs `Time.time` clock mismatch that spawned UI particle coroutines every frame during slow-mo.
   - **Metal frame pacing:** Configurable FPS cap (`120` default), VSync override, Retina `ScalableBufferManager` render scale, incremental Mono GC slice tuning, and ProMotion resolution deduplication.
   - **Stability & compatibility:** Fixes `MapManager.RPCA_LoadLevel` `sceneLoaded` subscription race + `WaitForMapToBeLoaded` soft-lock timeout, and adds an optional runtime Metal shader fallback for third-party Thunderstore AssetBundles.
4. **`dist/RoundsUnlimited-Windows-Installer.zip`** (Windows Friend 1-Click Installer):
   - Auto-detects Steam `ROUNDS` across all drives (`libraryfolders.vdf` + Registry), installs Windows BepInEx 5.4.23.6 + `RoundsUnlimitedContinue.dll`, and supports 1-click **Uninstall / Restore Vanilla**.

## Quick Build (All Caches on SSD)

```bash
bash build-all.sh
```
