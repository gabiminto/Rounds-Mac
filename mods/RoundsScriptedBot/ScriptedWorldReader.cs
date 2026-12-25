using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RoundsScriptedBot
{
    /// <summary>
    /// Visible card / build flags for both self and opponent, matching Phase 3 ScriptedOppBuildFlags.
    /// </summary>
    internal struct BuildFlags
    {
        public bool HasRemote;
        public bool HasGrow;
        public bool HasEmpower;
        public bool HasTeleport;
        public bool HasRadiance;
        public bool HasAbyssal;
        public bool HasPristine;
        public bool HasOffensiveBlock;
        public bool HasSawOrCharge;
        public bool HasEcho;
        public bool HasHealingField;
        public bool HasBounce;
        public bool HasDrill;
        public bool HasHoming;
        public bool HasAnyDot;
        public bool HasBuckshot;
        public bool HasShortRange;
        public bool HasReloadSynergy;
        public bool HasTankOrHuge;
        public bool HasQuickShot;
    }

    internal struct BulletSnapshot
    {
        public Vector2 PosSim;
        public Vector2 VelSim;
        public float Damage;
        public float DistanceTravelled;
        public bool IsGuided;
    }

    internal struct HazardSnapshot
    {
        public Vector2 PosSim;
        public float Radius;
        public bool IsKillBox;
    }

    internal struct DynBlockSnapshot
    {
        public Vector2 PosSim;
        public Vector2 VelSim;
        public float HalfWidth;
        public float HalfHeight;
    }

    /// <summary>
    /// Reaction-delayed snapshot captured at 60 Hz for human perception parity.
    /// Everything in this class is visible on screen to a human player.
    /// </summary>
    internal sealed class ScriptedSnapshot
    {
        public const int MAX_BULLETS = 16;
        public const int MAX_HAZARDS = 12;
        public const int MAX_DYN_BLOCKS = 12;

        public Vector2 SelfPosSim;
        public Vector2 SelfVelSim;
        public float SelfHpFrac;
        public float SelfAmmoFrac;
        public bool SelfReloading;
        public bool SelfGrounded;
        public int SelfJumpsLeft;
        public float SelfBlockCdRem;
        public bool SelfBlocking;
        public bool SelfEmpowered;
        public float SelfAbyssalCharge;
        public bool SelfPristine;
        public float SelfBulletSpeed;
        public float SelfBulletGravity;
        public BuildFlags SelfBuild;

        public Vector2 OppPosSim;
        public Vector2 OppVelSim;
        public float OppHpFrac;
        public float OppAmmoFrac;
        public bool OppReloading;
        public float OppBlockCdRem;
        public bool OppBlocking;
        public bool OppEmpowered;
        public float OppAbyssalCharge;
        public bool OppPristine;
        public BuildFlags OppBuild;

        public bool HasLineOfSight;
        public float DistLeftWall;
        public float DistRightWall;
        public float DistUpWall;
        public float DistDownWall;
        public float PitDropCenter;
        public float PitDropLeft;
        public float PitDropRight;

        // 9-column safe-ground, border & ledge awareness (SIM Y-down units)
        public bool HasFloorUnder;
        public float FloorDropUnder;
        public bool HasSafeGround;
        public float NearestSafeGroundXSim;
        public float SafeGroundLeftDist;
        public float SafeGroundRightDist;
        public float DistBottomBorder;
        public float DistTopBorder;
        public float ForwardLedgeDrop;
        public bool HasLandingAcrossGap;
        public float LedgeDropLeft;
        public float LedgeDropRight;
        public bool HasLandingAcrossLeft;
        public bool HasLandingAcrossRight;

        // Upper-platform & wall-crest clearance probes for purposeful platforming
        public bool OpenUpLeft;
        public bool OpenUpRight;
        public float UpLeftClearance;
        public float UpRightClearance;
        public bool CanCrestLeftWall;
        public bool CanCrestRightWall;

        public bool HasOwnRemote;
        public Vector2 OwnRemotePosSim;
        public float OwnRemoteDist;

        public readonly BulletSnapshot[] EnemyBullets = new BulletSnapshot[MAX_BULLETS];
        public int EnemyBulletCount;

        public readonly HazardSnapshot[] Hazards = new HazardSnapshot[MAX_HAZARDS];
        public int HazardCount;

        public readonly DynBlockSnapshot[] DynBlocks = new DynBlockSnapshot[MAX_DYN_BLOCKS];
        public int DynBlockCount;

        public void GetLedgeLookahead(float moveDirX, out float ledgeDrop, out bool hasLandingAcross)
        {
            if (moveDirX >= 0f)
            {
                ledgeDrop = LedgeDropRight;
                hasLandingAcross = HasLandingAcrossRight;
            }
            else
            {
                ledgeDrop = LedgeDropLeft;
                hasLandingAcross = HasLandingAcrossLeft;
            }
        }
    }

    /// <summary>
    /// Reads live Unity ROUNDS state at 60 Hz into a 32-slot reaction-delay ring buffer.
    /// Zero cheats: enemy bullets require minimum travel cue (~0.08s) before tracking.
    /// </summary>
    internal sealed class ScriptedWorldReader
    {
        public const int RING_SIZE = 32;
        public const float ARENA_W = 71.12f;
        public const float ARENA_H = 40.0f;
        public const float RAYCAST_MAX = 24.0f;
        public const float GROUND_SCAN_MAX = 32.0f;
        public const float SAFE_SIDE_MARGIN = 6.0f;
        public const float SAFE_BOTTOM_MARGIN = 6.5f;

        private static readonly float[] GroundScanOffsets = { -16f, -12f, -8f, -4f, 0f, 4f, 8f, 12f, 16f };
        private static readonly float[] ArenaRescueFracs = { 0.14f, 0.30f, 0.50f, 0.70f, 0.86f };
        private static readonly RaycastHit2D[] _rayHits = new RaycastHit2D[16];

        private struct CachedHazard
        {
            public GameObject Go;
            public Transform Tr;
            public Collider2D Col;
            public bool IsKill;
        }

        private struct CachedDynBlock
        {
            public GameObject Go;
            public Transform Tr;
            public Collider2D Col;
            public Rigidbody2D Rb;
        }

        private readonly ScriptedSnapshot[] _ring = new ScriptedSnapshot[RING_SIZE];
        private readonly float[] _bulletDistSqScratch = new float[ScriptedSnapshot.MAX_BULLETS];
        private int _writeTick;
        private bool _primed;

        // Cached map geometry per map load
        private UnityEngine.Object _cachedMapObj;
        private readonly List<CachedHazard> _cachedHazards = new List<CachedHazard>(16);
        private readonly HashSet<Collider2D> _cachedHazardColliders = new HashSet<Collider2D>();
        private readonly List<CachedDynBlock> _cachedDynBlocks = new List<CachedDynBlock>(24);
        private readonly Dictionary<Collider2D, Rigidbody2D> _cachedDynColliderBodies = new Dictionary<Collider2D, Rigidbody2D>();
        private readonly HashSet<Collider2D> _cachedLooseCrateColliders = new HashSet<Collider2D>();

        // Cached card flags to avoid per-tick string allocations at 60 Hz
        private CharacterData _cachedBotData;
        private int _cachedBotCardCount = -1;
        private BuildFlags _cachedBotCardFlags;
        private CharacterData _cachedOppData;
        private int _cachedOppCardCount = -1;
        private BuildFlags _cachedOppCardFlags;

        // Throttled projectile scan (~30 Hz)
        private ProjectileHit[] _cachedProjectiles = Array.Empty<ProjectileHit>();
        private float _lastProjScanTime = -10f;

        public float ArenaWidth { get; private set; } = ARENA_W;
        public float ArenaHeight { get; private set; } = ARENA_H;
        public float ArenaMinX { get; private set; } = -ARENA_W * 0.5f;
        public float ArenaMaxY { get; private set; } = ARENA_H * 0.5f;
        public int WallLayerMask { get; private set; } = ~(1 << 2);

        // Zero-boxing Harmony field refs with reflection fallback
        private static readonly AccessTools.FieldRef<PlayerVelocity, Vector2> VelRef = TryCreateFieldRef<PlayerVelocity, Vector2>("velocity");
        private static readonly AccessTools.FieldRef<Gun, GunAmmo> GunAmmoRef = TryCreateFieldRef<Gun, GunAmmo>("gunAmmo");
        private static readonly AccessTools.FieldRef<GunAmmo, int> CurrentAmmoRef = TryCreateFieldRef<GunAmmo, int>("currentAmmo");
        private static readonly AccessTools.FieldRef<ProjectileHit, MoveTransform> ProjMoveRef = TryCreateFieldRef<ProjectileHit, MoveTransform>("move");

        private static readonly FieldInfo FiPlayerVelVelocity =
            typeof(PlayerVelocity).GetField("velocity", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiGunAmmo =
            typeof(Gun).GetField("gunAmmo", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiGunAmmoCurrent =
            typeof(GunAmmo).GetField("currentAmmo", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiProjMove =
            typeof(ProjectileHit).GetField("move", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCharGroundMask =
            typeof(CharacterData).GetField("groundMask", BindingFlags.Instance | BindingFlags.NonPublic);

        private static AccessTools.FieldRef<T, F> TryCreateFieldRef<T, F>(string fieldName) where T : class
        {
            try
            {
                return AccessTools.FieldRefAccess<T, F>(fieldName);
            }
            catch
            {
                return null;
            }
        }

        public ScriptedWorldReader()
        {
            for (int i = 0; i < RING_SIZE; i++)
                _ring[i] = new ScriptedSnapshot();
        }

        public void Reset()
        {
            _writeTick = 0;
            _primed = false;
            _cachedMapObj = null;
            _cachedHazards.Clear();
            _cachedHazardColliders.Clear();
            _cachedDynBlocks.Clear();
            _cachedDynColliderBodies.Clear();
            _cachedLooseCrateColliders.Clear();
            _cachedProjectiles = Array.Empty<ProjectileHit>();
            _lastProjScanTime = -10f;
            _cachedBotData = null;
            _cachedBotCardCount = -1;
            _cachedOppData = null;
            _cachedOppCardCount = -1;
        }

        public void UpdateArenaBounds()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.orthographic && cam.orthographicSize > 1f)
            {
                float h = cam.orthographicSize * 2f;
                float w = h * (ARENA_W / ARENA_H);
                Vector3 c = cam.transform.position;
                ArenaWidth = w;
                ArenaHeight = h;
                ArenaMinX = c.x - w * 0.5f;
                ArenaMaxY = c.y + h * 0.5f;
                return;
            }

            ArenaWidth = ARENA_W;
            ArenaHeight = ARENA_H;
            ArenaMinX = -ARENA_W * 0.5f;
            ArenaMaxY = ARENA_H * 0.5f;
        }

        public Vector2 UnityToSimPos(Vector3 worldPos)
        {
            return new Vector2(worldPos.x - ArenaMinX, ArenaMaxY - worldPos.y);
        }

        public Vector2 SimToUnityPos(float sx, float sy)
        {
            return new Vector2(ArenaMinX + sx, ArenaMaxY - sy);
        }

        public static Vector2 UnityToSimVec(Vector2 v)
        {
            return new Vector2(v.x, -v.y);
        }

        public void CaptureTick(Player bot, Player opp)
        {
            UpdateArenaBounds();
            RefreshMapCacheIfChanged();

            int slot = _writeTick & (RING_SIZE - 1);
            ScriptedSnapshot snap = _ring[slot];
            FillSnapshot(bot, opp, snap);

            if (!_primed)
            {
                for (int i = 0; i < RING_SIZE; i++)
                {
                    if (i != slot)
                        CopySnapshot(snap, _ring[i]);
                }
                _primed = true;
            }

            _writeTick++;
        }

        public ScriptedSnapshot GetDelayed(int delayTicks)
        {
            if (!_primed) return _ring[0];
            int clamped = Mathf.Clamp(delayTicks, 0, RING_SIZE - 1);
            int latest = _writeTick - 1;
            int idx = (latest - clamped) & (RING_SIZE - 1);
            return _ring[idx];
        }

        public bool HasLineOfSightSim(Vector2 fromSim, Vector2 toSim)
        {
            return HasTerrainLineOfSight(SimToUnityPos(fromSim.x, fromSim.y), SimToUnityPos(toSim.x, toSim.y), WallLayerMask);
        }

        public bool RaycastTerrainSim(Vector2 originSim, Vector2 dirSim, float maxDist, out Vector2 hitPointSim, out Vector2 hitNormalSim)
        {
            Vector2 uOrigin = SimToUnityPos(originSim.x, originSim.y);
            Vector2 uDir = new Vector2(dirSim.x, -dirSim.y).normalized;
            int count = Physics2D.RaycastNonAlloc(uOrigin, uDir, _rayHits, maxDist, WallLayerMask);
            int n = Mathf.Min(count, _rayHits.Length);
            float bestDist = maxDist + 1f;
            int bestIdx = -1;
            for (int i = 0; i < n; i++)
            {
                if (IsTerrainCollider(_rayHits[i].collider) && _rayHits[i].distance > 0.02f && _rayHits[i].distance < bestDist)
                {
                    bestDist = _rayHits[i].distance;
                    bestIdx = i;
                }
            }

            if (bestIdx >= 0)
            {
                hitPointSim = UnityToSimPos(_rayHits[bestIdx].point);
                hitNormalSim = UnityToSimVec(_rayHits[bestIdx].normal);
                return true;
            }

            hitPointSim = Vector2.zero;
            hitNormalSim = Vector2.zero;
            return false;
        }

        private void FillSnapshot(Player bot, Player opp, ScriptedSnapshot s)
        {
            CharacterData pd = bot.data;
            CharacterData od = opp.data;
            if (pd == null || od == null) return;

            WallLayerMask = GetWallLayerMask(pd);
            Gun pGun = bot.GetComponentInChildren<Gun>();
            Gun oGun = opp.GetComponentInChildren<Gun>();

            s.SelfPosSim = UnityToSimPos(bot.transform.position);
            s.SelfVelSim = UnityToSimVec(GetVelocity(pd));
            s.SelfHpFrac = Mathf.Clamp01(pd.health / Mathf.Max(1f, pd.MaxHealth));
            GetAmmoFraction(pGun, out s.SelfAmmoFrac, out s.SelfReloading);
            s.SelfGrounded = pd.isGrounded;
            s.SelfJumpsLeft = pd.currentJumps;
            s.SelfBlockCdRem = GetBlockCdRemaining(pd.block);
            s.SelfBlocking = pd.block != null && pd.block.IsBlocking();
            s.SelfBuild = GetCachedBuildFlags(pd, pGun, isSelf: true);
            s.SelfEmpowered = s.SelfBuild.HasEmpower && pd.block != null && pd.block.sinceBlock >= 0f && pd.block.sinceBlock < 3.0f;
            s.SelfAbyssalCharge = GetAbyssalCharge(bot, s.SelfBuild);
            s.SelfPristine = s.SelfBuild.HasPristine && s.SelfHpFrac >= 0.90f;
            s.SelfBulletSpeed = pGun != null ? Mathf.Clamp(42f * Mathf.Max(0.35f, pGun.projectileSpeed), 14f, 180f) : 42f;
            s.SelfBulletGravity = pGun != null ? Mathf.Clamp(20f * Mathf.Max(0f, pGun.gravity), 0f, 80f) : 20f;

            s.OppPosSim = UnityToSimPos(opp.transform.position);
            s.OppVelSim = UnityToSimVec(GetVelocity(od));
            s.OppHpFrac = Mathf.Clamp01(od.health / Mathf.Max(1f, od.MaxHealth));
            GetAmmoFraction(oGun, out s.OppAmmoFrac, out s.OppReloading);
            s.OppBlockCdRem = GetBlockCdRemaining(od.block);
            s.OppBlocking = od.block != null && od.block.IsBlocking();
            s.OppBuild = GetCachedBuildFlags(od, oGun, isSelf: false);
            s.OppEmpowered = s.OppBuild.HasEmpower && od.block != null && od.block.sinceBlock >= 0f && od.block.sinceBlock < 3.0f;
            s.OppAbyssalCharge = GetAbyssalCharge(opp, s.OppBuild);
            s.OppPristine = s.OppBuild.HasPristine && s.OppHpFrac >= 0.90f;

            Vector2 botUnity = bot.transform.position;
            Vector2 oppUnity = opp.transform.position;
            s.HasLineOfSight = HasTerrainLineOfSight(botUnity, oppUnity, WallLayerMask);

            s.DistLeftWall = CastTerrainRay(botUnity, Vector2.left, RAYCAST_MAX, WallLayerMask);
            s.DistRightWall = CastTerrainRay(botUnity, Vector2.right, RAYCAST_MAX, WallLayerMask);
            s.DistUpWall = CastTerrainRay(botUnity, Vector2.up, RAYCAST_MAX, WallLayerMask);
            s.DistDownWall = CastTerrainRay(botUnity, Vector2.down, RAYCAST_MAX, WallLayerMask);
            s.PitDropCenter = s.DistDownWall;
            s.PitDropLeft = CastTerrainRay(botUnity + new Vector2(-2.2f, 0f), Vector2.down, RAYCAST_MAX, WallLayerMask);
            s.PitDropRight = CastTerrainRay(botUnity + new Vector2(2.2f, 0f), Vector2.down, RAYCAST_MAX, WallLayerMask);

            s.DistTopBorder = s.SelfPosSim.y;
            s.DistBottomBorder = ArenaHeight - s.SelfPosSim.y;

            FillHazardsAndBlocks(s);
            ScanTerrainColumns(botUnity, s);
            ScanLedgesAndUpperRoutes(botUnity, s);
            ScanProjectiles(bot, opp, s);
        }

        private void FillHazardsAndBlocks(ScriptedSnapshot s)
        {
            s.HazardCount = 0;
            for (int i = 0; i < _cachedHazards.Count && s.HazardCount < ScriptedSnapshot.MAX_HAZARDS; i++)
            {
                CachedHazard h = _cachedHazards[i];
                if (h.Go == null || !h.Go.activeInHierarchy) continue;
                Vector3 wp = h.Col != null ? h.Col.bounds.center : h.Tr.position;
                float r = h.Col != null ? Mathf.Max(h.Col.bounds.extents.x, h.Col.bounds.extents.y) : 1.5f;
                s.Hazards[s.HazardCount++] = new HazardSnapshot
                {
                    PosSim = UnityToSimPos(wp),
                    Radius = Mathf.Clamp(r, 0.8f, 12f),
                    IsKillBox = h.IsKill
                };
            }

            s.DynBlockCount = 0;
            for (int i = 0; i < _cachedDynBlocks.Count && s.DynBlockCount < ScriptedSnapshot.MAX_DYN_BLOCKS; i++)
            {
                CachedDynBlock b = _cachedDynBlocks[i];
                if (b.Go == null || !b.Go.activeInHierarchy) continue;
                Vector3 wp = b.Col != null ? b.Col.bounds.center : b.Tr.position;
                Vector3 ext = b.Col != null ? b.Col.bounds.extents : Vector3.one;
                Vector2 velUnity = b.Rb != null ? b.Rb.velocity : Vector2.zero;
                s.DynBlocks[s.DynBlockCount++] = new DynBlockSnapshot
                {
                    PosSim = UnityToSimPos(wp),
                    VelSim = UnityToSimVec(velUnity),
                    HalfWidth = Mathf.Clamp(ext.x, 0.4f, 8f),
                    HalfHeight = Mathf.Clamp(ext.y, 0.4f, 8f)
                };
            }
        }

        private void ScanTerrainColumns(Vector2 botUnity, ScriptedSnapshot s)
        {
            // Direct floor probe right beneath the bot from slightly above center (+0.75u)
            if (TryFindSafeFloorUnity(botUnity.x, botUnity.y + 0.75f, GROUND_SCAN_MAX, out float underHitDist, out _))
            {
                s.HasFloorUnder = true;
                s.FloorDropUnder = Mathf.Max(0f, underHitDist - 0.75f);
            }
            else
            {
                s.HasFloorUnder = false;
                s.FloorDropUnder = GROUND_SCAN_MAX;
            }

            s.HasSafeGround = false;
            s.SafeGroundLeftDist = 99f;
            s.SafeGroundRightDist = 99f;

            float preferDir = Mathf.Abs(s.SelfVelSim.x) > 1.5f
                ? Mathf.Sign(s.SelfVelSim.x)
                : (s.OppPosSim.x >= s.SelfPosSim.x ? 1f : -1f);

            float bestScore = float.PositiveInfinity;
            float bestSafeX = Mathf.Clamp(s.SelfPosSim.x, SAFE_SIDE_MARGIN, ArenaWidth - SAFE_SIDE_MARGIN);
            bool deepInArena = s.SelfPosSim.y > ArenaHeight * 0.44f;

            for (int i = 0; i < GroundScanOffsets.Length; i++)
            {
                float offset = GroundScanOffsets[i];
                float colSimX = s.SelfPosSim.x + offset;
                if (colSimX < SAFE_SIDE_MARGIN || colSimX > ArenaWidth - SAFE_SIDE_MARGIN)
                    continue;

                float colUnityX = botUnity.x + offset;
                float aboveLift = Mathf.Abs(offset) < 0.1f ? 0.75f : 1.8f;
                bool found = TryFindSafeFloorUnity(colUnityX, botUnity.y + aboveLift, GROUND_SCAN_MAX, out _, out float floorSimY);

                // Rescue probe from higher elevation when bot has fallen below floating islands
                if (!found && deepInArena && Mathf.Abs(offset) > 0.1f)
                {
                    float highSimY = Mathf.Max(2.5f, s.SelfPosSim.y - 14.0f);
                    float highUnityY = SimToUnityPos(colSimX, highSimY).y;
                    found = TryFindSafeFloorUnity(colUnityX, highUnityY, GROUND_SCAN_MAX, out _, out floorSimY);
                }

                if (!found)
                    continue;

                s.HasSafeGround = true;
                float absOff = Mathf.Abs(offset);
                if (offset < -0.1f && absOff < s.SafeGroundLeftDist)
                    s.SafeGroundLeftDist = absOff;
                else if (offset > 0.1f && absOff < s.SafeGroundRightDist)
                    s.SafeGroundRightDist = absOff;

                float dirSign = Mathf.Abs(offset) < 0.1f ? preferDir : Mathf.Sign(offset);
                float tieBias = dirSign == preferDir ? -0.35f : 0f;
                float climbCost = Mathf.Max(0f, s.SelfPosSim.y - floorSimY - 5.0f) * 0.12f;
                float score = absOff + tieBias + climbCost;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestSafeX = colSimX;
                }
            }

            // Coarse arena-wide rescue fallback if knocked far off-screen or over an extra-wide chasm
            if (!s.HasSafeGround)
            {
                for (int i = 0; i < ArenaRescueFracs.Length; i++)
                {
                    float rescueSimX = ArenaWidth * ArenaRescueFracs[i];
                    Vector2 uStart = SimToUnityPos(rescueSimX, 8.0f);
                    if (!TryFindSafeFloorUnity(uStart.x, uStart.y, GROUND_SCAN_MAX, out _, out _))
                        continue;

                    float d = Mathf.Abs(rescueSimX - s.SelfPosSim.x);
                    if (d < bestScore)
                    {
                        bestScore = d;
                        bestSafeX = rescueSimX;
                        s.HasSafeGround = true;
                    }
                }

                if (!s.HasSafeGround)
                    bestSafeX = Mathf.Clamp(s.OppPosSim.x, 10f, ArenaWidth - 10f);
            }

            s.NearestSafeGroundXSim = bestSafeX;
        }

        private void ScanLedgesAndUpperRoutes(Vector2 botUnity, ScriptedSnapshot s)
        {
            ProbeDirectionLedge(botUnity, s, -1f, s.DistLeftWall, out s.LedgeDropLeft, out s.HasLandingAcrossLeft);
            ProbeDirectionLedge(botUnity, s, 1f, s.DistRightWall, out s.LedgeDropRight, out s.HasLandingAcrossRight);

            float moveDir = Mathf.Abs(s.SelfVelSim.x) > 0.35f
                ? Mathf.Sign(s.SelfVelSim.x)
                : (s.OppPosSim.x >= s.SelfPosSim.x ? 1f : -1f);
            s.GetLedgeLookahead(moveDir, out s.ForwardLedgeDrop, out s.HasLandingAcrossGap);

            ProbeUpperSide(botUnity, s, -1f, s.DistLeftWall, out s.OpenUpLeft, out s.UpLeftClearance, out s.CanCrestLeftWall);
            ProbeUpperSide(botUnity, s, 1f, s.DistRightWall, out s.OpenUpRight, out s.UpRightClearance, out s.CanCrestRightWall);
        }

        private void ProbeDirectionLedge(
            Vector2 botUnity,
            ScriptedSnapshot s,
            float dirSign,
            float wallDist,
            out float ledgeDrop,
            out bool hasLandingAcross)
        {
            hasLandingAcross = false;

            // If a wall stands within 3.2u, walking that way hits solid wall rather than an open drop
            if (wallDist < 3.2f)
            {
                ledgeDrop = 0f;
                return;
            }

            float lookSimX = s.SelfPosSim.x + dirSign * 3.5f;
            if (lookSimX < 5.5f || lookSimX > ArenaWidth - 5.5f)
            {
                ledgeDrop = GROUND_SCAN_MAX;
                return;
            }

            if (TryFindSafeFloorUnity(botUnity.x + dirSign * 3.5f, botUnity.y + 1.2f, GROUND_SCAN_MAX, out float hitDist, out _))
                ledgeDrop = Mathf.Max(0f, hitDist - 1.2f);
            else
                ledgeDrop = GROUND_SCAN_MAX;

            if (ledgeDrop <= 14.0f || s.DistUpWall < 2.6f)
                return;

            // Verify unobstructed upper jump arc across the gap
            Vector2 arcDir = new Vector2(dirSign, 0f);
            float upperArcClear = CastTerrainRay(botUnity + new Vector2(0f, 1.6f), arcDir, 7.5f, WallLayerMask);
            if (upperArcClear < 6.4f)
                return;

            // Check 7u..12u ahead for safe walkable ground at reachable jump height
            float[] gapProbes = { 7.5f, 10.5f };
            for (int i = 0; i < gapProbes.Length; i++)
            {
                float d = gapProbes[i];
                float landSimX = s.SelfPosSim.x + dirSign * d;
                if (landSimX < SAFE_SIDE_MARGIN || landSimX > ArenaWidth - SAFE_SIDE_MARGIN)
                    continue;

                if (TryFindSafeFloorUnity(botUnity.x + dirSign * d, botUnity.y + 3.2f, GROUND_SCAN_MAX, out _, out float landSimY) &&
                    landSimY >= s.SelfPosSim.y - 6.0f)
                {
                    hasLandingAcross = true;
                    return;
                }
            }
        }

        private void ProbeUpperSide(
            Vector2 botUnity,
            ScriptedSnapshot s,
            float dirSign,
            float wallDist,
            out bool openUp,
            out float clearanceScore,
            out bool canCrestWall)
        {
            canCrestWall = false;
            float sideSimX = s.SelfPosSim.x + dirSign * 5.5f;
            bool insideBorder = sideSimX >= SAFE_SIDE_MARGIN && sideSimX <= ArenaWidth - SAFE_SIDE_MARGIN;

            Vector2 diagDir = new Vector2(dirSign * 0.64f, 0.77f).normalized;
            float diagClear = CastTerrainRay(botUnity + new Vector2(0f, 0.4f), diagDir, 11.0f, WallLayerMask);

            float offsetSkyClear = 0f;
            if (insideBorder && wallDist > 3.2f)
                offsetSkyClear = CastTerrainRay(botUnity + new Vector2(dirSign * 5.0f, 0.4f), Vector2.up, 11.0f, WallLayerMask);

            Vector2 horizDir = new Vector2(dirSign, 0f);
            float upperHoriz5 = 0f;
            float upperHoriz9 = 0f;
            if (s.DistUpWall > 4.2f && s.SelfPosSim.y > 5.5f)
                upperHoriz5 = CastTerrainRay(botUnity + new Vector2(0f, 5.0f), horizDir, 9.0f, WallLayerMask);
            if (s.DistUpWall > 7.6f && s.SelfPosSim.y > 9.5f)
                upperHoriz9 = CastTerrainRay(botUnity + new Vector2(0f, 9.0f), horizDir, 9.0f, WallLayerMask);

            if (insideBorder && wallDist < 2.8f && s.DistUpWall > 4.8f)
            {
                bool opensAt5 = upperHoriz5 > wallDist + 2.4f;
                bool opensAt9 = upperHoriz9 > wallDist + 2.4f;
                canCrestWall = opensAt5 || opensAt9;
            }

            clearanceScore = insideBorder
                ? Mathf.Max(diagClear, Mathf.Max(offsetSkyClear, Mathf.Max(upperHoriz5, upperHoriz9)))
                : 0f;
            openUp = insideBorder && (diagClear > 6.8f || offsetSkyClear > 6.8f || canCrestWall);
        }

        private bool TryFindSafeFloorUnity(
            float colUnityX,
            float startUnityY,
            float maxDist,
            out float hitDist,
            out float floorSimY)
        {
            hitDist = maxDist;
            floorSimY = ArenaHeight;

            Vector2 origin = new Vector2(colUnityX, startUnityY);
            int count = Physics2D.RaycastNonAlloc(origin, Vector2.down, _rayHits, maxDist, WallLayerMask);
            int n = Mathf.Min(count, _rayHits.Length);
            int bestIdx = -1;
            float bestDist = maxDist + 1f;

            for (int i = 0; i < n; i++)
            {
                RaycastHit2D hit = _rayHits[i];
                if (hit.distance <= 0.04f || hit.distance >= bestDist)
                    continue;
                if (hit.normal.y < 0.35f)
                    continue;
                if (!IsReliableFloorCollider(hit.collider))
                    continue;

                bestDist = hit.distance;
                bestIdx = i;
            }

            if (bestIdx < 0)
                return false;

            Vector2 pt = _rayHits[bestIdx].point;
            Vector2 simPt = UnityToSimPos(pt);
            if (simPt.y > ArenaHeight - SAFE_BOTTOM_MARGIN)
                return false;

            // Ensure player body headroom above the candidate floor (ignoring small movable crates) and no DamageBox/KillBox
            if (!HasStaticHeadroomUnity(pt + new Vector2(0f, 0.25f), 1.5f))
                return false;

            if (IsPointInHazardUnity(pt + new Vector2(0f, 0.9f), 0.2f))
                return false;

            hitDist = bestDist;
            floorSimY = simPt.y;
            return true;
        }

        private bool IsReliableFloorCollider(Collider2D col)
        {
            if (!IsTerrainCollider(col) || _cachedHazardColliders.Contains(col))
                return false;

            // Reject small un-anchored crates or dynamic bodies actively plummeting into a pit
            if (_cachedLooseCrateColliders.Contains(col))
                return false;

            if (_cachedDynColliderBodies.TryGetValue(col, out Rigidbody2D rb) && rb != null && rb.velocity.y < -2.5f)
                return false;

            return true;
        }

        private bool HasStaticHeadroomUnity(Vector2 origin, float height)
        {
            int count = Physics2D.RaycastNonAlloc(origin, Vector2.up, _rayHits, height, WallLayerMask);
            int n = Mathf.Min(count, _rayHits.Length);
            for (int i = 0; i < n; i++)
            {
                RaycastHit2D hit = _rayHits[i];
                if (hit.distance < 1.35f && IsTerrainCollider(hit.collider) && !_cachedLooseCrateColliders.Contains(hit.collider))
                    return false;
            }
            return true;
        }

        private bool IsPointInHazardUnity(Vector2 ptUnity, float extraMargin)
        {
            for (int i = 0; i < _cachedHazards.Count; i++)
            {
                CachedHazard h = _cachedHazards[i];
                if (h.Go == null || !h.Go.activeInHierarchy)
                    continue;

                float pad = extraMargin + (h.IsKill ? 1.4f : 0.85f);
                if (h.Col != null)
                {
                    Bounds b = h.Col.bounds;
                    if (ptUnity.x >= b.min.x - pad && ptUnity.x <= b.max.x + pad &&
                        ptUnity.y >= b.min.y - pad && ptUnity.y <= b.max.y + pad)
                    {
                        return true;
                    }
                }
                else if (((Vector2)h.Tr.position - ptUnity).sqrMagnitude <= (1.5f + pad) * (1.5f + pad))
                {
                    return true;
                }
            }
            return false;
        }

        private void ScanProjectiles(Player bot, Player opp, ScriptedSnapshot s)
        {
            float now = Time.unscaledTime;
            if (now - _lastProjScanTime >= 0.032f)
            {
                _cachedProjectiles = UnityEngine.Object.FindObjectsOfType<ProjectileHit>();
                _lastProjScanTime = now;
            }

            s.EnemyBulletCount = 0;
            s.HasOwnRemote = false;
            float bestRemoteD2 = float.PositiveInfinity;

            for (int i = 0; i < _cachedProjectiles.Length; i++)
            {
                ProjectileHit proj = _cachedProjectiles[i];
                if (proj == null || !proj.gameObject.activeInHierarchy) continue;

                Vector2 bPosSim = UnityToSimPos(proj.transform.position);
                Vector2 bVelSim = UnityToSimVec(GetBulletVelocity(proj, out float distTravelled));

                if (proj.ownPlayer == opp)
                {
                    float spd = bVelSim.magnitude;
                    float d2Self = (bPosSim - s.SelfPosSim).sqrMagnitude;
                    if (spd > 1f && distTravelled < spd * 0.06f && d2Self > 12.25f)
                        continue;

                    BulletSnapshot sample = new BulletSnapshot
                    {
                        PosSim = bPosSim,
                        VelSim = bVelSim,
                        Damage = proj.damage,
                        DistanceTravelled = distTravelled,
                        IsGuided = s.OppBuild.HasHoming || s.OppBuild.HasRemote
                    };
                    InsertEnemyBulletSorted(s, sample, d2Self);
                }
                else if (proj.ownPlayer == bot && s.SelfBuild.HasRemote && proj.GetComponent<RemoteControl>() != null)
                {
                    float d2Opp = (bPosSim - s.OppPosSim).sqrMagnitude;
                    if (d2Opp < bestRemoteD2)
                    {
                        bestRemoteD2 = d2Opp;
                        s.HasOwnRemote = true;
                        s.OwnRemotePosSim = bPosSim;
                        s.OwnRemoteDist = distTravelled;
                    }
                }
            }
        }

        private void InsertEnemyBulletSorted(ScriptedSnapshot s, in BulletSnapshot bullet, float distSq)
        {
            int count = s.EnemyBulletCount;
            if (count == ScriptedSnapshot.MAX_BULLETS && distSq >= _bulletDistSqScratch[count - 1])
                return;

            int insertAt = count < ScriptedSnapshot.MAX_BULLETS ? count : count - 1;
            while (insertAt > 0 && distSq < _bulletDistSqScratch[insertAt - 1])
            {
                s.EnemyBullets[insertAt] = s.EnemyBullets[insertAt - 1];
                _bulletDistSqScratch[insertAt] = _bulletDistSqScratch[insertAt - 1];
                insertAt--;
            }

            s.EnemyBullets[insertAt] = bullet;
            _bulletDistSqScratch[insertAt] = distSq;
            if (count < ScriptedSnapshot.MAX_BULLETS)
                s.EnemyBulletCount = count + 1;
        }

        private static void CopySnapshot(ScriptedSnapshot src, ScriptedSnapshot dst)
        {
            dst.SelfPosSim = src.SelfPosSim;
            dst.SelfVelSim = src.SelfVelSim;
            dst.SelfHpFrac = src.SelfHpFrac;
            dst.SelfAmmoFrac = src.SelfAmmoFrac;
            dst.SelfReloading = src.SelfReloading;
            dst.SelfGrounded = src.SelfGrounded;
            dst.SelfJumpsLeft = src.SelfJumpsLeft;
            dst.SelfBlockCdRem = src.SelfBlockCdRem;
            dst.SelfBlocking = src.SelfBlocking;
            dst.SelfEmpowered = src.SelfEmpowered;
            dst.SelfAbyssalCharge = src.SelfAbyssalCharge;
            dst.SelfPristine = src.SelfPristine;
            dst.SelfBulletSpeed = src.SelfBulletSpeed;
            dst.SelfBulletGravity = src.SelfBulletGravity;
            dst.SelfBuild = src.SelfBuild;

            dst.OppPosSim = src.OppPosSim;
            dst.OppVelSim = src.OppVelSim;
            dst.OppHpFrac = src.OppHpFrac;
            dst.OppAmmoFrac = src.OppAmmoFrac;
            dst.OppReloading = src.OppReloading;
            dst.OppBlockCdRem = src.OppBlockCdRem;
            dst.OppBlocking = src.OppBlocking;
            dst.OppEmpowered = src.OppEmpowered;
            dst.OppAbyssalCharge = src.OppAbyssalCharge;
            dst.OppPristine = src.OppPristine;
            dst.OppBuild = src.OppBuild;

            dst.HasLineOfSight = src.HasLineOfSight;
            dst.DistLeftWall = src.DistLeftWall;
            dst.DistRightWall = src.DistRightWall;
            dst.DistUpWall = src.DistUpWall;
            dst.DistDownWall = src.DistDownWall;
            dst.PitDropCenter = src.PitDropCenter;
            dst.PitDropLeft = src.PitDropLeft;
            dst.PitDropRight = src.PitDropRight;

            dst.HasFloorUnder = src.HasFloorUnder;
            dst.FloorDropUnder = src.FloorDropUnder;
            dst.HasSafeGround = src.HasSafeGround;
            dst.NearestSafeGroundXSim = src.NearestSafeGroundXSim;
            dst.SafeGroundLeftDist = src.SafeGroundLeftDist;
            dst.SafeGroundRightDist = src.SafeGroundRightDist;
            dst.DistBottomBorder = src.DistBottomBorder;
            dst.DistTopBorder = src.DistTopBorder;
            dst.ForwardLedgeDrop = src.ForwardLedgeDrop;
            dst.HasLandingAcrossGap = src.HasLandingAcrossGap;
            dst.LedgeDropLeft = src.LedgeDropLeft;
            dst.LedgeDropRight = src.LedgeDropRight;
            dst.HasLandingAcrossLeft = src.HasLandingAcrossLeft;
            dst.HasLandingAcrossRight = src.HasLandingAcrossRight;

            dst.OpenUpLeft = src.OpenUpLeft;
            dst.OpenUpRight = src.OpenUpRight;
            dst.UpLeftClearance = src.UpLeftClearance;
            dst.UpRightClearance = src.UpRightClearance;
            dst.CanCrestLeftWall = src.CanCrestLeftWall;
            dst.CanCrestRightWall = src.CanCrestRightWall;

            dst.HasOwnRemote = src.HasOwnRemote;
            dst.OwnRemotePosSim = src.OwnRemotePosSim;
            dst.OwnRemoteDist = src.OwnRemoteDist;

            dst.EnemyBulletCount = src.EnemyBulletCount;
            if (src.EnemyBulletCount > 0)
                Array.Copy(src.EnemyBullets, dst.EnemyBullets, src.EnemyBulletCount);
            dst.HazardCount = src.HazardCount;
            if (src.HazardCount > 0)
                Array.Copy(src.Hazards, dst.Hazards, src.HazardCount);
            dst.DynBlockCount = src.DynBlockCount;
            if (src.DynBlockCount > 0)
                Array.Copy(src.DynBlocks, dst.DynBlocks, src.DynBlockCount);
        }

        private void RefreshMapCacheIfChanged()
        {
            MapManager mm = MapManager.instance;
            if (mm == null || mm.currentMap == null || mm.currentMap.Map == null)
                return;

            Map map = mm.currentMap.Map;
            if (ReferenceEquals(map, _cachedMapObj))
                return;

            _cachedMapObj = map;
            _cachedHazards.Clear();
            _cachedHazardColliders.Clear();
            _cachedDynBlocks.Clear();
            _cachedDynColliderBodies.Clear();
            _cachedLooseCrateColliders.Clear();

            var seenHazards = new HashSet<GameObject>();
            foreach (DamageBox db in map.GetComponentsInChildren<DamageBox>(true))
            {
                if (db == null || !seenHazards.Add(db.gameObject)) continue;
                Collider2D col = db.GetComponent<Collider2D>();
                if (col != null) _cachedHazardColliders.Add(col);
                _cachedHazards.Add(new CachedHazard { Go = db.gameObject, Tr = db.transform, Col = col, IsKill = false });
            }

            foreach (KillBox kb in map.GetComponentsInChildren<KillBox>(true))
            {
                if (kb == null || !seenHazards.Add(kb.gameObject)) continue;
                Collider2D col = kb.GetComponent<Collider2D>();
                if (col != null) _cachedHazardColliders.Add(col);
                _cachedHazards.Add(new CachedHazard { Go = kb.gameObject, Tr = kb.transform, Col = col, IsKill = true });
            }

            var seenBlocks = new HashSet<GameObject>();
            foreach (Rigidbody2D rb in map.GetComponentsInChildren<Rigidbody2D>(true))
            {
                if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic) continue;
                GameObject go = rb.gameObject;
                if (seenHazards.Contains(go) || !seenBlocks.Add(go)) continue;
                if (go.GetComponent<Player>() != null || go.GetComponent<CharacterData>() != null) continue;

                Collider2D col = rb.GetComponent<Collider2D>();
                float maxExt = col != null ? Mathf.Max(col.bounds.extents.x, col.bounds.extents.y) : 1.0f;
                bool hasJoint = go.GetComponent<Joint2D>() != null;
                bool isLooseCrate = !hasJoint && maxExt < 2.1f;

                if (col != null)
                {
                    _cachedDynColliderBodies[col] = rb;
                    if (isLooseCrate)
                        _cachedLooseCrateColliders.Add(col);
                }

                _cachedDynBlocks.Add(new CachedDynBlock
                {
                    Go = go,
                    Tr = rb.transform,
                    Col = col,
                    Rb = rb
                });
            }
        }

        private BuildFlags GetCachedBuildFlags(CharacterData data, Gun gun, bool isSelf)
        {
            int cardCount = data.currentCards != null ? data.currentCards.Count : 0;
            BuildFlags flags;

            if (isSelf)
            {
                if (!ReferenceEquals(data, _cachedBotData) || cardCount != _cachedBotCardCount)
                {
                    _cachedBotData = data;
                    _cachedBotCardCount = cardCount;
                    _cachedBotCardFlags = InspectCardListFlags(data.currentCards);
                }
                flags = _cachedBotCardFlags;
            }
            else
            {
                if (!ReferenceEquals(data, _cachedOppData) || cardCount != _cachedOppCardCount)
                {
                    _cachedOppData = data;
                    _cachedOppCardCount = cardCount;
                    _cachedOppCardFlags = InspectCardListFlags(data.currentCards);
                }
                flags = _cachedOppCardFlags;
            }

            if (gun != null)
            {
                if (gun.reflects > 0 || gun.smartBounce > 0 || gun.randomBounces > 0)
                    flags.HasBounce = true;
                if (gun.destroyBulletAfter > 0f && gun.destroyBulletAfter < 0.5f)
                    flags.HasShortRange = true;
                if (gun.numberOfProjectiles >= 4)
                    flags.HasBuckshot = true;
            }
            return flags;
        }

        private static BuildFlags InspectCardListFlags(List<CardInfo> cards)
        {
            var f = new BuildFlags();
            if (cards == null) return f;

            for (int i = 0; i < cards.Count; i++)
            {
                CardInfo c = cards[i];
                if (c == null) continue;
                string name = (c.CardName ?? c.name ?? "").ToLowerInvariant();

                if (name.Contains("remote")) f.HasRemote = true;
                if (name.Contains("grow")) f.HasGrow = true;
                if (name.Contains("empower")) f.HasEmpower = true;
                if (name.Contains("teleport")) f.HasTeleport = true;
                if (name.Contains("radiance")) f.HasRadiance = true;
                if (name.Contains("abyssal")) f.HasAbyssal = true;
                if (name.Contains("pristine")) f.HasPristine = true;
                if (name.Contains("echo")) f.HasEcho = true;
                if (name.Contains("healing field")) f.HasHealingField = true;
                if (name.Contains("bounc") || name.Contains("trickster") || name.Contains("target bounce") || name.Contains("mayhem"))
                    f.HasBounce = true;
                if (name.Contains("drill")) f.HasDrill = true;
                if (name.Contains("homing")) f.HasHoming = true;
                if (name.Contains("buckshot")) f.HasBuckshot = true;
                if (name.Contains("tank") || name.Contains("huge")) f.HasTankOrHuge = true;
                if (name.Contains("quick shot") || name.Contains("fast ball")) f.HasQuickShot = true;
                if (name.Contains("tactical reload") || name.Contains("shields up") || name.Contains("scavenger"))
                    f.HasReloadSynergy = true;
                if (name.Contains("poison") || name.Contains("parasite") || name.Contains("toxic") || name.Contains("decay") || name.Contains("leech"))
                    f.HasAnyDot = true;
                if (name.Contains("saw") || name.Contains("shield charge") || name.Contains("brawler") || name.Contains("overpower"))
                    f.HasSawOrCharge = true;
                if (c.AffectsBlock && IsOffensiveBlockName(name))
                    f.HasOffensiveBlock = true;
            }
            return f;
        }

        private static bool IsOffensiveBlockName(string name)
        {
            return name.Contains("shock") || name.Contains("emp") || name.Contains("silence") ||
                   name.Contains("supernova") || name.Contains("implode") || name.Contains("saw") ||
                   name.Contains("frost") || name.Contains("static") || name.Contains("teleport") ||
                   name.Contains("overpower") || name.Contains("shield charge") || name.Contains("echo");
        }

        private static Vector2 GetVelocity(CharacterData data)
        {
            if (data.playerVel == null) return Vector2.zero;
            if (VelRef != null)
                return VelRef(data.playerVel) / 1.40f;
            if (FiPlayerVelVelocity != null && FiPlayerVelVelocity.GetValue(data.playerVel) is Vector2 vec)
                return vec / 1.40f;
            return Vector2.zero;
        }

        private static void GetAmmoFraction(Gun gun, out float frac, out bool reloading)
        {
            frac = 1f;
            reloading = false;
            if (gun == null) return;

            reloading = gun.isReloading;
            GunAmmo ga = GunAmmoRef != null
                ? GunAmmoRef(gun)
                : (FiGunAmmo != null ? FiGunAmmo.GetValue(gun) as GunAmmo : null);

            if (ga != null && ga.maxAmmo > 0)
            {
                if (CurrentAmmoRef != null)
                {
                    frac = (float)CurrentAmmoRef(ga) / ga.maxAmmo;
                    return;
                }
                if (FiGunAmmoCurrent != null)
                {
                    int cur = (int)FiGunAmmoCurrent.GetValue(ga);
                    frac = (float)cur / ga.maxAmmo;
                    return;
                }
            }
            if (gun.ammo > 0) frac = 1f;
        }

        private static float GetBlockCdRemaining(Block block)
        {
            if (block == null || !block.IsOnCD()) return 0f;
            float totalCd = Mathf.Max(0.5f, block.cooldown * block.cdMultiplier + block.cdAdd);
            return Mathf.Max(0f, totalCd - block.counter);
        }

        private static float GetAbyssalCharge(Player player, BuildFlags flags)
        {
            if (!flags.HasAbyssal) return 0f;
            AbyssalCountdown ab = player.GetComponentInChildren<AbyssalCountdown>();
            return ab != null ? Mathf.Clamp01(ab.counter) : 0f;
        }

        private static Vector2 GetBulletVelocity(ProjectileHit proj, out float distTravelled)
        {
            distTravelled = 0f;
            MoveTransform mv = ProjMoveRef != null
                ? ProjMoveRef(proj)
                : (FiProjMove != null ? FiProjMove.GetValue(proj) as MoveTransform : null);

            if (mv == null)
                mv = proj.GetComponent<MoveTransform>();
            if (mv == null)
                return Vector2.zero;

            distTravelled = mv.distanceTravelled;
            return mv.velocity / 1.176f;
        }

        private static int GetWallLayerMask(CharacterData data)
        {
            if (FiCharGroundMask != null && FiCharGroundMask.GetValue(data) is LayerMask lm && lm.value != 0)
                return lm.value;

            int mask = LayerMask.GetMask("Default", "Ground", "Map", "Wall");
            return mask != 0 ? mask : ~(1 << 2);
        }

        private static bool IsTerrainCollider(Collider2D col)
        {
            if (col == null || col.isTrigger) return false;
            Transform root = col.transform.root;
            if (root.GetComponent<Player>() != null || root.GetComponent<SpawnedAttack>() != null)
                return false;
            if (col.GetComponentInParent<Player>() != null || col.GetComponentInParent<SpawnedAttack>() != null)
                return false;
            return true;
        }

        private static bool HasTerrainLineOfSight(Vector2 from, Vector2 to, int mask)
        {
            int count = Physics2D.LinecastNonAlloc(from, to, _rayHits, mask);
            int n = Mathf.Min(count, _rayHits.Length);
            for (int i = 0; i < n; i++)
            {
                if (IsTerrainCollider(_rayHits[i].collider))
                    return false;
            }
            return true;
        }

        private static float CastTerrainRay(Vector2 origin, Vector2 dir, float maxDist, int mask)
        {
            int count = Physics2D.RaycastNonAlloc(origin, dir, _rayHits, maxDist, mask);
            int n = Mathf.Min(count, _rayHits.Length);
            float bestDist = maxDist;
            for (int i = 0; i < n; i++)
            {
                RaycastHit2D hit = _rayHits[i];
                if (IsTerrainCollider(hit.collider) && hit.distance < bestDist)
                    bestDist = hit.distance;
            }
            return bestDist;
        }
    }
}
