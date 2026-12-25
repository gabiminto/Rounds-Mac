using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RoundsScriptedBot
{
    internal struct WeaponBuildProfile
    {
        public float BulletSpeedSim;
        public float BulletGravitySim;
        public float BulletLaunchLiftSim;
        public float BulletDrag;
        public float EffectiveRange;
        public float PreferredRange;
        public float SafeMinFireDist;
        public float ExplosionRadius;
        public float DamagePerShot;
        public float ReloadSeconds;
        public float AttackCooldown;
        public int MaxAmmo;
        public int ProjectilesPerShot;
        public int ReflectCount;
        public bool UseCharge;
        public bool DontAllowAutoFire;
        public bool IgnoreWalls;
        public bool Unblockable;
        public bool HasRemote;
        public bool HasHoming;
        public bool HasEmpower;
        public bool HasBlockAttack;
        public bool HasSawOrCloseAura;
        public bool HasShieldsUpOrRefresh;
        public bool IsCloseRangeBuild;
        public bool IsSniperLaserBuild;
        public bool SelfBlastDanger;
        public string SummaryTag;
    }

    internal struct ProjectileThreat
    {
        public Vector2 PosSim;
        public Vector2 VelSim;
        public float GravitySim;
        public float MinApproachDist;
        public float ImpactEta;
        public float Damage;
        public float SplashRadius;
        public bool Unblockable;
        public int BestDodgeX;
        public int BestDodgeVertical;
        public bool IsActionableNow;
    }

    internal struct DelayedEnemyState
    {
        public Vector2 PosSim;
        public Vector2 VelSim;
        public bool Blocking;
        public bool Reloading;
        public float BlockCdRem;
        public float AmmoFrac;
        public float HpFrac;
        public bool HasLoS;
        public float Timestamp;
    }

    internal struct WorldSnapshot
    {
        public float SimClock;

        public Vector2 SelfPosSim;
        public Vector2 SelfVelSim;
        public Vector2 MuzzlePosSim;
        public float BodyRadius;
        public float SelfHpFrac;
        public bool SelfGrounded;
        public float SelfSinceGrounded;
        public bool SelfIsWallGrab;
        public Vector2 SelfWallNormalSim;
        public float SelfSinceJump;
        public int SelfJumpsLeft;
        public int SelfMaxJumps;
        public float SelfAmmoFrac;
        public int SelfCurrentAmmo;
        public bool SelfReloading;
        public bool SelfBlocking;
        public float SelfSinceBlock;
        public bool SelfJustWhiffedBlock;
        public float SelfBlockCdRem;
        public bool SelfBlockReady;
        public bool SelfEmpowered;
        public float SelfCurrentCharge;
        public WeaponBuildProfile SelfWeapon;

        public DelayedEnemyState Opp;
        public WeaponBuildProfile OppWeapon;
        public float DistToOpp;
        public bool OppBlockReady;
        public float TimeSinceOppLastShot;
        public float EstimatedOppCadenceSec;
        public bool DirectLineOfSightNow;

        public float GroundDist;
        public bool HasFloorBelow;
        public bool HasFloorAheadLeft;
        public bool HasFloorAheadRight;
        public float LeftWallDist;
        public float RightWallDist;
        public bool CanWallJumpLeft;
        public bool CanWallJumpRight;
        public float RoofDist;
        public bool HasOverheadRoof;
        public int OverhangEscapeDir;
        public float OverhangEdgeDist;

        public Vector2 BestSafeFloorPos;
        public bool HasNearbyCover;
        public Vector2 BestCoverPos;
        public Vector2 BestPeekPos;
        public bool HasHighGround;
        public Vector2 BestHighGroundPos;

        public float NearestHazardDist;
        public Vector2 HazardPushDirSim;
        public bool HasIncomingCrate;
        public float CrateImpactEta;
        public int CrateDodgeDirX;
        public bool CanParryCrateNow;

        public int ThreatCount;
        public ProjectileThreat TopThreat;
        public ProjectileThreat SecondThreat;
        public float TotalThreatDamage;

        public bool HasOwnRemote;
        public Vector2 OwnRemotePosSim;
        public Vector2 OwnRemoteVelSim;
    }

    internal sealed class BotWorldSensor
    {
        public const float ArenaW = 71.12f;
        public const float ArenaH = 40.0f;
        public const float RoundsTimeScale = 0.85f;
        public const float BaseBulletSpeedFactor = 50.0f * RoundsTimeScale;
        public const float BaseBulletGravityFactor = 100.0f * RoundsTimeScale * RoundsTimeScale;
        public const float BaseBulletLiftSim = 5.0f * RoundsTimeScale;

        private const int RingSize = 32;
        private const int MaxTrackedProjectiles = 96;
        private const int MaxCachedHazards = 32;
        private const int MaxCachedDynBodies = 48;
        private const int MaxSurfaceNodes = 24;

        private static readonly float[] OverhangProbeOffsets = { 1.6f, 3.2f, 5.0f, 7.2f, 9.8f, 12.6f, 15.6f };
        private static readonly float[] AnchorScanOffsets = { -14f, -10f, -6.8f, -4.2f, -2.0f, 0f, 2.0f, 4.2f, 6.8f, 10f, 14f };

        private static readonly AccessTools.FieldRef<PlayerVelocity, Vector2> VelRef =
            TryCreateFieldRef<PlayerVelocity, Vector2>("velocity");
        private static readonly AccessTools.FieldRef<Gun, GunAmmo> GunAmmoRef =
            TryCreateFieldRef<Gun, GunAmmo>("gunAmmo");
        private static readonly AccessTools.FieldRef<GunAmmo, int> CurrentAmmoRef =
            TryCreateFieldRef<GunAmmo, int>("currentAmmo");
        private static readonly AccessTools.FieldRef<ProjectileHit, MoveTransform> ProjMoveRef =
            TryCreateFieldRef<ProjectileHit, MoveTransform>("move");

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

        private struct CachedHazard
        {
            public GameObject Go;
            public Transform Tr;
            public Collider2D Col;
            public bool IsKill;
        }

        private struct CachedDynBody
        {
            public GameObject Go;
            public Collider2D Col;
            public Rigidbody2D Rb;
            public bool HasJoint;
        }

        private struct ProjectileBirth
        {
            public int InstanceId;
            public float SpawnClock;
            public bool WasExpectedPeekOrClose;
        }

        private struct SurfaceNode
        {
            public Vector2 PosSim;
            public bool BlocksOppLos;
            public bool HasAdjacentPeekLos;
            public Vector2 PeekPosSim;
        }

        private readonly RaycastHit2D[] _castHits = new RaycastHit2D[16];
        private readonly DelayedEnemyState[] _enemyRing = new DelayedEnemyState[RingSize];
        private int _ringWriteIdx;
        private bool _ringPrimed;

        private readonly ProjectileHit[] _activeProjectiles = new ProjectileHit[MaxTrackedProjectiles];
        private int _activeProjCount;
        private readonly ProjectileBirth[] _projBirths = new ProjectileBirth[64];
        private int _projBirthCursor;
        private float _fallbackProjScanClock = -10f;

        private UnityEngine.Object _cachedMapObj;
        private readonly CachedHazard[] _hazards = new CachedHazard[MaxCachedHazards];
        private int _hazardCount;
        private readonly CachedDynBody[] _dynBodies = new CachedDynBody[MaxCachedDynBodies];
        private int _dynBodyCount;

        private CharacterData _cachedSelfData;
        private uint _cachedSelfBuildHash;
        private WeaponBuildProfile _cachedSelfProfile;

        private CharacterData _cachedOppData;
        private uint _cachedOppBuildHash;
        private WeaponBuildProfile _cachedOppProfile;

        private readonly SurfaceNode[] _surfaceNodes = new SurfaceNode[MaxSurfaceNodes];
        private float _nextAnchorScanClock;
        private Vector2 _cachedSafeFloorPos = new Vector2(ArenaW * 0.5f, 22f);
        private bool _cachedHasCover;
        private Vector2 _cachedCoverPos;
        private Vector2 _cachedPeekPos;
        private bool _cachedHasHighGround;
        private Vector2 _cachedHighGroundPos;

        private float _simClock;
        private float _lastOppShotClock = -10f;
        private float _oppCadenceEma = 0.65f;
        private bool _selfBlockConsumedThreat;
        private float _prevSelfSinceBlock = 99f;

        public float ArenaWidth { get; private set; } = ArenaW;
        public float ArenaHeight { get; private set; } = ArenaH;
        public float ArenaMinX { get; private set; } = -ArenaW * 0.5f;
        public float ArenaMaxY { get; private set; } = ArenaH * 0.5f;
        public int WallLayerMask { get; private set; } = ~(1 << 2);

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

        public void ResetRound()
        {
            _ringWriteIdx = 0;
            _ringPrimed = false;
            _activeProjCount = 0;
            _nextAnchorScanClock = 0f;
            _selfBlockConsumedThreat = false;
            _prevSelfSinceBlock = 99f;
            _lastOppShotClock = _simClock - 5f;
        }

        public void ResetMatch()
        {
            ResetRound();
            _cachedMapObj = null;
            _hazardCount = 0;
            _dynBodyCount = 0;
            _cachedSelfData = null;
            _cachedOppData = null;
            _simClock = 0f;
            _oppCadenceEma = 0.65f;
        }

        public void RegisterProjectile(ProjectileHit proj)
        {
            if (proj == null)
                return;

            if (_activeProjCount >= _activeProjectiles.Length)
                CompactProjectiles();

            if (_activeProjCount < _activeProjectiles.Length)
                _activeProjectiles[_activeProjCount++] = proj;

            RecordProjectileBirth(proj);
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

        public static Vector2 SimToUnityVec(Vector2 v)
        {
            return new Vector2(v.x, -v.y);
        }

        public void Capture(Player bot, Player opp, float reactionDelaySec, float dt, out WorldSnapshot snap)
        {
            snap = default;
            CharacterData bd = bot != null ? bot.data : null;
            CharacterData od = opp != null ? opp.data : null;
            if (bd == null || od == null)
                return;

            _simClock += Mathf.Clamp(dt, 0.0005f, 0.08f);
            snap.SimClock = _simClock;

            UpdateArenaBounds();
            WallLayerMask = ResolveWallLayerMask(bd);
            RefreshMapCacheIfChanged();

            Gun selfGun = ResolveGun(bot, bd);
            Gun oppGun = ResolveGun(opp, od);
            snap.SelfWeapon = GetBuildProfile(bd, selfGun, isSelf: true);
            snap.OppWeapon = GetBuildProfile(od, oppGun, isSelf: false);

            FillSelfProprioception(bot, bd, selfGun, ref snap);
            RecordAndSampleDelayedEnemy(opp, od, oppGun, reactionDelaySec, ref snap);
            ScanBodySweptEnvironment(bot.transform.position, ref snap);
            ScanHazardsAndCrates(bot.transform.position, ref snap);

            if (_simClock >= _nextAnchorScanClock)
            {
                _nextAnchorScanClock = _simClock + 0.068f;
                RefreshTacticalSurfaceAnchors(in snap);
            }

            snap.BestSafeFloorPos = _cachedSafeFloorPos;
            snap.HasNearbyCover = _cachedHasCover;
            snap.BestCoverPos = _cachedCoverPos;
            snap.BestPeekPos = _cachedPeekPos;
            snap.HasHighGround = _cachedHasHighGround;
            snap.BestHighGroundPos = _cachedHighGroundPos;

            ScanActiveProjectiles(bot, opp, reactionDelaySec, ref snap);
            UpdateWhiffedBlockState(bd.block, ref snap);
        }

        public bool HasLineOfSightSim(Vector2 fromSim, Vector2 toSim)
        {
            Vector2 uFrom = SimToUnityPos(fromSim.x, fromSim.y);
            Vector2 uTo = SimToUnityPos(toSim.x, toSim.y);
            int count = Physics2D.LinecastNonAlloc(uFrom, uTo, _castHits, WallLayerMask);
            int n = Mathf.Min(count, _castHits.Length);
            for (int i = 0; i < n; i++)
            {
                Collider2D col = _castHits[i].collider;
                if (IsSolidTerrainOrBlockCollider(col, ignoreFastFallingCrates: false))
                    return false;
            }
            return true;
        }

        public bool SweepBarrelClearanceSim(Vector2 fromSim, Vector2 dirSim, float radius, float maxDist, out float hitDist)
        {
            hitDist = maxDist;
            if (maxDist <= 0.05f || dirSim.sqrMagnitude < 1e-6f)
                return true;

            Vector2 uFrom = SimToUnityPos(fromSim.x, fromSim.y);
            Vector2 uDir = SimToUnityVec(dirSim).normalized;
            int count = Physics2D.CircleCastNonAlloc(uFrom, Mathf.Max(0.08f, radius), uDir, _castHits, maxDist, WallLayerMask);
            int n = Mathf.Min(count, _castHits.Length);
            float best = maxDist + 1f;

            for (int i = 0; i < n; i++)
            {
                RaycastHit2D hit = _castHits[i];
                if (hit.distance <= 0.04f)
                    continue;
                if (!IsSolidTerrainOrBlockCollider(hit.collider, ignoreFastFallingCrates: false))
                    continue;
                if (hit.distance < best)
                    best = hit.distance;
            }

            if (best <= maxDist)
            {
                hitDist = best;
                return false;
            }
            return true;
        }

        public bool RaycastTerrainSim(
            Vector2 originSim,
            Vector2 dirSim,
            float maxDist,
            out Vector2 hitPointSim,
            out Vector2 hitNormalSim,
            out float hitDist)
        {
            hitPointSim = Vector2.zero;
            hitNormalSim = Vector2.zero;
            hitDist = maxDist;

            if (dirSim.sqrMagnitude < 1e-6f)
                return false;

            Vector2 uOrigin = SimToUnityPos(originSim.x, originSim.y);
            Vector2 uDir = SimToUnityVec(dirSim).normalized;
            int count = Physics2D.RaycastNonAlloc(uOrigin, uDir, _castHits, maxDist, WallLayerMask);
            int n = Mathf.Min(count, _castHits.Length);
            float bestDist = maxDist + 1f;
            int bestIdx = -1;

            for (int i = 0; i < n; i++)
            {
                RaycastHit2D h = _castHits[i];
                if (h.distance <= 0.03f)
                    continue;
                if (!IsSolidTerrainOrBlockCollider(h.collider, ignoreFastFallingCrates: false))
                    continue;
                if (h.distance < bestDist)
                {
                    bestDist = h.distance;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0)
                return false;

            hitPointSim = UnityToSimPos(_castHits[bestIdx].point);
            hitNormalSim = UnityToSimVec(_castHits[bestIdx].normal);
            hitDist = bestDist;
            return true;
        }

        private void UpdateArenaBounds()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.orthographic && cam.orthographicSize > 1f)
            {
                float h = cam.orthographicSize * 2f;
                float w = h * (ArenaW / ArenaH);
                Vector3 c = cam.transform.position;
                ArenaWidth = w;
                ArenaHeight = h;
                ArenaMinX = c.x - w * 0.5f;
                ArenaMaxY = c.y + h * 0.5f;
                return;
            }

            ArenaWidth = ArenaW;
            ArenaHeight = ArenaH;
            ArenaMinX = -ArenaW * 0.5f;
            ArenaMaxY = ArenaH * 0.5f;
        }

        private void FillSelfProprioception(Player bot, CharacterData bd, Gun selfGun, ref WorldSnapshot snap)
        {
            Vector3 uPos = bot.transform.position;
            snap.SelfPosSim = UnityToSimPos(uPos);
            snap.SelfVelSim = UnityToSimVec(ReadPlayerWorldVelocity(bd));

            if (selfGun != null && selfGun.shootPosition != null)
            {
                Vector2 rawMuzzle = UnityToSimPos(selfGun.shootPosition.position);
                snap.MuzzlePosSim = (rawMuzzle - snap.SelfPosSim).sqrMagnitude <= 9.0f ? rawMuzzle : snap.SelfPosSim;
            }
            else
            {
                snap.MuzzlePosSim = snap.SelfPosSim;
            }

            float sizeMult = bd.stats != null ? Mathf.Clamp(bd.stats.sizeMultiplier, 0.65f, 2.6f) : 1f;
            float colRadius = bd.mainCol != null ? bd.mainCol.bounds.extents.x : 0.53f * sizeMult;
            snap.BodyRadius = Mathf.Clamp(colRadius, 0.40f, 1.45f);

            snap.SelfHpFrac = Mathf.Clamp01(bd.health / Mathf.Max(1f, bd.MaxHealth));
            snap.SelfGrounded = bd.isGrounded;
            snap.SelfSinceGrounded = bd.sinceGrounded;
            snap.SelfIsWallGrab = bd.isWallGrab || bd.sinceWallGrab < 0.09f;
            snap.SelfWallNormalSim = UnityToSimVec(bd.wallNormal);
            snap.SelfSinceJump = bd.sinceJump;
            snap.SelfJumpsLeft = bd.currentJumps;
            snap.SelfMaxJumps = Mathf.Max(1, bd.jumps);

            ReadAmmoState(selfGun, out snap.SelfCurrentAmmo, out int maxAmmo, out snap.SelfReloading);
            snap.SelfAmmoFrac = maxAmmo > 0 ? Mathf.Clamp01((float)snap.SelfCurrentAmmo / maxAmmo) : 1f;
            snap.SelfCurrentCharge = selfGun != null ? Mathf.Clamp01(selfGun.currentCharge) : 0f;

            Block blk = bd.block;
            snap.SelfBlocking = blk != null && blk.IsBlocking();
            snap.SelfSinceBlock = blk != null ? blk.sinceBlock : 99f;
            snap.SelfBlockCdRem = ReadBlockCdRemaining(blk);
            snap.SelfBlockReady = blk != null && !blk.IsOnCD();
            snap.SelfEmpowered = snap.SelfWeapon.HasEmpower && snap.SelfSinceBlock >= 0f && snap.SelfSinceBlock < 2.8f;
        }

        private void RecordAndSampleDelayedEnemy(
            Player opp,
            CharacterData od,
            Gun oppGun,
            float reactionDelaySec,
            ref WorldSnapshot snap)
        {
            Vector2 oppPosNow = UnityToSimPos(opp.transform.position);
            bool losNow = HasLineOfSightSim(snap.SelfPosSim, oppPosNow);
            snap.DirectLineOfSightNow = losNow;

            ReadAmmoState(oppGun, out int oppCurAmmo, out int oppMaxAmmo, out bool oppReloading);
            DelayedEnemyState sample = new DelayedEnemyState
            {
                PosSim = oppPosNow,
                VelSim = UnityToSimVec(ReadPlayerWorldVelocity(od)),
                Blocking = od.block != null && od.block.IsBlocking(),
                Reloading = oppReloading,
                BlockCdRem = ReadBlockCdRemaining(od.block),
                AmmoFrac = oppMaxAmmo > 0 ? Mathf.Clamp01((float)oppCurAmmo / oppMaxAmmo) : 1f,
                HpFrac = Mathf.Clamp01(od.health / Mathf.Max(1f, od.MaxHealth)),
                HasLoS = losNow,
                Timestamp = _simClock
            };

            int writeSlot = _ringWriteIdx & (RingSize - 1);
            _enemyRing[writeSlot] = sample;
            if (!_ringPrimed)
            {
                for (int i = 0; i < RingSize; i++)
                    _enemyRing[i] = sample;
                _ringPrimed = true;
            }
            _ringWriteIdx++;

            float targetTime = _simClock - Mathf.Clamp(reactionDelaySec, 0.05f, 0.32f);
            int latest = _ringWriteIdx - 1;
            DelayedEnemyState chosen = _enemyRing[latest & (RingSize - 1)];

            for (int back = 0; back < RingSize; back++)
            {
                DelayedEnemyState cand = _enemyRing[(latest - back) & (RingSize - 1)];
                chosen = cand;
                if (cand.Timestamp <= targetTime)
                    break;
            }

            snap.Opp = chosen;
            snap.DistToOpp = Vector2.Distance(snap.SelfPosSim, chosen.PosSim);
            snap.OppBlockReady = chosen.BlockCdRem <= 0.05f;
            snap.TimeSinceOppLastShot = Mathf.Max(0f, _simClock - _lastOppShotClock);
            snap.EstimatedOppCadenceSec = Mathf.Max(0.18f, _oppCadenceEma);
        }

        private void ScanBodySweptEnvironment(Vector2 botUnity, ref WorldSnapshot snap)
        {
            float sweepR = Mathf.Clamp(snap.BodyRadius * 0.82f, 0.32f, 1.15f);
            Vector2 horizOrigin = snap.SelfGrounded ? botUnity + new Vector2(0f, 0.10f) : botUnity;

            snap.GroundDist = SweepDirectionUnity(botUnity, sweepR, Vector2.down, 22f, minNormalDot: 0.35f, ignoreFallingCrates: true);
            snap.HasFloorBelow = snap.GroundDist < 19f && (snap.SelfPosSim.y + snap.GroundDist) < 38.4f;

            snap.LeftWallDist = SweepDirectionUnity(horizOrigin, sweepR, Vector2.left, 16f, minNormalDot: 0.38f, ignoreFallingCrates: true);
            snap.RightWallDist = SweepDirectionUnity(horizOrigin, sweepR, Vector2.right, 16f, minNormalDot: 0.38f, ignoreFallingCrates: true);

            snap.CanWallJumpLeft = snap.LeftWallDist < 1.35f || (snap.SelfIsWallGrab && snap.SelfWallNormalSim.x > 0.3f);
            snap.CanWallJumpRight = snap.RightWallDist < 1.35f || (snap.SelfIsWallGrab && snap.SelfWallNormalSim.x < -0.3f);

            float leftLedgeDrop = RaycastFloorDropUnity(botUnity + new Vector2(-2.15f, 0.4f), 14f);
            float rightLedgeDrop = RaycastFloorDropUnity(botUnity + new Vector2(2.15f, 0.4f), 14f);
            snap.HasFloorAheadLeft = leftLedgeDrop < 12.5f && (snap.SelfPosSim.y + leftLedgeDrop) < 38.0f;
            snap.HasFloorAheadRight = rightLedgeDrop < 12.5f && (snap.SelfPosSim.y + rightLedgeDrop) < 38.0f;

            float roofCheckDist = snap.SelfPosSim.y > 26.0f ? 16.5f : 11.5f;
            snap.RoofDist = SweepDirectionUnity(botUnity, sweepR * 0.9f, Vector2.up, roofCheckDist, minNormalDot: 0.32f, ignoreFallingCrates: false);
            snap.HasOverheadRoof = snap.RoofDist < roofCheckDist - 0.1f;

            if (snap.HasOverheadRoof)
            {
                ComputeOverhangEscapeDirection(botUnity, sweepR * 0.75f, roofCheckDist, out snap.OverhangEscapeDir, out snap.OverhangEdgeDist);
            }
            else
            {
                snap.OverhangEscapeDir = snap.SelfPosSim.x < ArenaW * 0.5f ? 1 : -1;
                snap.OverhangEdgeDist = 0f;
            }
        }

        private void ComputeOverhangEscapeDirection(
            Vector2 botUnity,
            float probeRadius,
            float skyHeight,
            out int escapeDir,
            out float edgeDist)
        {
            float leftClearDist = 99f;
            float rightClearDist = 99f;
            float simX = UnityToSimPos(botUnity).x;

            float maxLeftReach = Mathf.Min(16.5f, Mathf.Max(0f, simX - 5.2f));
            float maxRightReach = Mathf.Min(16.5f, Mathf.Max(0f, (ArenaW - 5.2f) - simX));

            float leftWallBlock = SweepDirectionUnity(botUnity, probeRadius, Vector2.left, maxLeftReach, minNormalDot: 0.45f, ignoreFallingCrates: true);
            float rightWallBlock = SweepDirectionUnity(botUnity, probeRadius, Vector2.right, maxRightReach, minNormalDot: 0.45f, ignoreFallingCrates: true);

            for (int i = 0; i < OverhangProbeOffsets.Length; i++)
            {
                float d = OverhangProbeOffsets[i];
                if (leftClearDist > 90f && d <= leftWallBlock + 0.6f && d <= maxLeftReach)
                {
                    float upHit = SweepDirectionUnity(botUnity + new Vector2(-d, 0.2f), probeRadius, Vector2.up, skyHeight, minNormalDot: 0.30f, ignoreFallingCrates: false);
                    if (upHit >= skyHeight - 0.25f)
                        leftClearDist = d;
                }

                if (rightClearDist > 90f && d <= rightWallBlock + 0.6f && d <= maxRightReach)
                {
                    float upHit = SweepDirectionUnity(botUnity + new Vector2(d, 0.2f), probeRadius, Vector2.up, skyHeight, minNormalDot: 0.30f, ignoreFallingCrates: false);
                    if (upHit >= skyHeight - 0.25f)
                        rightClearDist = d;
                }

                if (leftClearDist < 90f && rightClearDist < 90f)
                    break;
            }

            // Slight bias toward arena center so edge platforms don't lure the bot toward OOB
            float centerBiasLeft = simX > ArenaW * 0.54f ? -0.9f : (simX < 14f ? 3.5f : 0f);
            float centerBiasRight = simX < ArenaW * 0.46f ? -0.9f : (simX > ArenaW - 14f ? 3.5f : 0f);

            float leftScore = leftClearDist + centerBiasLeft;
            float rightScore = rightClearDist + centerBiasRight;

            if (leftClearDist > 90f && rightClearDist > 90f)
            {
                escapeDir = rightWallBlock >= leftWallBlock ? (simX < ArenaW - 12f ? 1 : -1) : (simX > 12f ? -1 : 1);
                edgeDist = 8.0f;
                return;
            }

            if (leftScore <= rightScore)
            {
                escapeDir = -1;
                edgeDist = leftClearDist;
            }
            else
            {
                escapeDir = 1;
                edgeDist = rightClearDist;
            }
        }

        private void ScanHazardsAndCrates(Vector2 botUnity, ref WorldSnapshot snap)
        {
            snap.NearestHazardDist = 99f;
            snap.HazardPushDirSim = Vector2.zero;

            for (int i = 0; i < _hazardCount; i++)
            {
                CachedHazard hz = _hazards[i];
                if (hz.Go == null || !hz.Go.activeInHierarchy)
                    continue;

                Vector2 closestUnity = GetExactColliderClosestPoint(hz.Col, hz.Tr, botUnity);
                Vector2 diffUnity = botUnity - closestUnity;
                float dist = diffUnity.magnitude;
                float effectiveDist = hz.IsKill ? dist - 0.35f : dist;

                if (effectiveDist < snap.NearestHazardDist)
                {
                    snap.NearestHazardDist = Mathf.Max(0f, dist);
                    Vector2 pushUnity = dist > 0.02f ? (diffUnity / dist) : (Vector2)(botUnity - (Vector2)hz.Tr.position).normalized;
                    snap.HazardPushDirSim = UnityToSimVec(pushUnity);
                }
            }

            snap.HasIncomingCrate = false;
            snap.CrateImpactEta = 99f;
            snap.CrateDodgeDirX = 0;
            snap.CanParryCrateNow = false;

            for (int i = 0; i < _dynBodyCount; i++)
            {
                CachedDynBody db = _dynBodies[i];
                if (db.Go == null || !db.Go.activeInHierarchy || db.Rb == null)
                    continue;

                Vector2 rbVelSim = UnityToSimVec(db.Rb.velocity * RoundsTimeScale);
                float speed = rbVelSim.magnitude;
                if (speed < 4.2f)
                    continue;

                Vector2 cratePosSim = UnityToSimPos(db.Col != null ? db.Col.bounds.center : db.Go.transform.position);
                Vector2 toBot = snap.SelfPosSim - cratePosSim;
                float dist = toBot.magnitude;
                if (dist > 7.5f || dist < 0.05f)
                    continue;

                float closingSpeed = Vector2.Dot(rbVelSim, toBot / dist);
                if (closingSpeed < 3.6f)
                    continue;

                Vector2 closestUnity = GetExactColliderClosestPoint(db.Col, db.Go.transform, botUnity);
                float surfaceDist = Vector2.Distance(botUnity, closestUnity) - snap.BodyRadius;
                float eta = Mathf.Max(0.01f, surfaceDist / closingSpeed);

                if (eta < snap.CrateImpactEta && eta < 0.55f)
                {
                    snap.HasIncomingCrate = true;
                    snap.CrateImpactEta = eta;
                    snap.CrateDodgeDirX = toBot.x >= 0f ? (snap.SelfPosSim.x < ArenaW - 8f ? 1 : -1) : (snap.SelfPosSim.x > 8f ? -1 : 1);
                    snap.CanParryCrateNow = !db.HasJoint && eta <= 0.14f && surfaceDist < 1.35f;
                }
            }
        }

        private void RefreshTacticalSurfaceAnchors(in WorldSnapshot snap)
        {
            int nodeCount = 0;
            float topSimY = Mathf.Clamp(Mathf.Min(snap.SelfPosSim.y, snap.Opp.PosSim.y) - 9.0f, 2.0f, 30.0f);
            float bodyStandOffset = snap.BodyRadius + 0.12f;

            for (int i = 0; i < AnchorScanOffsets.Length && nodeCount < MaxSurfaceNodes; i++)
            {
                float sampleSimX = Mathf.Clamp(snap.SelfPosSim.x + AnchorScanOffsets[i], 5.8f, ArenaW - 5.8f);
                Vector2 uStart = SimToUnityPos(sampleSimX, topSimY);
                int hits = Physics2D.RaycastNonAlloc(uStart, Vector2.down, _castHits, 36f, WallLayerMask);
                int n = Mathf.Min(hits, _castHits.Length);

                for (int h = 0; h < n && nodeCount < MaxSurfaceNodes; h++)
                {
                    RaycastHit2D hit = _castHits[h];
                    if (hit.distance <= 0.1f || hit.normal.y < 0.52f)
                        continue;
                    if (!IsSolidTerrainOrBlockCollider(hit.collider, ignoreFastFallingCrates: true))
                        continue;

                    Vector2 hitSim = UnityToSimPos(hit.point);
                    if (hitSim.y > 37.2f || hitSim.y < 4.0f)
                        continue;

                    Vector2 standSim = new Vector2(hitSim.x, hitSim.y - bodyStandOffset);
                    if (IsNearHazardSim(standSim, 2.4f))
                        continue;

                    // Verify player body headroom above the surface
                    Vector2 standUnity = SimToUnityPos(standSim.x, standSim.y);
                    float headroom = SweepDirectionUnity(standUnity, snap.BodyRadius * 0.75f, Vector2.up, 1.8f, minNormalDot: 0.30f, ignoreFallingCrates: false);
                    if (headroom < 1.15f)
                        continue;

                    bool duplicate = false;
                    for (int k = 0; k < nodeCount; k++)
                    {
                        if ((_surfaceNodes[k].PosSim - standSim).sqrMagnitude < 2.2f)
                        {
                            duplicate = true;
                            break;
                        }
                    }
                    if (duplicate)
                        continue;

                    bool hasLos = HasLineOfSightSim(standSim, snap.Opp.PosSim);
                    bool adjLos = false;
                    Vector2 peekPos = standSim;
                    if (!hasLos)
                    {
                        float towardOpp = snap.Opp.PosSim.x >= standSim.x ? 1f : -1f;
                        Vector2 candPeek = new Vector2(Mathf.Clamp(standSim.x + towardOpp * 3.0f, 6f, ArenaW - 6f), standSim.y);
                        if (HasLineOfSightSim(candPeek, snap.Opp.PosSim))
                        {
                            adjLos = true;
                            peekPos = candPeek;
                        }
                        else
                        {
                            Vector2 highPeek = new Vector2(standSim.x, Mathf.Max(4f, standSim.y - 2.6f));
                            if (HasLineOfSightSim(highPeek, snap.Opp.PosSim))
                            {
                                adjLos = true;
                                peekPos = highPeek;
                            }
                        }
                    }

                    _surfaceNodes[nodeCount++] = new SurfaceNode
                    {
                        PosSim = standSim,
                        BlocksOppLos = !hasLos,
                        HasAdjacentPeekLos = adjLos,
                        PeekPosSim = peekPos
                    };
                }
            }

            SelectBestAnchorsFromNodes(nodeCount, in snap);
        }

        private void SelectBestAnchorsFromNodes(int nodeCount, in WorldSnapshot snap)
        {
            _cachedHasCover = false;
            _cachedHasHighGround = false;

            float bestSafeScore = float.NegativeInfinity;
            float bestCoverScore = float.NegativeInfinity;
            float bestHighScore = float.NegativeInfinity;

            for (int i = 0; i < nodeCount; i++)
            {
                SurfaceNode node = _surfaceNodes[i];
                float distSelf = Vector2.Distance(node.PosSim, snap.SelfPosSim);
                float distOpp = Vector2.Distance(node.PosSim, snap.Opp.PosSim);
                float centerPenalty = Mathf.Abs(node.PosSim.x - ArenaW * 0.5f) * 0.04f;
                float depthPenalty = Mathf.Max(0f, node.PosSim.y - 28f) * 0.35f;

                float safeScore = 10f - distSelf * 0.32f - centerPenalty - depthPenalty;
                if (safeScore > bestSafeScore)
                {
                    bestSafeScore = safeScore;
                    _cachedSafeFloorPos = node.PosSim;
                }

                if (node.BlocksOppLos && distOpp > 5.5f)
                {
                    float coverScore = 8f - distSelf * 0.25f + (node.HasAdjacentPeekLos ? 2.4f : 0f) - depthPenalty;
                    if (coverScore > bestCoverScore)
                    {
                        bestCoverScore = coverScore;
                        _cachedHasCover = true;
                        _cachedCoverPos = node.PosSim;
                        _cachedPeekPos = node.HasAdjacentPeekLos ? node.PeekPosSim : node.PosSim;
                    }
                }

                if (node.PosSim.y < snap.Opp.PosSim.y - 1.4f || node.PosSim.y < snap.SelfPosSim.y - 2.0f)
                {
                    float heightGain = Mathf.Clamp((snap.Opp.PosSim.y - node.PosSim.y) * 0.28f, -1f, 4.5f);
                    float rangeFit = 1.6f - Mathf.Abs(distOpp - snap.SelfWeapon.PreferredRange) * 0.08f;
                    float highScore = heightGain + rangeFit - distSelf * 0.16f - centerPenalty;
                    if (highScore > bestHighScore)
                    {
                        bestHighScore = highScore;
                        _cachedHasHighGround = true;
                        _cachedHighGroundPos = node.PosSim;
                    }
                }
            }

            if (nodeCount == 0)
            {
                _cachedSafeFloorPos = new Vector2(Mathf.Clamp(snap.SelfPosSim.x, 12f, ArenaW - 12f), 22f);
            }
        }

        private void ScanActiveProjectiles(Player bot, Player opp, float reactionDelaySec, ref WorldSnapshot snap)
        {
            if (_activeProjCount == 0 && _simClock - _fallbackProjScanClock >= 1.5f)
            {
                _fallbackProjScanClock = _simClock;
                ProjectileHit[] existing = UnityEngine.Object.FindObjectsOfType<ProjectileHit>();
                for (int k = 0; k < existing.Length; k++)
                    RegisterProjectile(existing[k]);
            }

            snap.ThreatCount = 0;
            snap.TotalThreatDamage = 0f;
            snap.HasOwnRemote = false;

            float bestRemoteDistSq = float.PositiveInfinity;
            float bestThreatScore = float.NegativeInfinity;
            float secondThreatScore = float.NegativeInfinity;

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

                Vector2 bPosSim = UnityToSimPos(proj.transform.position);
                Vector2 bVelSim = ReadBulletWorldVelocitySim(proj, out float bGravitySim);

                if (proj.ownPlayer == opp)
                {
                    if (EvaluateEnemyBulletThreat(proj, bPosSim, bVelSim, bGravitySim, reactionDelaySec, in snap, out ProjectileThreat threat, out float score))
                    {
                        snap.ThreatCount++;
                        snap.TotalThreatDamage += threat.Damage;

                        if (score > bestThreatScore)
                        {
                            secondThreatScore = bestThreatScore;
                            snap.SecondThreat = snap.TopThreat;
                            bestThreatScore = score;
                            snap.TopThreat = threat;
                        }
                        else if (score > secondThreatScore)
                        {
                            secondThreatScore = score;
                            snap.SecondThreat = threat;
                        }
                    }
                }
                else if (proj.ownPlayer == bot && snap.SelfWeapon.HasRemote)
                {
                    float d2 = (bPosSim - snap.Opp.PosSim).sqrMagnitude;
                    if (d2 < bestRemoteDistSq)
                    {
                        bestRemoteDistSq = d2;
                        snap.HasOwnRemote = true;
                        snap.OwnRemotePosSim = bPosSim;
                        snap.OwnRemoteVelSim = bVelSim;
                    }
                }

                i++;
            }
        }

        private bool EvaluateEnemyBulletThreat(
            ProjectileHit proj,
            Vector2 bPosSim,
            Vector2 bVelSim,
            float bGravitySim,
            float reactionDelaySec,
            in WorldSnapshot snap,
            out ProjectileThreat threat,
            out float score)
        {
            threat = default;
            score = float.NegativeInfinity;

            float spd = bVelSim.magnitude;
            if (spd < 1.2f && !snap.OppWeapon.HasRemote)
                return false;

            Vector2 rel = snap.SelfPosSim - bPosSim;
            float distNow = rel.magnitude;
            if (distNow > 46f)
                return false;

            float splash = snap.OppWeapon.ExplosionRadius;
            float dangerCorridor = snap.BodyRadius + Mathf.Max(0.38f, proj.transform.localScale.x * 0.35f) + splash + 1.35f;

            // Sample curved ballistic closest approach over next 0.72s
            float minApproach = distNow;
            float bestEta = 0f;
            Vector2 closestBulletPos = bPosSim;

            const int Steps = 9;
            float maxHorizon = Mathf.Clamp(distNow / Mathf.Max(14f, spd) + 0.16f, 0.16f, 0.72f);
            for (int s = 1; s <= Steps; s++)
            {
                float t = maxHorizon * ((float)s / Steps);
                Vector2 predBullet = bPosSim + bVelSim * t + new Vector2(0f, 0.5f * bGravitySim * t * t);
                Vector2 predSelf = snap.SelfPosSim + snap.SelfVelSim * Mathf.Min(t, 0.22f);
                float d = Vector2.Distance(predBullet, predSelf);
                if (d < minApproach)
                {
                    minApproach = d;
                    bestEta = t;
                    closestBulletPos = predBullet;
                }
            }

            if (minApproach > dangerCorridor)
                return false;

            // Non-omniscient human perception gate: respect reaction delay on freshly fired bullets
            LookupProjectileBirth(proj.GetInstanceID(), out float ageSec, out bool expectedCloseOrPeek);
            float requiredAge = expectedCloseOrPeek ? reactionDelaySec * 0.45f : reactionDelaySec * 0.85f;
            bool actionable = ageSec >= requiredAge || (distNow < 5.5f && snap.DirectLineOfSightNow);

            Vector2 offsetAtIntercept = snap.SelfPosSim - closestBulletPos;
            int dodgeX;
            if (Mathf.Abs(bVelSim.y) > Mathf.Abs(bVelSim.x) * 0.65f)
            {
                dodgeX = offsetAtIntercept.x >= 0f ? 1 : -1;
            }
            else
            {
                dodgeX = snap.SelfPosSim.x < ArenaW * 0.5f ? 1 : -1;
                if (Mathf.Abs(bVelSim.x) > 4f)
                    dodgeX = offsetAtIntercept.x >= 0f ? 1 : -1;
            }

            if (snap.SelfPosSim.x < 7.5f) dodgeX = 1;
            else if (snap.SelfPosSim.x > ArenaW - 7.5f) dodgeX = -1;

            int dodgeVert = closestBulletPos.y >= snap.SelfPosSim.y - 0.35f ? -1 : 1;
            float estDamage = Mathf.Max(12f, 55f * Mathf.Max(0.2f, proj.damage));

            threat = new ProjectileThreat
            {
                PosSim = bPosSim,
                VelSim = bVelSim,
                GravitySim = bGravitySim,
                MinApproachDist = minApproach,
                ImpactEta = bestEta,
                Damage = estDamage,
                SplashRadius = splash,
                Unblockable = proj.unblockable,
                BestDodgeX = dodgeX,
                BestDodgeVertical = dodgeVert,
                IsActionableNow = actionable
            };

            score = (estDamage * 0.04f) + (dangerCorridor - minApproach) * 2.2f + (1.0f / Mathf.Max(0.04f, bestEta));
            return true;
        }

        private void UpdateWhiffedBlockState(Block selfBlock, ref WorldSnapshot snap)
        {
            if (selfBlock == null)
            {
                snap.SelfJustWhiffedBlock = false;
                return;
            }

            if (selfBlock.sinceBlock < _prevSelfSinceBlock || selfBlock.sinceBlock < 0.05f)
                _selfBlockConsumedThreat = false;

            if (selfBlock.blockedThisFrame || (snap.SelfBlocking && snap.ThreatCount > 0 && snap.TopThreat.MinApproachDist < 2.2f))
                _selfBlockConsumedThreat = true;

            _prevSelfSinceBlock = selfBlock.sinceBlock;
            snap.SelfJustWhiffedBlock = !_selfBlockConsumedThreat &&
                                        selfBlock.sinceBlock >= 0.34f &&
                                        selfBlock.sinceBlock <= 1.35f &&
                                        snap.SelfBlockCdRem > 1.1f;
        }

        private void RecordProjectileBirth(ProjectileHit proj)
        {
            int id = proj.GetInstanceID();
            bool expected = false;

            PlayerManager pm = PlayerManager.instance;
            if (pm != null && pm.players != null && pm.players.Count == 2)
            {
                Player p0 = pm.players[0];
                Player p1 = pm.players[1];
                Player bot = (p1 != null && p1.PlayerID == 1) ? p1 : p0;
                Player opp = bot == p1 ? p0 : p1;

                if (proj.ownPlayer == opp && bot != null && opp != null)
                {
                    float gap = _simClock - _lastOppShotClock;
                    if (gap > 0.08f && gap < 4.0f)
                        _oppCadenceEma = Mathf.Lerp(_oppCadenceEma, gap, 0.35f);
                    _lastOppShotClock = _simClock;

                    float dist = Vector2.Distance(bot.transform.position, opp.transform.position);
                    expected = dist < 8.5f || (_ringPrimed && _enemyRing[(_ringWriteIdx - 1) & (RingSize - 1)].HasLoS);
                }
            }

            _projBirths[_projBirthCursor & (_projBirths.Length - 1)] = new ProjectileBirth
            {
                InstanceId = id,
                SpawnClock = _simClock,
                WasExpectedPeekOrClose = expected
            };
            _projBirthCursor++;
        }

        private void LookupProjectileBirth(int instanceId, out float ageSec, out bool expected)
        {
            for (int i = 0; i < _projBirths.Length; i++)
            {
                if (_projBirths[i].InstanceId == instanceId)
                {
                    ageSec = Mathf.Max(0f, _simClock - _projBirths[i].SpawnClock);
                    expected = _projBirths[i].WasExpectedPeekOrClose;
                    return;
                }
            }

            ageSec = 0.25f;
            expected = true;
        }

        private void CompactProjectiles()
        {
            int i = 0;
            while (i < _activeProjCount)
            {
                ProjectileHit p = _activeProjectiles[i];
                if (p == null || !p.gameObject.activeInHierarchy)
                {
                    _activeProjectiles[i] = _activeProjectiles[--_activeProjCount];
                    _activeProjectiles[_activeProjCount] = null;
                    continue;
                }
                i++;
            }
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
            _hazardCount = 0;
            _dynBodyCount = 0;
            _nextAnchorScanClock = 0f;

            var seenHazards = new HashSet<GameObject>();
            DamageBox[] dmgBoxes = map.GetComponentsInChildren<DamageBox>(true);
            for (int i = 0; i < dmgBoxes.Length && _hazardCount < MaxCachedHazards; i++)
            {
                DamageBox db = dmgBoxes[i];
                if (db == null || !seenHazards.Add(db.gameObject))
                    continue;
                _hazards[_hazardCount++] = new CachedHazard
                {
                    Go = db.gameObject,
                    Tr = db.transform,
                    Col = db.GetComponent<Collider2D>(),
                    IsKill = false
                };
            }

            KillBox[] killBoxes = map.GetComponentsInChildren<KillBox>(true);
            for (int i = 0; i < killBoxes.Length && _hazardCount < MaxCachedHazards; i++)
            {
                KillBox kb = killBoxes[i];
                if (kb == null || !seenHazards.Add(kb.gameObject))
                    continue;
                _hazards[_hazardCount++] = new CachedHazard
                {
                    Go = kb.gameObject,
                    Tr = kb.transform,
                    Col = kb.GetComponent<Collider2D>(),
                    IsKill = true
                };
            }

            var seenBodies = new HashSet<GameObject>();
            Rigidbody2D[] rbs = map.GetComponentsInChildren<Rigidbody2D>(true);
            for (int i = 0; i < rbs.Length && _dynBodyCount < MaxCachedDynBodies; i++)
            {
                Rigidbody2D rb = rbs[i];
                if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic)
                    continue;
                GameObject go = rb.gameObject;
                if (seenHazards.Contains(go) || !seenBodies.Add(go))
                    continue;
                if (go.GetComponent<Player>() != null || go.GetComponent<CharacterData>() != null)
                    continue;

                _dynBodies[_dynBodyCount++] = new CachedDynBody
                {
                    Go = go,
                    Col = rb.GetComponent<Collider2D>(),
                    Rb = rb,
                    HasJoint = go.GetComponent<Joint2D>() != null
                };
            }
        }

        private WeaponBuildProfile GetBuildProfile(CharacterData data, Gun gun, bool isSelf)
        {
            uint hash = ComputeBuildSignatureHash(data, gun);
            if (isSelf)
            {
                if (ReferenceEquals(data, _cachedSelfData) && hash == _cachedSelfBuildHash)
                    return _cachedSelfProfile;

                _cachedSelfData = data;
                _cachedSelfBuildHash = hash;
                _cachedSelfProfile = BuildProfileFromComponents(data, gun);
                return _cachedSelfProfile;
            }

            if (ReferenceEquals(data, _cachedOppData) && hash == _cachedOppBuildHash)
                return _cachedOppProfile;

            _cachedOppData = data;
            _cachedOppBuildHash = hash;
            _cachedOppProfile = BuildProfileFromComponents(data, gun);
            return _cachedOppProfile;
        }

        private static uint ComputeBuildSignatureHash(CharacterData data, Gun gun)
        {
            uint h = 2166136261u;
            List<CardInfo> cards = data.currentCards;
            if (cards != null)
            {
                h = (h ^ (uint)cards.Count) * 16777619u;
                for (int i = 0; i < cards.Count; i++)
                {
                    CardInfo c = cards[i];
                    int id = c != null ? c.GetInstanceID() : 0;
                    h = (h ^ (uint)id) * 16777619u;
                }
            }

            if (gun != null)
            {
                h = (h ^ (uint)Mathf.RoundToInt(gun.projectileSpeed * 100f)) * 16777619u;
                h = (h ^ (uint)gun.reflects) * 16777619u;
                h = (h ^ (uint)gun.numberOfProjectiles) * 16777619u;
            }
            return h;
        }

        private static WeaponBuildProfile BuildProfileFromComponents(CharacterData data, Gun gun)
        {
            var p = new WeaponBuildProfile
            {
                BulletSpeedSim = BaseBulletSpeedFactor,
                BulletGravitySim = BaseBulletGravityFactor,
                BulletLaunchLiftSim = BaseBulletLiftSim,
                EffectiveRange = 30f,
                PreferredRange = 14.5f,
                SafeMinFireDist = 1.4f,
                DamagePerShot = 55f,
                ReloadSeconds = 2.0f,
                AttackCooldown = 0.30f,
                MaxAmmo = 3,
                ProjectilesPerShot = 1,
                SummaryTag = "Standard"
            };

            if (gun != null)
            {
                float simSpd = gun.projectielSimulatonSpeed > 0.05f ? gun.projectielSimulatonSpeed : 1f;
                p.BulletSpeedSim = Mathf.Clamp(BaseBulletSpeedFactor * Mathf.Max(0.25f, gun.projectileSpeed) * simSpd, 11f, 240f);
                p.BulletGravitySim = Mathf.Clamp(BaseBulletGravityFactor * Mathf.Max(0f, gun.gravity) * simSpd * simSpd, 0f, 260f);
                p.BulletLaunchLiftSim = BaseBulletLiftSim * simSpd;
                p.BulletDrag = Mathf.Max(0f, gun.drag);
                p.DamagePerShot = 55f * Mathf.Max(0.1f, gun.damage * Mathf.Max(0.2f, gun.bulletDamageMultiplier));
                p.AttackCooldown = Mathf.Clamp(gun.attackSpeed * Mathf.Max(0.1f, gun.attackSpeedMultiplier), 0.06f, 3.5f);
                p.ProjectilesPerShot = Mathf.Max(1, gun.numberOfProjectiles);
                p.ReflectCount = Mathf.Max(0, gun.reflects + gun.smartBounce);
                p.UseCharge = gun.useCharge;
                p.DontAllowAutoFire = gun.dontAllowAutoFire;
                p.IgnoreWalls = gun.ignoreWalls;
                p.Unblockable = gun.unblockable;

                GunAmmo ga = ReadGunAmmo(gun);
                if (ga != null)
                {
                    p.MaxAmmo = Mathf.Max(1, ga.maxAmmo);
                    p.ReloadSeconds = Mathf.Max(0.35f, ga.reloadTime * Mathf.Max(0.1f, ga.reloadTimeMultiplier) + ga.reloadTimeAdd);
                }
                else
                {
                    p.MaxAmmo = Mathf.Max(1, gun.ammo);
                }

                if (gun.explodeNearEnemyRange > 0.1f && gun.explodeNearEnemyDamage > 0.05f)
                    p.ExplosionRadius = Mathf.Max(p.ExplosionRadius, gun.explodeNearEnemyRange);

                InspectSpawnedObjectsArray(gun.objectsToSpawn, ref p, isBlockOrigin: false);

                if (gun.destroyBulletAfter > 0.01f && gun.destroyBulletAfter < 1.2f)
                    p.EffectiveRange = Mathf.Clamp(p.BulletSpeedSim * gun.destroyBulletAfter * 0.85f, 5.5f, 36f);
                else if (p.ProjectilesPerShot >= 4 || gun.spread > 0.22f)
                    p.EffectiveRange = 17.5f;
                else if (p.BulletSpeedSim >= 74f || p.UseCharge)
                    p.EffectiveRange = 45f;
                else
                    p.EffectiveRange = 31f;
            }

            if (data.block != null && data.block.objectsToSpawn != null)
            {
                for (int i = 0; i < data.block.objectsToSpawn.Count; i++)
                {
                    if (data.block.objectsToSpawn[i] != null)
                        p.HasBlockAttack = true;
                }

                if (data.block.forceToAdd > 6f || Mathf.Abs(data.block.forceToAddUp) > 6f)
                    p.HasBlockAttack = true;
            }

            if (data.stats != null && data.stats.objectsAddedToPlayer != null)
            {
                for (int i = 0; i < data.stats.objectsAddedToPlayer.Count; i++)
                {
                    GameObject obj = data.stats.objectsAddedToPlayer[i];
                    if (obj == null) continue;
                    InspectAddedEffectObject(obj, ref p);
                }
            }

            InspectPassiveCardsMinimal(data.currentCards, ref p);

            p.IsSniperLaserBuild = p.BulletSpeedSim >= 72f || p.UseCharge;
            p.IsCloseRangeBuild = p.EffectiveRange <= 16.5f || p.ProjectilesPerShot >= 4 || p.HasSawOrCloseAura;
            p.SelfBlastDanger = p.ExplosionRadius >= 1.2f;
            p.SafeMinFireDist = p.SelfBlastDanger ? Mathf.Clamp(p.ExplosionRadius * 1.25f + 1.2f, 3.6f, 8.5f) : 1.35f;

            if (p.IsCloseRangeBuild)
                p.PreferredRange = p.SelfBlastDanger ? Mathf.Max(8.5f, p.SafeMinFireDist + 2f) : 7.5f;
            else if (p.IsSniperLaserBuild)
                p.PreferredRange = 21.5f;
            else if (p.SelfBlastDanger)
                p.PreferredRange = 16.5f;
            else
                p.PreferredRange = 13.5f;

            p.SummaryTag = BuildSummaryTag(in p);
            return p;
        }

        private static void InspectSpawnedObjectsArray(ObjectsToSpawn[] list, ref WeaponBuildProfile p, bool isBlockOrigin)
        {
            if (list == null)
                return;
            for (int i = 0; i < list.Length; i++)
                InspectSingleObjectToSpawn(list[i], ref p, isBlockOrigin);
        }

        private static void InspectSingleObjectToSpawn(ObjectsToSpawn ots, ref WeaponBuildProfile p, bool isBlockOrigin)
        {
            if (ots == null)
                return;

            if (ots.effect != null)
            {
                Explosion exp = ots.effect.GetComponentInChildren<Explosion>(true);
                if (exp != null)
                {
                    float r = Mathf.Max(1.5f, exp.range * (ots.scaleStacks && ots.stacks > 0 ? 1f + ots.stacks * 0.2f : 1f));
                    if (isBlockOrigin)
                        p.HasBlockAttack = true;
                    else
                        p.ExplosionRadius = Mathf.Max(p.ExplosionRadius, r);
                }
                else if (isBlockOrigin)
                {
                    p.HasBlockAttack = true;
                }
            }

            if (ots.AddToProjectile != null)
            {
                if (ots.AddToProjectile.GetComponentInChildren<RemoteControl>(true) != null)
                    p.HasRemote = true;

                MonoBehaviour[] scripts = ots.AddToProjectile.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < scripts.Length; i++)
                {
                    if (scripts[i] == null) continue;
                    string tn = scripts[i].GetType().Name;
                    if (tn.IndexOf("Homing", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        tn.IndexOf("TargetBounce", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        p.HasHoming = true;
                    }
                }
            }
        }

        private static void InspectAddedEffectObject(GameObject obj, ref WeaponBuildProfile p)
        {
            MonoBehaviour[] scripts = obj.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < scripts.Length; i++)
            {
                if (scripts[i] == null) continue;
                string tn = scripts[i].GetType().Name;
                if (tn.IndexOf("Empower", StringComparison.OrdinalIgnoreCase) >= 0)
                    p.HasEmpower = true;
                else if (tn.IndexOf("Saw", StringComparison.OrdinalIgnoreCase) >= 0)
                    p.HasSawOrCloseAura = true;
            }

            if (obj.GetComponentInChildren<DamageBox>(true) != null)
                p.HasSawOrCloseAura = true;
        }

        private static void InspectPassiveCardsMinimal(List<CardInfo> cards, ref WeaponBuildProfile p)
        {
            if (cards == null)
                return;

            for (int i = 0; i < cards.Count; i++)
            {
                CardInfo c = cards[i];
                if (c == null || string.IsNullOrEmpty(c.CardName))
                    continue;

                string n = c.CardName;
                if (n.IndexOf("Empower", StringComparison.OrdinalIgnoreCase) >= 0)
                    p.HasEmpower = true;
                else if (n.IndexOf("Shields Up", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         n.IndexOf("Refresh", StringComparison.OrdinalIgnoreCase) >= 0)
                    p.HasShieldsUpOrRefresh = true;
                else if (n.IndexOf("Saw", StringComparison.OrdinalIgnoreCase) >= 0)
                    p.HasSawOrCloseAura = true;
            }
        }

        private static string BuildSummaryTag(in WeaponBuildProfile p)
        {
            if (p.HasRemote) return "Remote Guided";
            if (p.UseCharge) return "Charge Sniper";
            if (p.SelfBlastDanger && p.ReflectCount > 0) return "Bouncy Explosive";
            if (p.SelfBlastDanger) return "Explosive";
            if (p.HasSawOrCloseAura) return "Close Saw/Melee";
            if (p.ProjectilesPerShot >= 4) return "Buckshot Spread";
            if (p.IsSniperLaserBuild) return "Fastball/Laser";
            if (p.ReflectCount > 0) return $"Ricochet x{p.ReflectCount}";
            if (p.HasEmpower) return "Empower Burst";
            return "Balanced Midrange";
        }

        private float SweepDirectionUnity(
            Vector2 origin,
            float radius,
            Vector2 dirUnity,
            float maxDist,
            float minNormalDot,
            bool ignoreFallingCrates)
        {
            int count = Physics2D.CircleCastNonAlloc(origin, radius, dirUnity, _castHits, maxDist, WallLayerMask);
            int n = Mathf.Min(count, _castHits.Length);
            float best = maxDist;

            for (int i = 0; i < n; i++)
            {
                RaycastHit2D h = _castHits[i];
                if (h.distance <= 0.015f)
                    continue;
                if (Vector2.Dot(h.normal, -dirUnity) < minNormalDot)
                    continue;
                if (!IsSolidTerrainOrBlockCollider(h.collider, ignoreFallingCrates))
                    continue;
                if (h.distance < best)
                    best = h.distance;
            }
            return best;
        }

        private float RaycastFloorDropUnity(Vector2 origin, float maxDist)
        {
            int count = Physics2D.RaycastNonAlloc(origin, Vector2.down, _castHits, maxDist, WallLayerMask);
            int n = Mathf.Min(count, _castHits.Length);
            float best = maxDist;

            for (int i = 0; i < n; i++)
            {
                RaycastHit2D h = _castHits[i];
                if (h.distance <= 0.02f || h.normal.y < 0.45f)
                    continue;
                if (!IsSolidTerrainOrBlockCollider(h.collider, ignoreFastFallingCrates: true))
                    continue;
                if (h.distance < best)
                    best = h.distance;
            }
            return best;
        }

        private bool IsSolidTerrainOrBlockCollider(Collider2D col, bool ignoreFastFallingCrates)
        {
            if (col == null || col.isTrigger)
                return false;

            Transform root = col.transform.root;
            if (root.GetComponent<Player>() != null || root.GetComponent<SpawnedAttack>() != null)
                return false;
            if (col.GetComponentInParent<Player>() != null || col.GetComponentInParent<SpawnedAttack>() != null)
                return false;

            for (int i = 0; i < _hazardCount; i++)
            {
                if (ReferenceEquals(_hazards[i].Col, col))
                    return false;
            }

            if (ignoreFastFallingCrates)
            {
                Rigidbody2D rb = col.attachedRigidbody;
                if (rb != null && rb.bodyType == RigidbodyType2D.Dynamic)
                {
                    if (rb.velocity.y < -4.2f || Mathf.Abs(rb.angularVelocity) > 190f)
                        return false;
                }
            }

            return true;
        }

        private bool IsNearHazardSim(Vector2 posSim, float clearance)
        {
            Vector2 uPos = SimToUnityPos(posSim.x, posSim.y);
            for (int i = 0; i < _hazardCount; i++)
            {
                CachedHazard hz = _hazards[i];
                if (hz.Go == null || !hz.Go.activeInHierarchy)
                    continue;
                Vector2 cp = GetExactColliderClosestPoint(hz.Col, hz.Tr, uPos);
                if ((cp - uPos).sqrMagnitude < clearance * clearance)
                    return true;
            }
            return false;
        }

        private static Vector2 GetExactColliderClosestPoint(Collider2D col, Transform tr, Vector2 queryUnity)
        {
            if (col != null && col.enabled)
            {
                Vector2 cp = col.ClosestPoint(queryUnity);
                if ((cp - queryUnity).sqrMagnitude > 1e-6f || col.OverlapPoint(queryUnity))
                    return cp;
                return col.bounds.ClosestPoint(queryUnity);
            }

            if (tr == null)
                return queryUnity;

            Vector3 local = tr.InverseTransformPoint(queryUnity);
            local.x = Mathf.Clamp(local.x, -0.5f, 0.5f);
            local.y = Mathf.Clamp(local.y, -0.5f, 0.5f);
            local.z = 0f;
            return tr.TransformPoint(local);
        }

        private static Gun ResolveGun(Player player, CharacterData data)
        {
            if (data != null && data.weaponHandler != null && data.weaponHandler.gun != null)
                return data.weaponHandler.gun;
            return player != null ? player.GetComponentInChildren<Gun>() : null;
        }

        private static GunAmmo ReadGunAmmo(Gun gun)
        {
            if (gun == null)
                return null;
            if (GunAmmoRef != null)
                return GunAmmoRef(gun);
            return FiGunAmmo != null ? FiGunAmmo.GetValue(gun) as GunAmmo : null;
        }

        private static Vector2 ReadPlayerWorldVelocity(CharacterData data)
        {
            if (data == null || data.playerVel == null)
                return Vector2.zero;

            Vector2 raw = Vector2.zero;
            if (VelRef != null)
                raw = VelRef(data.playerVel);
            else if (FiPlayerVelVelocity != null && FiPlayerVelVelocity.GetValue(data.playerVel) is Vector2 v)
                raw = v;

            return raw * RoundsTimeScale;
        }

        private static void ReadAmmoState(Gun gun, out int currentAmmo, out int maxAmmo, out bool reloading)
        {
            currentAmmo = 1;
            maxAmmo = 1;
            reloading = false;
            if (gun == null)
                return;

            reloading = gun.isReloading;
            GunAmmo ga = ReadGunAmmo(gun);
            if (ga != null && ga.maxAmmo > 0)
            {
                maxAmmo = ga.maxAmmo;
                if (CurrentAmmoRef != null)
                    currentAmmo = CurrentAmmoRef(ga);
                else if (FiGunAmmoCurrent != null && FiGunAmmoCurrent.GetValue(ga) is int cur)
                    currentAmmo = cur;
                else
                    currentAmmo = reloading ? 0 : maxAmmo;
                return;
            }

            maxAmmo = Mathf.Max(1, gun.ammo);
            currentAmmo = reloading ? 0 : maxAmmo;
        }

        private static float ReadBlockCdRemaining(Block blk)
        {
            if (blk == null || !blk.IsOnCD())
                return 0f;
            float totalCd = Mathf.Max(0.5f, blk.cooldown * blk.cdMultiplier + blk.cdAdd);
            return Mathf.Max(0f, totalCd - blk.counter);
        }

        private static Vector2 ReadBulletWorldVelocitySim(ProjectileHit proj, out float gravitySim)
        {
            gravitySim = BaseBulletGravityFactor;
            MoveTransform mv = ProjMoveRef != null
                ? ProjMoveRef(proj)
                : (FiProjMove != null ? FiProjMove.GetValue(proj) as MoveTransform : null);

            if (mv == null)
                mv = proj.GetComponent<MoveTransform>();
            if (mv == null)
                return Vector2.zero;

            float mult = mv.multiplier > 0.01f ? mv.multiplier : 1f;
            gravitySim = BaseBulletGravityFactor * Mathf.Max(0f, mv.gravity) * mult * mult;
            Vector2 uVel = (Vector2)mv.velocity * RoundsTimeScale;
            return UnityToSimVec(uVel);
        }

        private static int ResolveWallLayerMask(CharacterData data)
        {
            if (FiCharGroundMask != null && FiCharGroundMask.GetValue(data) is LayerMask lm && lm.value != 0)
                return lm.value;

            int mask = LayerMask.GetMask("Default", "Ground", "Map", "Wall");
            return mask != 0 ? mask : ~(1 << 2);
        }
    }
}
