using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using FriendlyFoe;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;
using UnityEngine.SceneManagement;
using UnityEngine.Scripting;
using UnityEngine.UI;

namespace RoundsMacFixes
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.roundsmac.rounds.macfixes";
        public const string PluginName = "ROUNDS macOS Fixes & Optimizations";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        private Harmony _harmony;

        // Frame Pacing & Display
        internal static ConfigEntry<int> TargetFPS;
        internal static ConfigEntry<int> VSyncMode;
        internal static ConfigEntry<float> RenderScale;
        internal static ConfigEntry<float> GcTimeSliceMs;
        internal static ConfigEntry<bool> FixMacCursorReset;
        internal static ConfigEntry<bool> ThrottleBackgroundCpu;
        internal static ConfigEntry<int> BackgroundFPS;

        // Metal Lighting & Post-Processing
        internal static ConfigEntry<bool> FixMetalLightmapFormat;
        internal static ConfigEntry<float> LightmapDownscaleMultiplier;
        internal static ConfigEntry<bool> EnableSoftShadows;
        internal static ConfigEntry<int> MaxDynamicLights;
        internal static ConfigEntry<bool> ReducePostProcessing;
        internal static ConfigEntry<bool> DisableBackgroundArt;

        // Stacked-Card Combat Particles & Leaks
        internal static ConfigEntry<bool> FixBulletMaterialLeak;
        internal static ConfigEntry<int> MaxBulletHitSpawnsPerFrame;
        internal static ConfigEntry<bool> FixSlowMoParticleStorm;
        internal static ConfigEntry<float> ParticleRateMultiplier;

        // Stability & Mod Compatibility
        internal static ConfigEntry<bool> FixMapLoadRace;
        internal static ConfigEntry<float> MapLoadTimeoutSeconds;
        internal static ConfigEntry<bool> EnableModShaderFallback;

        private float _nextEnforceTime;
        private Texture2D _dummyCursorTex;
        private bool _cursorLeftViewport;
        private bool _cursorRefreshQueued;
        private float _lastCursorRefreshTime;

        private void Awake()
        {
            Log = Logger;
            // Prevent Unity 2022 scene loads from destroying the BepInEx manager when HideManagerGameObject is false.
            gameObject.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);

            TargetFPS = Config.Bind(
                "Display",
                "TargetFPS",
                60,
                new ConfigDescription("Frame rate cap to prevent macOS Metal uncapped-FPS input lag, stutter, and thermal throttling (0 = unlimited).", new AcceptableValueRange<int>(0, 240)));

            VSyncMode = Config.Bind(
                "Display",
                "VSyncMode",
                0,
                new ConfigDescription("VSync override: -1 = leave game setting, 0 = Off (recommended on macOS to eliminate VSync stutter), 1 = Every VBlank.", new AcceptableValueRange<int>(-1, 1)));

            RenderScale = Config.Bind(
                "Display",
                "RenderScale",
                0.85f,
                new ConfigDescription("Dynamic Metal render scale for Retina displays (0.85 = sharp & fast on Apple Silicon, 1.0 = native).", new AcceptableValueRange<float>(0.5f, 1.0f)));

            GcTimeSliceMs = Config.Bind(
                "Display",
                "GcTimeSliceMs",
                2.0f,
                new ConfigDescription("Incremental Mono GC max time slice in milliseconds to prevent frame hitches.", new AcceptableValueRange<float>(0.5f, 10.0f)));

            FixMacCursorReset = Config.Bind(
                "Display",
                "FixMacCursorReset",
                true,
                "Restore ROUNDS custom crosshair cursor when mouse returns from off-screen or the macOS top title/traffic-light bar.");

            ThrottleBackgroundCpu = Config.Bind(
                "Display",
                "ThrottleBackgroundCpu",
                true,
                "Throttle frame rate and yield CPU while ROUNDS is unfocused/minimized on macOS to prevent Unity Metal/PhysX 800% CPU spin loops.");

            BackgroundFPS = Config.Bind(
                "Display",
                "BackgroundFPS",
                12,
                new ConfigDescription("Frame rate cap while unfocused/minimized when ThrottleBackgroundCpu is enabled.", new AcceptableValueRange<int>(5, 30)));

            FixMetalLightmapFormat = Config.Bind(
                "Graphics",
                "FixMetalLightmapFormat",
                true,
                "Replace non-Metal-native ARGB1555 render textures in SFRenderer with native ARGBHalf/ARGB32.");

            LightmapDownscaleMultiplier = Config.Bind(
                "Graphics",
                "LightmapDownscaleMultiplier",
                1.5f,
                new ConfigDescription("Multiplier applied to SFRenderer lightmap/shadowmap downscale (higher = faster GPU, slightly softer 2D lighting).", new AcceptableValueRange<float>(1.0f, 3.0f)));

            EnableSoftShadows = Config.Bind(
                "Graphics",
                "EnableSoftShadows",
                true,
                "Keep 2D soft shadows enabled (disable for maximum FPS on older Macs or huge stacked-card fights).");

            MaxDynamicLights = Config.Bind(
                "Graphics",
                "MaxDynamicLights",
                24,
                new ConfigDescription("Cap simultaneous dynamic SFLight draw passes per frame so 100+ stacked-card bullets don't tank Metal FPS.", new AcceptableValueRange<int>(8, 128)));

            ReducePostProcessing = Config.Bind(
                "Graphics",
                "ReducePostProcessing",
                true,
                "Disable heavy Chromatic Aberration / Motion Blur / Ambient Occlusion and lighten Bloom on macOS.");

            DisableBackgroundArt = Config.Bind(
                "Graphics",
                "DisableBackgroundArt",
                false,
                "Turn off animated background art layers for maximum FPS.");

            FixBulletMaterialLeak = Config.Bind(
                "Particles",
                "FixBulletMaterialLeak",
                true,
                "Use MaterialPropertyBlock in DynamicParticles.PlayBulletHit instead of cloning renderer.material on every bullet hit.");

            MaxBulletHitSpawnsPerFrame = Config.Bind(
                "Particles",
                "MaxBulletHitSpawnsPerFrame",
                4,
                new ConfigDescription("Maximum bullet-hit particle bursts spawned per frame.", new AcceptableValueRange<int>(1, 12)));

            FixSlowMoParticleStorm = Config.Bind(
                "Particles",
                "FixSlowMoParticleStorm",
                true,
                "Fix GeneralParticleSystem's unscaledTime vs Time.time bug that spawns a coroutine every frame during slow-mo.");

            ParticleRateMultiplier = Config.Bind(
                "Particles",
                "ParticleRateMultiplier",
                0.75f,
                new ConfigDescription("Scale UI/general particle emission rate (lower = smoother during heavy card stacks).", new AcceptableValueRange<float>(0.1f, 1.0f)));

            FixMapLoadRace = Config.Bind(
                "Stability",
                "FixMapLoadRace",
                true,
                "Subscribe SceneManager.sceneLoaded before LoadScene and guard MapManager.WaitForMapToBeLoaded against infinite soft-locks.");

            MapLoadTimeoutSeconds = Config.Bind(
                "Stability",
                "MapLoadTimeoutSeconds",
                6.0f,
                new ConfigDescription("Fallback timeout in seconds for MapManager.WaitForMapToBeLoaded before recovering cleanly.", new AcceptableValueRange<float>(2.0f, 20.0f)));

            EnableModShaderFallback = Config.Bind(
                "Compatibility",
                "EnableModShaderFallback",
                true,
                "Automatically rebind unsupported DirectX-only shaders from dragged-and-drop Thunderstore mod AssetBundles to native Unity 2022 Metal shaders.");

            ApplyDisplayAndGcSettings();

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(DisplayAndOptionsPatches));
            _harmony.PatchAll(typeof(AspectRatioAndLetterboxPatches));
            _harmony.PatchAll(typeof(SfRendererPatches));
            _harmony.PatchAll(typeof(ParticleOptimizationPatches));
            _harmony.PatchAll(typeof(ArtHandlerPatches));
            _harmony.PatchAll(typeof(MapManagerPatches));
            _harmony.PatchAll(typeof(UiVersionBadgePatches));
            SceneManager.sceneLoaded += UiVersionBadgePatches.OnSceneLoaded;
            if (EnableModShaderFallback.Value)
            {
                _harmony.PatchAll(typeof(MetalShaderFallbackPatches));
                SceneManager.sceneLoaded += MetalShaderFallbackPatches.OnSceneLoaded;
            }

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded on {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType}).");
        }

        private void Start()
        {
            UiVersionBadgePatches.ApplyToAllExisting();
            EnsureDummyCursorTexture();
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            ApplyDisplayAndGcSettings();
            if (!FixMacCursorReset.Value) return;
            if (!hasFocus)
            {
                _cursorLeftViewport = true;
            }
            else
            {
                QueueCursorRestore();
            }
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextEnforceTime)
            {
                _nextEnforceTime = Time.unscaledTime + 2.0f;
                ApplyDisplayAndGcSettings();
            }

            if (ThrottleBackgroundCpu != null && ThrottleBackgroundCpu.Value && !Application.isFocused)
            {
                // Yield CPU cleanly so Unity 2022 Metal + PhysX worker threads do not busy-spin at ~800% CPU when unfocused.
                System.Threading.Thread.Sleep(50);
                return;
            }

            if (FixMacCursorReset.Value)
            {
                CheckMacCursorReentry();
            }
        }

        private void EnsureDummyCursorTexture()
        {
            if (_dummyCursorTex != null) return;
            _dummyCursorTex = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            var clear = new Color32[16];
            _dummyCursorTex.SetPixels32(clear);
            _dummyCursorTex.Apply(false, false);
            _dummyCursorTex.hideFlags = HideFlags.HideAndDontSave;
        }

        private void CheckMacCursorReentry()
        {
            if (!Application.isFocused)
            {
                _cursorLeftViewport = true;
                return;
            }

            Vector3 mp = Input.mousePosition;
            float w = Screen.width;
            float h = Screen.height;
            // Top ~44px is where macOS fullscreen/windowed traffic-light titlebar & menu bar hijack NSCursor.
            float topGuard = Mathf.Clamp(h * 0.045f, 36f, 64f);
            bool outsideOrEdge = mp.x <= 2f || mp.x >= w - 2f || mp.y <= 2f || mp.y >= h - topGuard;
            bool safelyInside = mp.x > 8f && mp.x < w - 8f && mp.y > 8f && mp.y < h - topGuard - 8f;

            if (outsideOrEdge)
            {
                _cursorLeftViewport = true;
            }
            else if (_cursorLeftViewport && safelyInside)
            {
                _cursorLeftViewport = false;
                QueueCursorRestore();
            }
            else if (safelyInside && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)) &&
                     Time.unscaledTime - _lastCursorRefreshTime > 0.75f)
            {
                // Also recover on click inside viewport in case macOS Spaces/notifications reset NSCursor silently.
                QueueCursorRestore();
            }
        }

        private void QueueCursorRestore()
        {
            if (_cursorRefreshQueued) return;
            _cursorRefreshQueued = true;
            _lastCursorRefreshTime = Time.unscaledTime;
            StartCoroutine(RestoreDefaultCursorRoutine());
        }

        private IEnumerator RestoreDefaultCursorRoutine()
        {
            EnsureDummyCursorTexture();
            // Force Unity macOS player's cached NSCursor state to invalidate and re-apply PlayerSettings.defaultCursor.
            Cursor.SetCursor(_dummyCursorTex, Vector2.zero, CursorMode.Auto);
            yield return null;
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            _cursorRefreshQueued = false;
        }

        internal static void ApplyDisplayAndGcSettings()
        {
            if (VSyncMode.Value >= 0 && QualitySettings.vSyncCount != VSyncMode.Value)
            {
                QualitySettings.vSyncCount = VSyncMode.Value;
            }

            bool bgThrottle = ThrottleBackgroundCpu != null && ThrottleBackgroundCpu.Value && !Application.isFocused;
            int target = bgThrottle ? BackgroundFPS.Value : TargetFPS.Value;
            if (target > 0 && Application.targetFrameRate != target)
            {
                Application.targetFrameRate = target;
            }
            else if (target == 0 && Application.targetFrameRate != -1)
            {
                Application.targetFrameRate = -1;
            }

            try
            {
                if (GarbageCollector.isIncremental)
                {
                    ulong ns = (ulong)Mathf.Clamp(GcTimeSliceMs.Value * 1_000_000f, 500_000f, 10_000_000f);
                    if (GarbageCollector.incrementalTimeSliceNanoseconds != ns)
                    {
                        GarbageCollector.incrementalTimeSliceNanoseconds = ns;
                    }
                }
            }
            catch
            {
                // Ignore if incremental GC is unavailable on a given runtime.
            }

            float scale = Mathf.Clamp(RenderScale.Value, 0.5f, 1.0f);
            float desired = (scale < 0.999f && Screen.width >= 2000) ? scale : 1.0f;
            try
            {
                if (Mathf.Abs(ScalableBufferManager.widthScaleFactor - desired) > 0.001f ||
                    Mathf.Abs(ScalableBufferManager.heightScaleFactor - desired) > 0.001f)
                {
                    ScalableBufferManager.ResizeBuffers(desired, desired);
                }

                Camera mainCam = Camera.main;
                if (mainCam != null)
                {
                    bool wantDynamic = desired < 0.999f;
                    if (mainCam.allowDynamicResolution != wantDynamic)
                    {
                        mainCam.allowDynamicResolution = wantDynamic;
                    }
                }
            }
            catch
            {
                // Non-fatal on platforms without scalable buffers.
            }
        }
    }

    internal static class DisplayAndOptionsPatches
    {
        [HarmonyPatch(typeof(Optionshandler), "OnVsyncSettingsChanged")]
        [HarmonyPostfix]
        private static void OnVsyncPostfix()
        {
            Plugin.ApplyDisplayAndGcSettings();
        }

        [HarmonyPatch(typeof(OptionsData), "GetResolutionsWithHighestRefreshRate")]
        [HarmonyPrefix]
        private static bool DeduplicateResolutionsPrefix(OptionsData __instance, ref Resolution[] __result)
        {
            FieldInfo usedField = AccessTools.Field(typeof(OptionsData), "m_usedResolutions");
            if (usedField?.GetValue(__instance) is Resolution[] cached && cached.Length > 0)
            {
                __result = cached;
                return false;
            }

            Resolution[] raw = Screen.resolutions;
            if (raw == null || raw.Length == 0)
            {
                return true;
            }

            var bestBySize = new Dictionary<long, Resolution>();
            var order = new List<long>();
            for (int i = 0; i < raw.Length; i++)
            {
                Resolution r = raw[i];
                long key = ((long)r.width << 32) | (uint)r.height;
                if (!bestBySize.TryGetValue(key, out Resolution existing))
                {
                    bestBySize[key] = r;
                    order.Add(key);
                }
                else if (r.refreshRateRatio.value > existing.refreshRateRatio.value)
                {
                    bestBySize[key] = r;
                }
            }

            var deduped = new Resolution[order.Count];
            for (int i = 0; i < order.Count; i++)
            {
                deduped[i] = bestBySize[order[i]];
            }

            usedField?.SetValue(__instance, deduped);
            __result = deduped;
            return false;
        }
    }

    internal static class AspectRatioAndLetterboxPatches
    {
        private const float TargetAspect = 16f / 9f;
        private static readonly FieldInfo ForceCameraField = AccessTools.Field(typeof(ForceCameraAspectRatio), "m_camera");
        private static readonly FieldInfo ZoomCamerasField = AccessTools.Field(typeof(CameraZoomHandler), "cameras");

        private static GameObject _overlayRoot;
        private static RectTransform _topBar;
        private static RectTransform _bottomBar;
        private static float _lastBarFraction = -1f;

        [HarmonyPatch(typeof(ForceCameraAspectRatio), "UpdateRect")]
        [HarmonyPrefix]
        private static bool UpdateRectPrefix(ForceCameraAspectRatio __instance, float currentAspect, float targetAspect)
        {
            // Keep cameras fullscreen so Unity 2022 Built-in PostProcessLayer never logs
            // "expects to be used on a fullscreen Camera" (120x/sec) or corrupts top/bottom edges on Metal.
            if (ForceCameraField?.GetValue(__instance) is Camera cam && cam != null)
            {
                cam.rect = new Rect(0f, 0f, 1f, 1f);
            }

            float target = targetAspect > 0.1f ? targetAspect : TargetAspect;
            UpdateLetterboxOverlay(currentAspect, target);
            return false;
        }

        [HarmonyPatch(typeof(CameraZoomHandler), "Update")]
        [HarmonyPrefix]
        private static bool CameraZoomUpdatePrefix(CameraZoomHandler __instance)
        {
            float targetSize = 20f;
            if (MapManager.instance != null && MapManager.instance.currentMap != null && MapManager.instance.currentMap.Map != null)
            {
                targetSize = MapManager.instance.currentMap.Map.size;
            }

            float currentAspect = (float)Screen.width / Mathf.Max(1f, (float)Screen.height);
            if (currentAspect < TargetAspect - 0.001f)
            {
                // Preserve exact 16:9 horizontal FOV on taller displays (e.g. 16:10 MacBooks).
                targetSize *= TargetAspect / currentAspect;
            }

            if (ZoomCamerasField?.GetValue(__instance) is Camera[] cameras && cameras != null)
            {
                float t = Time.unscaledDeltaTime * 5f;
                for (int i = 0; i < cameras.Length; i++)
                {
                    if (cameras[i] != null)
                    {
                        cameras[i].orthographicSize = Mathf.Lerp(cameras[i].orthographicSize, targetSize, t);
                    }
                }
            }

            return false;
        }

        private static void UpdateLetterboxOverlay(float currentAspect, float targetAspect)
        {
            float barFraction = currentAspect < targetAspect - 0.001f
                ? Mathf.Clamp((1f - (currentAspect / targetAspect)) * 0.5f, 0f, 0.25f)
                : 0f;

            if (Mathf.Abs(barFraction - _lastBarFraction) < 0.0002f && (_overlayRoot != null || barFraction <= 0f))
            {
                return;
            }
            _lastBarFraction = barFraction;

            if (barFraction <= 0.0005f)
            {
                if (_overlayRoot != null)
                {
                    _overlayRoot.SetActive(false);
                }
                return;
            }

            EnsureOverlay();
            _overlayRoot.SetActive(true);
            _bottomBar.anchorMin = new Vector2(0f, 0f);
            _bottomBar.anchorMax = new Vector2(1f, barFraction);
            _bottomBar.offsetMin = Vector2.zero;
            _bottomBar.offsetMax = Vector2.zero;

            _topBar.anchorMin = new Vector2(0f, 1f - barFraction);
            _topBar.anchorMax = new Vector2(1f, 1f);
            _topBar.offsetMin = Vector2.zero;
            _topBar.offsetMax = Vector2.zero;
        }

        private static void EnsureOverlay()
        {
            if (_overlayRoot != null) return;

            _overlayRoot = new GameObject("RoundsMacFixes_Letterbox");
            _overlayRoot.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(_overlayRoot);

            Canvas canvas = _overlayRoot.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32000;

            _topBar = CreateBar(_overlayRoot.transform, "TopBar");
            _bottomBar = CreateBar(_overlayRoot.transform, "BottomBar");
        }

        private static RectTransform CreateBar(Transform parent, string name)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            Image img = go.AddComponent<Image>();
            img.color = Color.black;
            img.raycastTarget = false;
            return img.rectTransform;
        }
    }

    internal static class SfRendererPatches
    {
        private static readonly FieldInfo LightmapFormatField = AccessTools.Field(typeof(SFRenderer), "lightmapFormat");
        private static readonly FieldInfo LightmapFormatHdrField = AccessTools.Field(typeof(SFRenderer), "lightmapFormatHDR");
        private static readonly HashSet<int> PatchedRenderers = new HashSet<int>();
        private static readonly List<SFLight> TrimmedLights = new List<SFLight>(128);

        [HarmonyPatch(typeof(SFRenderer), "OnPreRender")]
        [HarmonyPrefix]
        private static void OnPreRenderPrefix(SFRenderer __instance)
        {
            int id = __instance.GetInstanceID();
            if (!PatchedRenderers.Contains(id))
            {
                PatchedRenderers.Add(id);

                if (Plugin.FixMetalLightmapFormat.Value)
                {
                    RenderTextureFormat sdrFmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGB32)
                        ? RenderTextureFormat.ARGB32
                        : RenderTextureFormat.BGRA32;
                    RenderTextureFormat hdrFmt = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)
                        ? RenderTextureFormat.ARGBHalf
                        : sdrFmt;
                    LightmapFormatField?.SetValue(__instance, sdrFmt);
                    LightmapFormatHdrField?.SetValue(__instance, hdrFmt);
                }

                float mult = Mathf.Clamp(Plugin.LightmapDownscaleMultiplier.Value, 1.0f, 3.0f);
                if (mult > 1.01f)
                {
                    __instance._lightMapScale = Mathf.Clamp(__instance._lightMapScale * mult, 4f, 32f);
                    __instance._shadowMapScale = Mathf.Clamp(__instance._shadowMapScale * mult, 2f, 24f);
                }
            }

            if (!Plugin.EnableSoftShadows.Value)
            {
                __instance._shadows = false;
            }

            // Cap excessive dynamic lights (e.g., 100+ stacked-card bullets) with zero per-frame allocations.
            TrimmedLights.Clear();
            int cap = Mathf.Clamp(Plugin.MaxDynamicLights.Value, 8, 128);
            if (SFLight._lights != null && SFLight._lights.Count > cap)
            {
                for (int i = cap; i < SFLight._lights.Count; i++)
                {
                    TrimmedLights.Add(SFLight._lights[i]);
                }
                SFLight._lights.RemoveRange(cap, SFLight._lights.Count - cap);
            }
        }

        [HarmonyPatch(typeof(SFRenderer), "OnPreRender")]
        [HarmonyFinalizer]
        private static void OnPreRenderFinalizer()
        {
            if (TrimmedLights.Count > 0 && SFLight._lights != null)
            {
                SFLight._lights.AddRange(TrimmedLights);
                TrimmedLights.Clear();
            }
        }
    }

    internal static class ParticleOptimizationPatches
    {
        private static readonly FieldInfo SpawnsThisFrameField = AccessTools.Field(typeof(DynamicParticles), "spawnsThisFrame");
        private static readonly MaterialPropertyBlock SharedPropBlock = new MaterialPropertyBlock();
        private static readonly int ColorPropId = Shader.PropertyToID("_Color");

        private static readonly FieldInfo LastEmissionTimeField = AccessTools.Field(typeof(GeneralParticleSystem), "lastEmissionTime");
        private static readonly FieldInfo EmissionCurveLenField = AccessTools.Field(typeof(GeneralParticleSystem), "emissionOverTimeAnimationCurveLength");
        private static readonly MethodInfo DoParticleLifeMethod = AccessTools.Method(typeof(GeneralParticleSystem), "DoPlarticleLife");

        [HarmonyPatch(typeof(DynamicParticles), "PlayBulletHit")]
        [HarmonyPrefix]
        private static bool PlayBulletHitPrefix(
            DynamicParticles __instance,
            float damage,
            Transform spawnerTransform,
            HitInfo hit,
            Color projectielColor)
        {
            if (!Plugin.FixBulletMaterialLeak.Value) return true;

            int spawns = SpawnsThisFrameField != null ? (int)SpawnsThisFrameField.GetValue(__instance) : 0;
            int maxSpawns = Mathf.Clamp(Plugin.MaxBulletHitSpawnsPerFrame.Value, 1, 12);
            if (spawns >= maxSpawns)
            {
                return false;
            }
            SpawnsThisFrameField?.SetValue(__instance, spawns + 1);

            if (__instance.bulletHit == null || __instance.bulletHit.Length == 0)
            {
                return false;
            }

            int idx = 0;
            for (int i = 1; i < __instance.bulletHit.Length && !(__instance.bulletHit[i].dmg > damage); i++)
            {
                idx = i;
            }

            PoolableWrapper[] spawned = ObjectsToSpawn.SpawnObject(
                __instance.transform,
                hit,
                __instance.bulletHit[idx].objectsToSpawn,
                null,
                null);

            if (spawned == null || projectielColor == Color.black)
            {
                return false;
            }

            for (int j = 0; j < spawned.Length; j++)
            {
                if (spawned[j] == null || spawned[j].Instance == null) continue;
                Transform root = spawned[j].Instance.transform;
                for (int k = 0; k < root.childCount; k++)
                {
                    ChangeColor cc = root.GetChild(k).GetComponentInChildren<ChangeColor>();
                    if (cc == null) continue;
                    ParticleSystemRenderer psr = cc.GetComponent<ParticleSystemRenderer>();
                    if (psr == null) continue;

                    // MaterialPropertyBlock avoids cloning Material on every hit!
                    psr.GetPropertyBlock(SharedPropBlock);
                    SharedPropBlock.SetColor(ColorPropId, projectielColor);
                    psr.SetPropertyBlock(SharedPropBlock);
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(GeneralParticleSystem), "CheckIfShouldEmit")]
        [HarmonyPrefix]
        private static bool CheckIfShouldEmitPrefix(GeneralParticleSystem __instance, float currentAnimationTime)
        {
            if (!Plugin.FixSlowMoParticleStorm.Value) return true;

            float rate = __instance.rate * Mathf.Clamp(Plugin.ParticleRateMultiplier.Value, 0.1f, 1.0f);
            float simSpeed = __instance.simulationSpeed * __instance.simulationSpeedMultiplier;
            float curveLen = EmissionCurveLenField != null ? (float)EmissionCurveLenField.GetValue(__instance) : 0f;
            float curveEval = __instance.emissionMultiplierOverTime != null
                ? __instance.emissionMultiplierOverTime.Evaluate(currentAnimationTime * curveLen)
                : 1f;

            float denom = rate * simSpeed * curveEval;
            if (denom <= 0.0001f)
            {
                return false;
            }

            float interval = 1f / denom;
            float now = __instance.useTimeScale ? Time.time : Time.unscaledTime;
            float last = LastEmissionTimeField != null ? (float)LastEmissionTimeField.GetValue(__instance) : 0f;

            if (last > now + 1f)
            {
                last = 0f;
            }

            if (now >= last + interval)
            {
                if (DoParticleLifeMethod != null && DoParticleLifeMethod.Invoke(__instance, new object[] { currentAnimationTime }) is IEnumerator routine)
                {
                    __instance.StartCoroutine(routine);
                }
                LastEmissionTimeField?.SetValue(__instance, now);
            }

            return false;
        }
    }

    internal static class ArtHandlerPatches
    {
        private static readonly FieldInfo BackgroundField = AccessTools.Field(typeof(ArtHandler), "m_background");

        [HarmonyPatch(typeof(ArtHandler), "ApplyArt")]
        [HarmonyPostfix]
        private static void ApplyArtPostfix(ArtHandler __instance)
        {
            if (Plugin.DisableBackgroundArt.Value && BackgroundField?.GetValue(__instance) is GameObject bg)
            {
                bg.SetActive(false);
            }

            if (Plugin.ReducePostProcessing.Value && __instance.volume != null && __instance.volume.profile != null)
            {
                OptimizeProfile(__instance.volume.profile);
            }
        }

        [HarmonyPatch(typeof(ArtHandler), "ApplyPost")]
        [HarmonyPostfix]
        private static void ApplyPostPostfix(ArtHandler __instance, PostProcessProfile profileToSet)
        {
            if (Plugin.ReducePostProcessing.Value && profileToSet != null)
            {
                OptimizeProfile(profileToSet);
            }
        }

        private static void OptimizeProfile(PostProcessProfile profile)
        {
            if (profile.TryGetSettings(out ChromaticAberration ca))
            {
                ca.active = false;
            }
            if (profile.TryGetSettings(out MotionBlur mb))
            {
                mb.active = false;
            }
            if (profile.TryGetSettings(out AmbientOcclusion ao))
            {
                ao.active = false;
            }
            if (profile.TryGetSettings(out Bloom bloom))
            {
                bloom.fastMode.Override(true);
            }
        }
    }

    internal static class MapManagerPatches
    {
        private static readonly MethodInfo OnLevelFinishedMethod = AccessTools.Method(typeof(MapManager), "OnLevelFinishedLoading");
        private static readonly ConditionalWeakTable<MapManager, UnityEngine.Events.UnityAction<Scene, LoadSceneMode>> Handlers =
            new ConditionalWeakTable<MapManager, UnityEngine.Events.UnityAction<Scene, LoadSceneMode>>();

        [HarmonyPatch(typeof(MapManager), "RPCA_LoadLevel")]
        [HarmonyPrefix]
        private static bool RpcaLoadLevelPrefix(MapManager __instance, string sceneName)
        {
            if (!Plugin.FixMapLoadRace.Value) return true;

            if (OnLevelFinishedMethod != null)
            {
                if (!Handlers.TryGetValue(__instance, out var handler))
                {
                    handler = (UnityEngine.Events.UnityAction<Scene, LoadSceneMode>)Delegate.CreateDelegate(
                        typeof(UnityEngine.Events.UnityAction<Scene, LoadSceneMode>),
                        __instance,
                        OnLevelFinishedMethod);
                    Handlers.Add(__instance, handler);
                }

                // Subscribe BEFORE LoadScene (deduplicated) so synchronous/fast loads never miss the callback.
                SceneManager.sceneLoaded -= handler;
                SceneManager.sceneLoaded += handler;
            }

            SceneManager.LoadScene(sceneName, LoadSceneMode.Additive);
            return false;
        }

        [HarmonyPatch(typeof(MapManager), "WaitForMapToBeLoaded")]
        [HarmonyPrefix]
        private static bool WaitForMapToBeLoadedPrefix(MapManager __instance, int mapID, ref IEnumerator __result)
        {
            if (!Plugin.FixMapLoadRace.Value) return true;
            __result = GuardedWaitForMap(__instance, mapID);
            return false;
        }

        private static IEnumerator GuardedWaitForMap(MapManager mgr, int mapID)
        {
            float elapsed = 0f;
            float timeout = Mathf.Clamp(Plugin.MapLoadTimeoutSeconds.Value, 2f, 20f);

            while (mgr.currentLevelID != mapID)
            {
                elapsed += Time.unscaledDeltaTime;
                if (elapsed >= timeout)
                {
                    Plugin.Log.LogWarning(
                        $"MapManager.WaitForMapToBeLoaded timed out after {timeout:0.0}s waiting for mapID={mapID} (current={mgr.currentLevelID}); recovering cleanly.");
                    break;
                }
                yield return null;
            }

            if (mgr.currentMap != null && MapTransition.instance != null)
            {
                MapTransition.instance.Enter(mgr.currentMap.Map);
            }
            if (MapTransition.instance != null)
            {
                MapTransition.instance.ClearObjects();
            }
            if (PlayerManager.instance != null)
            {
                PlayerManager.instance.RPCA_MovePlayers();
            }
        }
    }

    internal static class MetalShaderFallbackPatches
    {
        private static Shader _uiDefault;
        private static Shader _spritesDefault;
        private static Shader _tmpDistanceField;
        private static Shader _standardShader;

        private static void EnsureBuiltInShaders()
        {
            if (_uiDefault == null) _uiDefault = Shader.Find("UI/Default");
            if (_spritesDefault == null) _spritesDefault = Shader.Find("Sprites/Default");
            if (_tmpDistanceField == null) _tmpDistanceField = Shader.Find("TextMeshPro/Distance Field");
            if (_standardShader == null) _standardShader = Shader.Find("Standard");
        }

        internal static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!Plugin.EnableModShaderFallback.Value) return;
            EnsureBuiltInShaders();

            GameObject[] roots = scene.GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                FixGameObjectShaders(roots[i]);
            }
        }

        [HarmonyPatch(typeof(AssetBundle), nameof(AssetBundle.LoadAsset), new[] { typeof(string), typeof(Type) })]
        [HarmonyPostfix]
        private static void AssetBundleLoadAssetPostfix(UnityEngine.Object __result)
        {
            FixLoadedObject(__result);
        }

        [HarmonyPatch(typeof(AssetBundle), nameof(AssetBundle.LoadAllAssets), new[] { typeof(Type) })]
        [HarmonyPostfix]
        private static void AssetBundleLoadAllAssetsPostfix(UnityEngine.Object[] __result)
        {
            if (__result == null) return;
            for (int i = 0; i < __result.Length; i++)
            {
                FixLoadedObject(__result[i]);
            }
        }

        [HarmonyPatch(typeof(AssetBundle), nameof(AssetBundle.LoadAssetWithSubAssets), new[] { typeof(string), typeof(Type) })]
        [HarmonyPostfix]
        private static void AssetBundleLoadSubAssetsPostfix(UnityEngine.Object[] __result)
        {
            if (__result == null) return;
            for (int i = 0; i < __result.Length; i++)
            {
                FixLoadedObject(__result[i]);
            }
        }

        private static void FixLoadedObject(UnityEngine.Object obj)
        {
            if (!Plugin.EnableModShaderFallback.Value || obj == null) return;
            EnsureBuiltInShaders();

            if (obj is GameObject go)
            {
                FixGameObjectShaders(go);
            }
            else if (obj is Material mat)
            {
                FixMaterial(mat, isUi: false, isTmp: false);
            }
        }

        private static void FixGameObjectShaders(GameObject root)
        {
            if (root == null) return;

            Graphic[] graphics = root.GetComponentsInChildren<Graphic>(true);
            for (int i = 0; i < graphics.Length; i++)
            {
                Graphic g = graphics[i];
                if (g == null) continue;
                if (g is TMP_Text tmp)
                {
                    if (tmp.fontSharedMaterial != null) FixMaterial(tmp.fontSharedMaterial, isUi: false, isTmp: true);
                    if (tmp.font != null && tmp.font.material != null) FixMaterial(tmp.font.material, isUi: false, isTmp: true);
                    if (tmp.materialForRendering != null) FixMaterial(tmp.materialForRendering, isUi: false, isTmp: true);
                }
                else if (g.material != null)
                {
                    FixMaterial(g.material, isUi: true, isTmp: false);
                }
            }

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                bool isTmp = r.GetComponent<TMP_Text>() != null;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int j = 0; j < mats.Length; j++)
                {
                    if (mats[j] != null)
                    {
                        FixMaterial(mats[j], isUi: false, isTmp: isTmp);
                    }
                }
            }
        }

        private static void FixMaterial(Material mat, bool isUi, bool isTmp)
        {
            Shader s = mat.shader;
            if (s != null && s.isSupported && s.name != "Hidden/InternalErrorShader")
            {
                return;
            }

            string origName = s != null ? s.name : "";
            Shader replacement = null;

            if (!string.IsNullOrEmpty(origName) && origName != "Hidden/InternalErrorShader")
            {
                Shader found = Shader.Find(origName);
                if (found != null && found.isSupported)
                {
                    replacement = found;
                }
            }

            if (replacement == null)
            {
                if (isTmp || origName.IndexOf("TextMeshPro", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    replacement = _tmpDistanceField ?? _uiDefault;
                }
                else if (isUi || origName.IndexOf("UI/", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    replacement = _uiDefault;
                }
                else if (origName.IndexOf("Sprite", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    replacement = _spritesDefault ?? _uiDefault;
                }
                else
                {
                    replacement = _spritesDefault ?? _standardShader;
                }
            }

            if (replacement != null && replacement.isSupported)
            {
                mat.shader = replacement;
                Plugin.Log.LogInfo($"[MetalShaderFallback] Rebound unsupported shader '{origName}' -> '{replacement.name}' on material '{mat.name}'.");
            }
        }
    }

    internal static class UiVersionBadgePatches
    {
        private static readonly FieldInfo TextField = AccessTools.Field(typeof(UIVersion), "m_text");
        private const string TagMarker = "Mac Fixes";

        internal static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyToAllExisting();
        }

        internal static void ApplyToAllExisting()
        {
            UIVersion[] versions = UnityEngine.Object.FindObjectsOfType<UIVersion>(true);
            for (int i = 0; i < versions.Length; i++)
            {
                Apply(versions[i]);
            }
        }

        [HarmonyPatch(typeof(UIVersion), "Awake")]
        [HarmonyPostfix]
        private static void AwakePostfix(UIVersion __instance)
        {
            Apply(__instance);
        }

        private static void Apply(UIVersion version)
        {
            if (version == null) return;
            var tmp = (TextField?.GetValue(version) as TextMeshProUGUI) ?? version.GetComponent<TextMeshProUGUI>();
            if (tmp == null || string.IsNullOrEmpty(tmp.text) || tmp.text.Contains(TagMarker)) return;

            tmp.richText = true;
            tmp.alignment = TextAlignmentOptions.BottomRight;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            string fpsTag = Plugin.TargetFPS.Value > 0 ? $"{Plugin.TargetFPS.Value} FPS" : "Uncapped";
            tmp.text = $"<color=#7FD8A8>{TagMarker} ({fpsTag})</color>  •  " + tmp.text;
            Plugin.Log?.LogInfo($"Applied main-menu badge: {tmp.text}");
        }
    }
}
