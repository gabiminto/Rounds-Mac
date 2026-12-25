using System;
using System.Collections.Generic;
using System.Reflection;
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
        public float HalfWidth;
        public float HalfHeight;
    }

    /// <summary>
    /// Reaction-delayed snapshot captured at 60 Hz for human perception parity.
    /// Everything in this struct is visible on screen to a human player.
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

        public bool HasOwnRemote;
        public Vector2 OwnRemotePosSim;
        public float OwnRemoteDist;

        public readonly BulletSnapshot[] EnemyBullets = new BulletSnapshot[MAX_BULLETS];
        public int EnemyBulletCount;

        public readonly HazardSnapshot[] Hazards = new HazardSnapshot[MAX_HAZARDS];
        public int HazardCount;

        public readonly DynBlockSnapshot[] DynBlocks = new DynBlockSnapshot[MAX_DYN_BLOCKS];
        public int DynBlockCount;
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

        private readonly ScriptedSnapshot[] _ring = new ScriptedSnapshot[RING_SIZE];
        private int _writeTick;
        private bool _primed;

        private static readonly RaycastHit2D[] _rayHits = new RaycastHit2D[16];

        // Cached map geometry per map load
        private UnityEngine.Object _cachedMapObj;
        private readonly List<(GameObject go, Transform tr, Collider2D col, bool isKill)> _cachedHazards = new List<(GameObject, Transform, Collider2D, bool)>(16);
        private readonly List<(GameObject go, Transform tr, Collider2D col)> _cachedDynBlocks = new List<(GameObject, Transform, Collider2D)>(24);

        // Throttled projectile scan (~30 Hz)
        private ProjectileHit[] _cachedProjectiles = Array.Empty<ProjectileHit>();
        private float _lastProjScanTime = -10f;

        public float ArenaWidth { get; private set; } = ARENA_W;
        public float ArenaHeight { get; private set; } = ARENA_H;
        public float ArenaMinX { get; private set; } = -ARENA_W * 0.5f;
        public float ArenaMaxY { get; private set; } = ARENA_H * 0.5f;
        public int WallLayerMask { get; private set; } = ~(1 << 2);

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
            _cachedDynBlocks.Clear();
            _cachedProjectiles = Array.Empty<ProjectileHit>();
            _lastProjScanTime = -10f;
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
            }
            else
            {
                ArenaWidth = ARENA_W;
                ArenaHeight = ARENA_H;
                ArenaMinX = -ARENA_W * 0.5f;
                ArenaMaxY = ARENA_H * 0.5f;
            }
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
                if (IsTerrainCollider(_rayHits[i].collider) && _rayHits[i].distance < bestDist)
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
            s.SelfBuild = InspectBuildFlags(pd, pGun);
            s.SelfEmpowered = s.SelfBuild.HasEmpower && pd.block != null && pd.block.sinceBlock >= 0f && pd.block.sinceBlock < 3.0f;
            s.SelfAbyssalCharge = GetAbyssalCharge(bot, s.SelfBuild);
            s.SelfPristine = s.SelfBuild.HasPristine && s.SelfHpFrac >= 0.90f;
            // Real ROUNDS vanilla bullet speed is ~42 u/s (verified from 60 Hz golden traces), scaled by projectileSpeed.
            s.SelfBulletSpeed = pGun != null ? Mathf.Clamp(42f * Mathf.Max(0.35f, pGun.projectileSpeed), 14f, 180f) : 42f;
            s.SelfBulletGravity = pGun != null ? Mathf.Clamp(20f * Mathf.Max(0f, pGun.gravity), 0f, 80f) : 20f;

            s.OppPosSim = UnityToSimPos(opp.transform.position);
            s.OppVelSim = UnityToSimVec(GetVelocity(od));
            s.OppHpFrac = Mathf.Clamp01(od.health / Mathf.Max(1f, od.MaxHealth));
            GetAmmoFraction(oGun, out s.OppAmmoFrac, out s.OppReloading);
            s.OppBlockCdRem = GetBlockCdRemaining(od.block);
            s.OppBlocking = od.block != null && od.block.IsBlocking();
            s.OppBuild = InspectBuildFlags(od, oGun);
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
            s.PitDropCenter = CastTerrainRay(botUnity, Vector2.down, RAYCAST_MAX, WallLayerMask);
            s.PitDropLeft = CastTerrainRay(botUnity + new Vector2(-2.2f, 0f), Vector2.down, RAYCAST_MAX, WallLayerMask);
            s.PitDropRight = CastTerrainRay(botUnity + new Vector2(2.2f, 0f), Vector2.down, RAYCAST_MAX, WallLayerMask);

            // Refresh active projectiles (~30 Hz)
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
                    // Travel-cue parity: require bullet to have travelled visibly (~0.08s cue)
                    float spd = bVelSim.magnitude;
                    if (spd > 1f && distTravelled < spd * 0.06f && Vector2.Distance(bPosSim, s.SelfPosSim) > 3.5f)
                        continue;

                    if (s.EnemyBulletCount < ScriptedSnapshot.MAX_BULLETS)
                    {
                        s.EnemyBullets[s.EnemyBulletCount++] = new BulletSnapshot
                        {
                            PosSim = bPosSim,
                            VelSim = bVelSim,
                            Damage = proj.damage,
                            DistanceTravelled = distTravelled,
                            IsGuided = s.OppBuild.HasHoming || s.OppBuild.HasRemote
                        };
                    }
                }
                else if (proj.ownPlayer == bot && s.SelfBuild.HasRemote && proj.GetComponent<RemoteControl>() != null)
                {
                    float d2 = (bPosSim - s.OppPosSim).sqrMagnitude;
                    if (d2 < bestRemoteD2)
                    {
                        bestRemoteD2 = d2;
                        s.HasOwnRemote = true;
                        s.OwnRemotePosSim = bPosSim;
                        s.OwnRemoteDist = distTravelled;
                    }
                }
            }

            // Hazards
            s.HazardCount = 0;
            for (int i = 0; i < _cachedHazards.Count && s.HazardCount < ScriptedSnapshot.MAX_HAZARDS; i++)
            {
                var h = _cachedHazards[i];
                if (h.go == null || !h.go.activeInHierarchy) continue;
                Vector3 wp = h.col != null ? h.col.bounds.center : h.tr.position;
                float r = h.col != null ? Mathf.Max(h.col.bounds.extents.x, h.col.bounds.extents.y) : 1.5f;
                s.Hazards[s.HazardCount++] = new HazardSnapshot
                {
                    PosSim = UnityToSimPos(wp),
                    Radius = Mathf.Clamp(r, 0.8f, 12f),
                    IsKillBox = h.isKill
                };
            }

            // Dynamic blocks
            s.DynBlockCount = 0;
            for (int i = 0; i < _cachedDynBlocks.Count && s.DynBlockCount < ScriptedSnapshot.MAX_DYN_BLOCKS; i++)
            {
                var b = _cachedDynBlocks[i];
                if (b.go == null || !b.go.activeInHierarchy) continue;
                Vector3 wp = b.col != null ? b.col.bounds.center : b.tr.position;
                Vector3 ext = b.col != null ? b.col.bounds.extents : Vector3.one;
                s.DynBlocks[s.DynBlockCount++] = new DynBlockSnapshot
                {
                    PosSim = UnityToSimPos(wp),
                    HalfWidth = Mathf.Clamp(ext.x, 0.4f, 8f),
                    HalfHeight = Mathf.Clamp(ext.y, 0.4f, 8f)
                };
            }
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
            _cachedDynBlocks.Clear();

            var seenHazards = new HashSet<GameObject>();
            foreach (DamageBox db in map.GetComponentsInChildren<DamageBox>(true))
            {
                if (db != null && seenHazards.Add(db.gameObject))
                    _cachedHazards.Add((db.gameObject, db.transform, db.GetComponent<Collider2D>(), false));
            }
            foreach (KillBox kb in map.GetComponentsInChildren<KillBox>(true))
            {
                if (kb != null && seenHazards.Add(kb.gameObject))
                    _cachedHazards.Add((kb.gameObject, kb.transform, kb.GetComponent<Collider2D>(), true));
            }

            var seenBlocks = new HashSet<GameObject>();
            foreach (Rigidbody2D rb in map.GetComponentsInChildren<Rigidbody2D>(true))
            {
                if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic) continue;
                GameObject go = rb.gameObject;
                if (seenHazards.Contains(go) || !seenBlocks.Add(go)) continue;
                if (go.GetComponent<Player>() != null || go.GetComponent<CharacterData>() != null) continue;
                _cachedDynBlocks.Add((go, rb.transform, rb.GetComponent<Collider2D>()));
            }
        }

        private static BuildFlags InspectBuildFlags(CharacterData data, Gun gun)
        {
            var f = new BuildFlags();
            if (gun != null)
            {
                if (gun.reflects > 0 || gun.smartBounce > 0 || gun.randomBounces > 0)
                    f.HasBounce = true;
                if (gun.destroyBulletAfter > 0f && gun.destroyBulletAfter < 0.5f)
                    f.HasShortRange = true;
                if (gun.numberOfProjectiles >= 4)
                    f.HasBuckshot = true;
            }

            List<CardInfo> cards = data.currentCards;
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
                if (c.AffectsBlock && (name.Contains("shock") || name.Contains("emp") || name.Contains("silence") ||
                    name.Contains("supernova") || name.Contains("implode") || name.Contains("saw") ||
                    name.Contains("frost") || name.Contains("static") || name.Contains("teleport") ||
                    name.Contains("overpower") || name.Contains("shield charge") || name.Contains("echo")))
                {
                    f.HasOffensiveBlock = true;
                }
            }
            return f;
        }

        private static Vector2 GetVelocity(CharacterData data)
        {
            if (data.playerVel != null && FiPlayerVelVelocity != null)
            {
                object v = FiPlayerVelVelocity.GetValue(data.playerVel);
                // PlayerVelocity.velocity is ~1.40x true world u/s (verified from 60 Hz traces).
                if (v is Vector2 vec) return vec / 1.40f;
            }
            return Vector2.zero;
        }

        private static void GetAmmoFraction(Gun gun, out float frac, out bool reloading)
        {
            frac = 1f;
            reloading = false;
            if (gun == null) return;
            reloading = gun.isReloading;
            if (FiGunAmmo != null)
            {
                var ga = FiGunAmmo.GetValue(gun) as GunAmmo;
                if (ga != null && ga.maxAmmo > 0 && FiGunAmmoCurrent != null)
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
            if (block == null) return 0f;
            float totalCd = Mathf.Max(0.5f, block.cooldown * block.cdMultiplier + block.cdAdd);
            if (!block.IsOnCD()) return 0f;
            return Mathf.Max(0f, totalCd - block.counter);
        }

        private static float GetAbyssalCharge(Player player, BuildFlags flags)
        {
            if (!flags.HasAbyssal) return 0f;
            var ab = player.GetComponentInChildren<AbyssalCountdown>();
            if (ab != null) return Mathf.Clamp01(ab.counter);
            return 0f;
        }

        private static Vector2 GetBulletVelocity(ProjectileHit proj, out float distTravelled)
        {
            distTravelled = 0f;
            MoveTransform mv = null;
            if (FiProjMove != null)
                mv = FiProjMove.GetValue(proj) as MoveTransform;
            if (mv == null)
                mv = proj.GetComponent<MoveTransform>();
            if (mv != null)
            {
                distTravelled = mv.distanceTravelled;
                // MoveTransform.velocity is ~1.176x (1/0.85) true world u/s (verified from 60 Hz traces).
                return mv.velocity / 1.176f;
            }
            return Vector2.zero;
        }

        private static int GetWallLayerMask(CharacterData data)
        {
            if (FiCharGroundMask != null)
            {
                object val = FiCharGroundMask.GetValue(data);
                if (val is LayerMask lm && lm.value != 0)
                    return lm.value;
            }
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
