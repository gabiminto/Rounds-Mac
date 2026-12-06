# ROUNDS 1.1.2 (Unity 2022.3.34f1 Mono) Decompilation Audit

Target: `backups/ROUNDS-vanilla.app` (`CFBundleShortVersionString = 1.1.2`, Unity `2022.3.34f1`, Universal `arm64`+`x86_64` Mono).
`Assembly-CSharp.dll` SHA-256: `4509e77d6af4d0a9934d39c664531585df0a740c9569b3838fc2e11fd9aa8f2a`.

---

## 1. Infinite Continue (`RoundsUnlimitedContinue.dll` — Mac + Windows)

### `GM_ArmsRace` (`Assembly-CSharp.dll`)
- **Vanilla behavior:** `GameOverTransition(int winningTeamID)` shows victory text for 2s and ALWAYS calls `GameOverRematch(winningTeamID)` (line 321).
- **Hidden unused vanilla code:** `GameOverContinue(int winningTeamID)` (lines 402-407), `GetContinueYesNo` (lines 409-419), and `DoContinue()` (lines 421-427) ALREADY exist in `GM_ArmsRace`, complete with `m_localizedContinue` (`LocalizedString`)!
- **Three bugs in vanilla's unused `GameOverContinue` / `DoContinue` we MUST fix:**
  1. **No Photon multiplayer sync:** Unlike `IDoRematch()` (which sends existing vanilla RPC `RPCA_PlayAgain` and waits for `waitingForOtherPlayer`), `DoContinue()` runs locally immediately. Fix: run a synced coroutine `IDoContinue()` that uses the existing vanilla RPC `RPCA_PlayAgain` (zero new Photon RPCs required!) so both host & client confirm Continue before advancing in lockstep.
  2. **Double `LoadNextLevel()` race:** `GameOverContinue` calls `MapManager.instance.LoadNextLevel()`, and then `DoContinue()` → `RoundOver()` → `RoundTransition()` calls `MapManager.instance.LoadNextLevel()` a SECOND time, which can race `MapManager.WaitForMapToBeLoaded`! Fix: skip the redundant `LoadNextLevel()` in `GameOverContinue` (let `RoundTransition` load once, or guard `MapManager`).
  3. **Choosing "No" on Continue:** In vanilla `GetContinueYesNo`, choosing `No` calls `DoRestart()` (kicks back to menu). Better UX: if `No` is chosen on Continue, fall through to `GameOverRematch(currentWinningTeamID)` so players can still choose fresh-cards Rematch or exit to Menu! (Also sync when one player picks No vs Yes.)
  4. **Resetting `roundsToWinGame`:** Vanilla `ResetMatch()` and `OnEnable()` never reset `roundsToWinGame` back to `5` after a previous extended match. Fix: reset `roundsToWinGame` to the configured initial value (default `5`) on `OnEnable()` and `ResetMatch()`.
  5. **What happens on Continue:** `DoContinue()` adds `ExtraRoundsPerContinue` (configurable, default `5`, or vanilla `2`) to `roundsToWinGame`, calls `UIHandler.instance.SetNumberOfRounds(roundsToWinGame)`, and calls `RoundOver(currentWinningTeamID, otherTeam)` — triggering `PointVisualizer.DoWinSequence`, card pick for the losing player, and continuing with **ALL stacked cards intact**!

### `RoundCounter` (`Assembly-CSharp.dll`)
- **Bug 1 (Deferred `Destroy` index corruption):** `SetNumberOfRounds()` calls `Clear()` (`UnityEngine.Object.Destroy(...)`) then immediately calls `Populate()` and `ReDraw()` on the same frame. Because `Destroy` doesn't remove children until frame end, `p1Parent.childCount` still includes the dying objects, scrambling pip indices and scales!
  - **Fix:** Detach children (`child.SetParent(null, false)`) before `Destroy(child.gameObject)` in `Clear()`.
- **Bug 2 (Index out of bounds in `GetPointPos` & off-screen pip overflow):**
  - `GetPointPos(int teamID)` calls `p1Parent.GetChild(p1Rounds)` (or `p2Rounds`) with zero bounds check! When `roundsNeeded` grows past visual pip capacity (e.g. 15, 25, 50 rounds) or if we cap visual pips cleanly (e.g. max 10 pips with scaling/wrap or windowed pip display), `GetPointPos` would throw `UnityException` and freeze `PointVisualizer.DoWinSequence`!
  - **Fix:** Clamp child index safely in `GetPointPos` (`Mathf.Clamp(..., 0, childCount - 1)`), and scale down pip spacing/size gracefully (or cap rendered pip count while displaying exact score cleanly) when `roundsNeeded > 5`.

### `CardBar` (`Assembly-CSharp.dll`)
- `AddCard(CardInfo)` instantiates a `CardBarButton` badge into a horizontal layout group (`m_source.transform.parent`).
- With 15–50+ stacked cards, `CardBar` can overflow off-screen; we can dynamically shrink/compact `CardBarButton` scale or layout spacing when `m_cards.Count > 10` so all stacked cards remain visible and hoverable!

---

## 2. macOS Performance & Bug Fixes (`RoundsMacFixes.dll`)

### Verified Root Causes Found in Code
1. **`SFRenderer.cs` (Lines 68-70, 450-498, 541-595) — Massive Metal GPU Bottleneck:**
   - Hardcodes `RenderTextureFormat.ARGB1555` (NOT natively renderable on Apple Metal!).
   - Renders EVERY `SFLight` twice per frame (`_lightMap` + `_ShadowMap`) using immediate-mode `GL.Viewport` + `Graphics.DrawMeshNow` + `Graphics.DrawTexture`! With stacked cards spawning dozens/hundreds of lit bullets, GPU draw passes explode.
   - **Fix:** Upgrade `lightmapFormat`/`lightmapFormatHDR` to Metal-native `RenderTextureFormat.ARGBHalf` (or `ARGB32`), add configurable `_lightMapScale`/`_shadowMapScale` multipliers + shadow toggle, and cap excess dynamic bullet `SFLight`s per frame when light count exceeds threshold.
2. **`DynamicParticles.cs` (Line 46) — Material Memory Leak on Every Bullet Hit:**
   - `componentInChildren.GetComponent<ParticleSystemRenderer>().material.color = projectielColor;` allocates a brand-new unfreed `Material` clone on EVERY bullet hit!
   - **Fix:** Replace with `MaterialPropertyBlock` (`GetPropertyBlock` / `SetColor("_Color", ...)` / `SetPropertyBlock`) — zero material leaks, zero GC churn, better Metal batching.
3. **`GeneralParticleSystem.cs` (Lines 204-211) — Slow-Mo UI Particle Coroutine Storm:**
   - Compares `Time.unscaledTime` against `lastEmissionTime = Time.time` AND multiplies interval by `Time.timeScale` even when `useTimeScale == false`! During ROUNDS slow-mo (`Time.timeScale = 0.01f`), UI particle systems spawn a coroutine EVERY frame, dirtying Unity UI Canvas meshes continuously.
   - **Fix:** Use consistent clock (`now = useTimeScale ? Time.time : Time.unscaledTime`), avoid `* Time.timeScale` when `!useTimeScale`, and add configurable emission rate cap.
4. **`OptionsData.cs` + `Optionshandler.cs` — Retina Resolution & Uncapped FPS Metal Input Lag:**
   - `Optionshandler` sets `QualitySettings.vSyncCount` but NEVER sets `Application.targetFrameRate`, causing uncapped FPS input lag (1–3s latency on macOS Metal) and thermal throttling.
   - `GetResolutionsWithHighestRefreshRate()` adds duplicate resolutions on ProMotion displays.
   - **Fix:** Deduplicate resolutions cleanly, enforce configurable `Application.targetFrameRate` + `QualitySettings.vSyncCount`, support Retina render scaling (`ScalableBufferManager.ResizeBuffers` / camera scale or window resolution cap), and launch with `UNITY_USE_METAL_DISPLAY_LINK=0` to prevent Unity 2022 macOS Cmd-Tab freezes.
5. **`ArtHandler.cs` — Heavy Post-Processing & Background Art:**
   - `ArtHandler` applies full-screen `PostProcessVolume` (Bloom, ChromaticAberration, ColorGrading) and animated background layers at full Retina resolution.
   - **Fix:** Add clean config toggles to lighten/disable expensive post-processing effects (`ChromaticAberration`, `Bloom`, `MotionBlur`, `AmbientOcclusion`) and background art layers without breaking visibility/shaders.
6. **`MapManager.cs` (Lines 93-106, 187-192) — Map-Load Soft-Lock Race:**
   - `RPCA_LoadLevel` subscribes `SceneManager.sceneLoaded += OnLevelFinishedLoading` AFTER calling `SceneManager.LoadScene`, and `WaitForMapToBeLoaded` loops forever (`while (currentLevelID != mapID) yield return null;`) with no timeout if `LoadNextLevel` is called twice or a scene callback races.
   - **Fix:** Subscribe BEFORE `LoadScene`, avoid duplicate subscriptions, and add a safe timeout/fallback in `WaitForMapToBeLoaded` (cleanly replacing the old 1-byte hack in `ROUNDS.app` while running on pristine vanilla `Assembly-CSharp.dll`).
7. **Steam Overlay & Invites (`SteamManager.cs` + `ClientSteamLobby.cs` + `SteamRuntimeManager.cs`):**
   - `SteamManager.Awake()` calls `SteamAPI.RestartAppIfNecessary(AppId_t.Invalid)` and `SteamAPI.Init()`.
   - `ClientSteamLobby.ShowInviteScreenWhenConnected()` calls `SteamFriends.ActivateGameOverlayInviteDialog(CurrentLobby)` — which REQUIRES Steam Overlay (`gameoverlayrenderer.dylib`) to be injected by launching through Steam!
   - **Fix:** Our macOS Patcher leaves `SteamPlatformRuntime.dll` & `ClientSteamLobby` completely intact, ensures `steam_appid.txt` (`1557740`) is present when testing standalone, and configures Steam Launch Options (`"<path>/run_bepinex.sh" %command%`) so launching ROUNDS from Steam injects BOTH BepInEx AND Steam Overlay cleanly!
8. **Optional Runtime Metal Shader Fallback (for Drag-and-Drop Thunderstore Mods):**
   - Hook `AssetBundle.LoadAsset` / scene material checks to detect pink/error (`Hidden/InternalErrorShader` or unsupported) shaders on loaded mod assets and rebind them to native Unity 2022 Metal built-in shaders (`Sprites/Default`, `UI/Default`, `TextMeshPro/Distance Field`, `Standard`).
