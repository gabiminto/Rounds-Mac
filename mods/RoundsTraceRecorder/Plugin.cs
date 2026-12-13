using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RoundsTraceRecorder
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.rounds.tracerecorder";
        public const string PluginName = "ROUNDS Trace Recorder";
        public const string PluginVersion = "1.0.0";

        // True 1:1 ROUNDS world units (71.12 x 40.0, Y-down) matching calibrated layer2-arena
        public const float ArenaHalfW = 35.56f;
        public const float ArenaHalfH = 20.0f;

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        internal static ConfigEntry<bool> AutoRecord;
        internal static ConfigEntry<int> MaxDiskUsageMB;
        internal static ConfigEntry<bool> ShowRecBadge;

        // Zero-boxing Harmony field accessors for private ROUNDS internals
        private static AccessTools.FieldRef<PlayerVelocity, Vector2> _velRef;
        private static AccessTools.FieldRef<Gun, GunAmmo> _gunAmmoRef;
        private static AccessTools.FieldRef<GunAmmo, int> _currentAmmoRef;
        private static AccessTools.FieldRef<ProjectileHit, MoveTransform> _projMoveRef;

        private Harmony _harmony;
        private TraceBuffer _buffer;
        private TraceWriter _writer;
        private bool _isRecording;
        private int _tick;

        // Fixed-size active projectile tracker (zero FindObjectsOfType, zero per-frame alloc)
        private readonly ProjectileHit[] _activeProjectiles = new ProjectileHit[64];
        private int _activeProjCount;

        // Cached per-round metadata (updated only when map or card count changes -> 0 alloc in steady state)
        private string _cachedMapName = "Unknown";
        private UnityEngine.Object _cachedMapObj;
        private string[] _cachedP0Cards = Array.Empty<string>();
        private string[] _cachedP1Cards = Array.Empty<string>();
        private int _cachedP0CardCount = -1;
        private int _cachedP1CardCount = -1;

        // Cached IMGUI badge resources (zero per-frame alloc)
        private GUIStyle _badgeStyle;
        private Texture2D _badgeBgTex;
        private static readonly GUIContent RecBadgeContent = new GUIContent("● REC");

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            gameObject.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);

            AutoRecord = Config.Bind(
                "Recording",
                "AutoRecord",
                false,
                "Automatically start 60 Hz Golden Trace recording when ROUNDS launches (otherwise press F9 to toggle).");

            MaxDiskUsageMB = Config.Bind(
                "Recording",
                "MaxDiskUsageMB",
                50,
                new ConfigDescription(
                    "Maximum disk space (MB) for saved trace JSONL files before auto-pruning oldest files.",
                    new AcceptableValueRange<int>(5, 500)));

            ShowRecBadge = Config.Bind(
                "UI",
                "ShowRecBadge",
                true,
                "Show a tiny unobtrusive REC badge in the corner while actively recording.");

            InitFieldAccessors();

            string tracesDir = Path.Combine(Paths.ConfigPath, "RoundsTraceRecorder", "traces");
            long maxBytes = (long)Mathf.Clamp(MaxDiskUsageMB.Value, 5, 500) * 1024L * 1024L;

            _buffer = new TraceBuffer(TraceBuffer.DefaultCapacity, prewarmBuffers: 2);
            _writer = new TraceWriter(
                tracesDir,
                _buffer,
                maxBytes,
                msg => Log.LogInfo(msg),
                msg => Log.LogError(msg));

            _isRecording = AutoRecord.Value;

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(TraceRecorderPatches));

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. Recording={(_isRecording ? "ON" : "OFF")} (press F9 to toggle). Traces -> {tracesDir}");
        }

        private static void InitFieldAccessors()
        {
            try { _velRef = AccessTools.FieldRefAccess<PlayerVelocity, Vector2>("velocity"); }
            catch { _velRef = null; }

            try { _gunAmmoRef = AccessTools.FieldRefAccess<Gun, GunAmmo>("gunAmmo"); }
            catch { _gunAmmoRef = null; }

            try { _currentAmmoRef = AccessTools.FieldRefAccess<GunAmmo, int>("currentAmmo"); }
            catch { _currentAmmoRef = null; }

            try { _projMoveRef = AccessTools.FieldRefAccess<ProjectileHit, MoveTransform>("move"); }
            catch { _projMoveRef = null; }
        }

        private void OnDestroy()
        {
            FlushCurrentRound();
            _harmony?.UnpatchSelf();
            _writer?.Dispose();
            if (_badgeBgTex != null)
            {
                UnityEngine.Object.Destroy(_badgeBgTex);
                _badgeBgTex = null;
            }
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F9))
            {
                _isRecording = !_isRecording;
                if (_isRecording)
                {
                    _tick = 0;
                    InvalidateMetadataCache();
                    Log.LogInfo("Golden Trace recording ENABLED (F9).");
                }
                else
                {
                    FlushCurrentRound();
                    Log.LogInfo("Golden Trace recording DISABLED (F9). Flushed pending frames asynchronously.");
                }
            }
        }

        private void FixedUpdate()
        {
            if (!_isRecording)
                return;

            CaptureCurrentFrame();
        }

        internal void RegisterProjectile(ProjectileHit proj)
        {
            if (proj == null) return;
            if (_activeProjCount < _activeProjectiles.Length)
            {
                _activeProjectiles[_activeProjCount++] = proj;
                return;
            }

            // Compact inactive slots if full, then append
            CompactProjectiles();
            if (_activeProjCount < _activeProjectiles.Length)
            {
                _activeProjectiles[_activeProjCount++] = proj;
            }
        }

        internal void OnRoundEnded()
        {
            if (_buffer != null && _buffer.Count > 0)
            {
                FlushCurrentRound();
            }
            _tick = 0;
            InvalidateMetadataCache();
        }

        internal void OnGameStarted()
        {
            if (_buffer != null && _buffer.Count > 0)
            {
                FlushCurrentRound();
            }
            _tick = 0;
            _activeProjCount = 0;
            InvalidateMetadataCache();
        }

        private void FlushCurrentRound()
        {
            if (_buffer == null || _writer == null || _buffer.Count == 0)
                return;

            TraceBatch batch = _buffer.DetachBatch(_cachedMapName, _cachedP0Cards, _cachedP1Cards);
            if (batch != null)
            {
                _writer.Enqueue(batch);
            }
            _tick = 0;
        }

        private void InvalidateMetadataCache()
        {
            _cachedMapObj = null;
            _cachedP0CardCount = -1;
            _cachedP1CardCount = -1;
        }

        private void CaptureCurrentFrame()
        {
            PlayerManager pm = PlayerManager.instance;
            if (pm == null || pm.players == null || pm.players.Count < 2)
                return;

            Player p0 = pm.players[0];
            Player p1 = pm.players[1];
            if (p0 == null || p1 == null || p0.data == null || p1.data == null)
                return;

            // Only record active combat frames when both players are spawned in-game
            if (!p0.gameObject.activeInHierarchy || !p1.gameObject.activeInHierarchy)
                return;

            RefreshMetadataIfChanged(p0.data, p1.data);

            ref TraceFrame frame = ref _buffer.BeginCaptureSlot();
            frame.Tick = _tick++;

            FillPlayerSample(p0, p0.data, out frame.P0);
            FillPlayerSample(p1, p1.data, out frame.P1);
            FillBullets(ref frame, p0, p1);
        }

        private void RefreshMetadataIfChanged(CharacterData d0, CharacterData d1)
        {
            MapManager mm = MapManager.instance;
            if (mm != null && mm.currentMap != null && mm.currentMap.Map != null)
            {
                UnityEngine.Object mapObj = mm.currentMap.Map;
                if (!ReferenceEquals(mapObj, _cachedMapObj))
                {
                    _cachedMapObj = mapObj;
                    string sceneName = mm.currentMap.Scene.IsValid() ? mm.currentMap.Scene.name : null;
                    string raw = !string.IsNullOrEmpty(sceneName) ? sceneName : (mapObj.name ?? "Unknown");
                    if (raw.EndsWith("(Clone)", StringComparison.Ordinal))
                        raw = raw.Substring(0, raw.Length - 7).Trim();
                    _cachedMapName = string.IsNullOrEmpty(raw) ? "Unknown" : raw;
                }
            }

            List<CardInfo> c0 = d0.currentCards;
            int n0 = c0 != null ? c0.Count : 0;
            if (n0 != _cachedP0CardCount)
            {
                _cachedP0CardCount = n0;
                _cachedP0Cards = SnapshotCardNames(c0);
            }

            List<CardInfo> c1 = d1.currentCards;
            int n1 = c1 != null ? c1.Count : 0;
            if (n1 != _cachedP1CardCount)
            {
                _cachedP1CardCount = n1;
                _cachedP1Cards = SnapshotCardNames(c1);
            }
        }

        private static string[] SnapshotCardNames(List<CardInfo> cards)
        {
            if (cards == null || cards.Count == 0)
                return Array.Empty<string>();

            var names = new string[cards.Count];
            for (int i = 0; i < cards.Count; i++)
            {
                CardInfo c = cards[i];
                if (c == null)
                {
                    names[i] = "";
                }
                else
                {
                    names[i] = !string.IsNullOrEmpty(c.CardName) ? c.CardName : (c.name ?? "");
                }
            }
            return names;
        }

        private static void FillPlayerSample(Player player, CharacterData data, out PlayerSample sample)
        {
            Vector3 pos = player.transform.position;
            sample.X = pos.x + ArenaHalfW;
            sample.Y = ArenaHalfH - pos.y;

            Vector2 vel = Vector2.zero;
            if (data.playerVel != null && _velRef != null)
            {
                vel = _velRef(data.playerVel);
            }
            sample.Vx = vel.x;
            sample.Vy = -vel.y;

            sample.Hp = data.health;
            sample.MaxHp = data.MaxHealth;

            Gun gun = data.weaponHandler != null ? data.weaponHandler.gun : null;
            int ammo = 0;
            bool reloading = false;
            if (gun != null)
            {
                reloading = gun.isReloading;
                if (_gunAmmoRef != null && _currentAmmoRef != null)
                {
                    GunAmmo ga = _gunAmmoRef(gun);
                    if (ga != null)
                        ammo = _currentAmmoRef(ga);
                }
                else
                {
                    ammo = gun.ammo;
                }
            }
            sample.Ammo = ammo;
            sample.Reloading = reloading;

            Block blk = data.block;
            if (blk != null)
            {
                float totalCd = Mathf.Max(0.5f, blk.cooldown * blk.cdMultiplier + blk.cdAdd);
                sample.BlockCd = blk.IsOnCD() ? Mathf.Max(0f, totalCd - blk.counter) : 0f;
                sample.Blocking = blk.IsBlocking();
            }
            else
            {
                sample.BlockCd = 0f;
                sample.Blocking = false;
            }

            GeneralInput inp = data.input;
            if (inp != null)
            {
                sample.Input.MoveX = inp.direction.x;
                sample.Input.Jump = inp.jumpIsPressed;
                Vector2 aim = inp.aimDirection;
                if (aim.sqrMagnitude > 1e-6f)
                    aim.Normalize();
                sample.Input.AimX = aim.x;
                sample.Input.AimY = -aim.y;
                sample.Input.Shoot = inp.shootIsPressed;
                sample.Input.Block = inp.shieldWasPressed || (blk != null && blk.sinceBlock < 0.018f);
            }
            else
            {
                sample.Input = default;
            }
        }

        private void FillBullets(ref TraceFrame frame, Player p0, Player p1)
        {
            int written = 0;
            int i = 0;
            while (i < _activeProjCount)
            {
                ProjectileHit proj = _activeProjectiles[i];
                if (proj == null || !proj.gameObject.activeInHierarchy)
                {
                    _activeProjectiles[i] = _activeProjectiles[--_activeProjCount];
                    _activeProjectiles[_activeProjCount] = null;
                    continue;
                }

                if (written < TraceFrame.MaxBullets)
                {
                    Vector3 bPos = proj.transform.position;
                    Vector2 bVel = Vector2.zero;
                    if (_projMoveRef != null)
                    {
                        MoveTransform mv = _projMoveRef(proj);
                        if (mv != null)
                            bVel = mv.velocity;
                    }

                    int owner = -1;
                    if (proj.ownPlayer == p0) owner = 0;
                    else if (proj.ownPlayer == p1) owner = 1;

                    BulletSample bs;
                    bs.X = bPos.x + ArenaHalfW;
                    bs.Y = ArenaHalfH - bPos.y;
                    bs.Vx = bVel.x;
                    bs.Vy = -bVel.y;
                    bs.Dmg = proj.damage;
                    bs.Size = Mathf.Max(0.01f, proj.transform.localScale.x);
                    bs.Owner = owner;

                    frame.SetBullet(written++, in bs);
                }

                i++;
            }

            frame.BulletCount = written;
        }

        private void CompactProjectiles()
        {
            int i = 0;
            while (i < _activeProjCount)
            {
                ProjectileHit proj = _activeProjectiles[i];
                if (proj == null || !proj.gameObject.activeInHierarchy)
                {
                    _activeProjectiles[i] = _activeProjectiles[--_activeProjCount];
                    _activeProjectiles[_activeProjCount] = null;
                    continue;
                }
                i++;
            }
        }

        private void OnGUI()
        {
            if (!_isRecording || !ShowRecBadge.Value)
                return;

            if (_badgeStyle == null)
            {
                _badgeBgTex = new Texture2D(1, 1);
                _badgeBgTex.SetPixel(0, 0, new Color(0.09f, 0.04f, 0.04f, 0.80f));
                _badgeBgTex.Apply();

                _badgeStyle = new GUIStyle(GUI.skin.box)
                {
                    fontSize = 11,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter,
                    padding = new RectOffset(6, 6, 2, 2)
                };
                _badgeStyle.normal.textColor = new Color(0.98f, 0.32f, 0.28f, 1f);
                _badgeStyle.normal.background = _badgeBgTex;
            }

            GUI.Box(new Rect(Screen.width - 68f, 10f, 58f, 22f), RecBadgeContent, _badgeStyle);
        }
    }

    internal static class TraceRecorderPatches
    {
        [HarmonyPatch(typeof(ProjectileHit), "Start")]
        [HarmonyPostfix]
        private static void ProjectileHit_Start_Postfix(ProjectileHit __instance)
        {
            Plugin.Instance?.RegisterProjectile(__instance);
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "PointOver")]
        [HarmonyPostfix]
        private static void GM_ArmsRace_PointOver_Postfix()
        {
            Plugin.Instance?.OnRoundEnded();
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "StartGame")]
        [HarmonyPostfix]
        private static void GM_ArmsRace_StartGame_Postfix()
        {
            Plugin.Instance?.OnGameStarted();
        }
    }
}
