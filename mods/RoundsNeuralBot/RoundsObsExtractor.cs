using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RoundsNeuralBot
{
    /// <summary>
    /// Cached build flags for indices 43..55 (self) and 56..68 (opponent),
    /// matching layer2-arena's extract_observation in sim.rs.
    /// </summary>
    internal struct BuildThreatFlags
    {
        public bool HasRemote;
        public bool HasGrow;
        public bool HasEmpower;
        public bool HasBounce;
        public bool HasShortRange;
        public bool HasHoming;
        public bool HasAbyssal;
        public bool HasPristine;
        public bool HasOffensiveBlock;
        public bool HasDrill;
        public bool HasChase;
        public bool HasAnyDot;
    }

    internal struct CachedHazard
    {
        public GameObject Go;
        public Transform Tr;
        public Collider2D Col;
        public Rigidbody2D Rb;
        public float KindVal; // +1.0 DamageBox/Saw, -1.0 KillBox
    }

    internal struct CachedDynBlock
    {
        public GameObject Go;
        public Transform Tr;
        public Collider2D Col;
        public Rigidbody2D Rb;
        public float KindVal; // +1.0 Moveable, +0.5 Destructible, -0.5 MoveSequence
    }

    internal struct CachedRope
    {
        public MapObjet_Rope Rope;
        public LineRenderer Lr;
    }

    internal struct CachedStaticWall
    {
        public GameObject Go;
        public Collider2D Col;
    }

    /// <summary>
    /// Extracts the exact 80-float base observation vector and up to 64 dynamic object features ([8] floats each)
    /// from live Unity ROUNDS state, mapping Unity world coordinates (Y-up) into the simulator's screen coordinate
    /// space (Y-down), and buffers both in a 32-slot ring buffer for human reaction-time delay.
    /// </summary>
    internal sealed class RoundsObsExtractor
    {
        public const int RING_SIZE = 32; // Power of 2; supports up to ~533 ms delay at 60 Hz
        private const int MAX_CANDIDATE_OBJECTS = 256;

        private readonly float[][] _ring = new float[RING_SIZE][];
        private readonly float[][] _objRing = new float[RING_SIZE][];
        private readonly int[] _objCountRing = new int[RING_SIZE];
        private int _writeTick;
        private bool _primed;

        // Pre-allocated scratch buffers for nearest-64 object selection (zero per-frame GC alloc)
        private readonly float[] _candFeats = new float[MAX_CANDIDATE_OBJECTS * NeuralNet.OBJ_FEAT_DIM];
        private readonly float[] _candDistSq = new float[MAX_CANDIDATE_OBJECTS];
        private readonly int[] _candOrder = new int[MAX_CANDIDATE_OBJECTS];
        private static readonly RaycastHit2D[] _rayHits = new RaycastHit2D[16];

        // Cached map dynamic objects (rebuilt ONCE per map load when MapManager.instance.currentMap.Map changes)
        private UnityEngine.Object _cachedMapObj;
        private CachedHazard[] _cachedHazards = Array.Empty<CachedHazard>();
        private CachedDynBlock[] _cachedDynBlocks = Array.Empty<CachedDynBlock>();
        private CachedRope[] _cachedRopes = Array.Empty<CachedRope>();
        private CachedStaticWall[] _cachedStaticWalls = Array.Empty<CachedStaticWall>();

        // Cached Reflection FieldInfos for private ROUNDS internals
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
        private static readonly FieldInfo FiRopeJoint =
            typeof(MapObjet_Rope).GetField("joint", BindingFlags.Instance | BindingFlags.NonPublic);

        // Calibrated 1:1 ROUNDS world-unit arena constants matching layer2-arena
        public const float ARENA_W = 71.12f;
        public const float ARENA_H = 40.0f;
        public const float RAYCAST_MAX = 24.0f;

        // Cached arena bounds in Unity world coordinates
        public float ArenaWidth { get; private set; } = ARENA_W;
        public float ArenaHeight { get; private set; } = ARENA_H;
        public float ArenaMinX { get; private set; } = -ARENA_W * 0.5f;
        public float ArenaMaxY { get; private set; } = ARENA_H * 0.5f;

        // Cached projectile scan (throttled to avoid FindObjectsOfType every sub-step if needed)
        private ProjectileHit[] _cachedProjectiles = Array.Empty<ProjectileHit>();
        private float _lastProjScanTime = -10f;

        // Track whether bot currently has an active Remote bullet in flight
        public bool HasActiveOwnRemoteBullet { get; private set; }

        // Cardinal & diagonal ray directions in SIM coordinates (Y-down)
        private static readonly (float rx, float ry)[] CardinalSimDirs =
        {
            (-1f, 0f), (1f, 0f), (0f, -1f), (0f, 1f)
        };

        private static readonly (float rx, float ry)[] DiagSimDirs =
        {
            (-0.70710678f, -0.70710678f),
            (0.70710678f, -0.70710678f),
            (-0.70710678f, 0.70710678f),
            (0.70710678f, 0.70710678f)
        };

        public RoundsObsExtractor()
        {
            for (int i = 0; i < RING_SIZE; i++)
            {
                _ring[i] = new float[NeuralNet.BASE_OBS_DIM];
                _objRing[i] = new float[NeuralNet.MAX_OBJECTS * NeuralNet.OBJ_FEAT_DIM];
                _objCountRing[i] = 0;
            }
        }

        public void Reset()
        {
            _writeTick = 0;
            _primed = false;
            HasActiveOwnRemoteBullet = false;
            _cachedProjectiles = Array.Empty<ProjectileHit>();
            _lastProjScanTime = -10f;
            _cachedMapObj = null;
            _cachedHazards = Array.Empty<CachedHazard>();
            _cachedDynBlocks = Array.Empty<CachedDynBlock>();
            _cachedRopes = Array.Empty<CachedRope>();
            _cachedStaticWalls = Array.Empty<CachedStaticWall>();
            for (int i = 0; i < RING_SIZE; i++)
                _objCountRing[i] = 0;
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

        /// <summary>
        /// Builds the 136-float v3 observation vector matching Rust `build_obs_136`:
        /// `0..80` = delayed base obs, `80..136` = 56 scaled temporal deltas `(cur - prev) * 5.0` clamped to `[-1, 1]`
        /// for every base index EXCEPT the 24 static build-flag indices (`43..55` and `56..68`).
        /// </summary>
        public static void BuildObs136(float[] cur, float[] prev, bool hasPrev, float[] dst136)
        {
            Array.Copy(cur, 0, dst136, 0, NeuralNet.BASE_OBS_DIM);
            if (!hasPrev)
            {
                Array.Clear(dst136, NeuralNet.BASE_OBS_DIM, NeuralNet.DELTA_OBS_DIM);
                return;
            }

            int d = NeuralNet.BASE_OBS_DIM;
            for (int i = 0; i < 43; i++)
            {
                dst136[d++] = Clamp((cur[i] - prev[i]) * 5.0f, -1.0f, 1.0f);
            }
            // Index 55 (grounded / jump availability) is dynamic; 43..55 and 56..68 are static build flags.
            dst136[d++] = Clamp((cur[55] - prev[55]) * 5.0f, -1.0f, 1.0f);
            for (int i = 68; i < NeuralNet.BASE_OBS_DIM; i++)
            {
                dst136[d++] = Clamp((cur[i] - prev[i]) * 5.0f, -1.0f, 1.0f);
            }
        }

        /// <summary>
        /// Captures the live 80-float observation and dynamic object set into the ring buffer at 60 Hz cadence.
        /// </summary>
        public void CaptureTick(Player bot, Player opp, float roundElapsedSecs)
        {
            UpdateArenaBounds();
            RefreshMapCacheIfChanged();

            int slot = _writeTick & (RING_SIZE - 1);
            float[] dst = _ring[slot];
            float[] objDst = _objRing[slot];

            ExtractBase80(bot, opp, roundElapsedSecs, dst, out Vector2 pPos, out Vector2 pVel, out BuildThreatFlags selfFlags);
            int objCount = ExtractObjectsInto(bot, opp, pPos, pVel, selfFlags, objDst);
            _objCountRing[slot] = objCount;

            if (!_primed)
            {
                int objFloatCount = objCount * NeuralNet.OBJ_FEAT_DIM;
                for (int k = 0; k < RING_SIZE; k++)
                {
                    if (k != slot)
                    {
                        Array.Copy(dst, _ring[k], NeuralNet.BASE_OBS_DIM);
                        if (objFloatCount > 0)
                            Array.Copy(objDst, _objRing[k], objFloatCount);
                        _objCountRing[k] = objCount;
                    }
                }
                _primed = true;
            }

            _writeTick++;
        }

        /// <summary>
        /// Returns the base 80-float observation delayed by <paramref name="delayTicks"/> (at 60 Hz).
        /// </summary>
        public float[] GetDelayedObs(int delayTicks)
        {
            if (!_primed) return _ring[0];
            int clamped = Mathf.Clamp(delayTicks, 0, RING_SIZE - 1);
            int latest = _writeTick - 1;
            int idx = (latest - clamped) & (RING_SIZE - 1);
            return _ring[idx];
        }

        /// <summary>
        /// Returns the flat object feature array and object count delayed by <paramref name="delayTicks"/> (at 60 Hz).
        /// </summary>
        public void GetDelayedObjects(int delayTicks, out float[] flatObjects, out int objCount)
        {
            if (!_primed)
            {
                flatObjects = _objRing[0];
                objCount = _objCountRing[0];
                return;
            }
            int clamped = Mathf.Clamp(delayTicks, 0, RING_SIZE - 1);
            int latest = _writeTick - 1;
            int idx = (latest - clamped) & (RING_SIZE - 1);
            flatObjects = _objRing[idx];
            objCount = _objCountRing[idx];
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

            var hazards = new List<CachedHazard>(16);
            var seenHazardGos = new HashSet<GameObject>();

            DamageBox[] dmgBoxes = map.GetComponentsInChildren<DamageBox>(true);
            for (int i = 0; i < dmgBoxes.Length; i++)
            {
                DamageBox db = dmgBoxes[i];
                if (db == null) continue;
                GameObject go = db.gameObject;
                if (!seenHazardGos.Add(go)) continue;
                hazards.Add(new CachedHazard
                {
                    Go = go,
                    Tr = db.transform,
                    Col = db.GetComponent<Collider2D>(),
                    Rb = db.GetComponent<Rigidbody2D>(),
                    KindVal = 1.0f
                });
            }

            KillBox[] killBoxes = map.GetComponentsInChildren<KillBox>(true);
            for (int i = 0; i < killBoxes.Length; i++)
            {
                KillBox kb = killBoxes[i];
                if (kb == null) continue;
                GameObject go = kb.gameObject;
                if (!seenHazardGos.Add(go)) continue;
                hazards.Add(new CachedHazard
                {
                    Go = go,
                    Tr = kb.transform,
                    Col = kb.GetComponent<Collider2D>(),
                    Rb = kb.GetComponent<Rigidbody2D>(),
                    KindVal = -1.0f
                });
            }

            var blocks = new List<CachedDynBlock>(48);
            var seenBlockGos = new HashSet<GameObject>();

            MoveSequence[] movers = map.GetComponentsInChildren<MoveSequence>(true);
            for (int i = 0; i < movers.Length; i++)
            {
                MoveSequence ms = movers[i];
                if (ms == null) continue;
                GameObject go = ms.gameObject;
                if (seenHazardGos.Contains(go) || !seenBlockGos.Add(go)) continue;
                blocks.Add(new CachedDynBlock
                {
                    Go = go,
                    Tr = ms.transform,
                    Col = ms.GetComponent<Collider2D>(),
                    Rb = ms.GetComponent<Rigidbody2D>(),
                    KindVal = -0.5f
                });
            }

            Destructible[] destructibles = map.GetComponentsInChildren<Destructible>(true);
            for (int i = 0; i < destructibles.Length; i++)
            {
                Destructible ds = destructibles[i];
                if (ds == null) continue;
                GameObject go = ds.gameObject;
                if (seenHazardGos.Contains(go) || !seenBlockGos.Add(go)) continue;
                blocks.Add(new CachedDynBlock
                {
                    Go = go,
                    Tr = ds.transform,
                    Col = ds.GetComponent<Collider2D>(),
                    Rb = ds.GetComponent<Rigidbody2D>(),
                    KindVal = 0.5f
                });
            }

            Rigidbody2D[] rbs = map.GetComponentsInChildren<Rigidbody2D>(true);
            for (int i = 0; i < rbs.Length; i++)
            {
                Rigidbody2D rb = rbs[i];
                if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic) continue;
                GameObject go = rb.gameObject;
                if (seenHazardGos.Contains(go) || !seenBlockGos.Add(go)) continue;
                if (go.GetComponent<Player>() != null || go.GetComponent<CharacterData>() != null) continue;
                blocks.Add(new CachedDynBlock
                {
                    Go = go,
                    Tr = rb.transform,
                    Col = rb.GetComponent<Collider2D>(),
                    Rb = rb,
                    KindVal = 1.0f
                });
            }

            MapObjet_Rope[] rawRopes = map.GetComponentsInChildren<MapObjet_Rope>(true);
            var ropes = new List<CachedRope>(rawRopes.Length);
            for (int i = 0; i < rawRopes.Length; i++)
            {
                MapObjet_Rope rope = rawRopes[i];
                if (rope == null) continue;
                ropes.Add(new CachedRope
                {
                    Rope = rope,
                    Lr = rope.GetComponent<LineRenderer>()
                });
            }

            Collider2D[] allCols = map.GetComponentsInChildren<Collider2D>(true);
            var staticWalls = new List<CachedStaticWall>(allCols.Length);
            var seenWallCols = new HashSet<Collider2D>();
            for (int i = 0; i < allCols.Length; i++)
            {
                Collider2D col = allCols[i];
                if (col == null || col.isTrigger) continue;
                if (!seenWallCols.Add(col)) continue;

                GameObject go = col.gameObject;
                if (seenHazardGos.Contains(go) || seenBlockGos.Contains(go)) continue;
                if (col.GetComponentInParent<Player>() != null ||
                    col.GetComponentInParent<CharacterData>() != null ||
                    col.GetComponentInParent<SpawnedAttack>() != null ||
                    col.GetComponentInParent<MapObjet_Rope>() != null)
                {
                    continue;
                }

                Vector3 sz = col.bounds.size;
                if (sz.x > 80f || sz.y > 50f) continue;

                staticWalls.Add(new CachedStaticWall
                {
                    Go = go,
                    Col = col
                });
            }

            _cachedHazards = hazards.ToArray();
            _cachedDynBlocks = blocks.ToArray();
            _cachedRopes = ropes.ToArray();
            _cachedStaticWalls = staticWalls.ToArray();
        }

        private void ExtractBase80(
            Player bot,
            Player opp,
            float roundElapsedSecs,
            float[] obs,
            out Vector2 pPos,
            out Vector2 pVel,
            out BuildThreatFlags selfFlags)
        {
            Array.Clear(obs, 0, NeuralNet.BASE_OBS_DIM);
            pPos = Vector2.zero;
            pVel = Vector2.zero;
            selfFlags = default;

            CharacterData pd = bot.data;
            CharacterData od = opp.data;
            if (pd == null || od == null) return;

            pPos = UnityToSimPos(bot.transform.position);
            Vector2 oPos = UnityToSimPos(opp.transform.position);
            pVel = UnityToSimVec(GetVelocity(pd));
            Vector2 oVel = UnityToSimVec(GetVelocity(od));

            float dx = oPos.x - pPos.x;
            float dy = oPos.y - pPos.y;
            float dist = Mathf.Sqrt(dx * dx + dy * dy);

            int wallMask = GetWallLayerMask(pd);
            bool hasLos = HasTerrainLineOfSight(bot.transform.position, opp.transform.position, wallMask);

            Gun pGun = pd.weaponHandler != null ? pd.weaponHandler.gun : null;
            Gun oGun = od.weaponHandler != null ? od.weaponHandler.gun : null;

            selfFlags = InspectBuildFlags(pd, pGun);
            BuildThreatFlags oppFlags = InspectBuildFlags(od, oGun);

            // Self state (0..11)
            obs[0] = Clamp(pPos.x / ArenaWidth, 0f, 1f);
            obs[1] = Clamp(pPos.y / ArenaHeight, 0f, 1f);
            obs[2] = Clamp(pVel.x / 30f, -1.5f, 1.5f);
            obs[3] = Clamp(pVel.y / 40f, -1.5f, 1.5f);
            float pMaxHp = Mathf.Max(pd.MaxHealth, 1f);
            obs[4] = Clamp(pd.health / pMaxHp, 0f, 1f);

            GetAmmoFraction(pGun, out float pAmmoFrac, out bool pReloading);
            obs[5] = Clamp(pAmmoFrac, 0f, 1f);
            obs[6] = pReloading ? 1f : 0f;
            obs[7] = Clamp(GetBlockCdFraction(pd.block), 0f, 1f);
            obs[8] = IsEmpowered(bot, pd, selfFlags) ? 1f : 0f;
            obs[9] = (selfFlags.HasPristine && pd.health >= pMaxHp * 0.90f) ? 1f : 0f;
            obs[10] = GetAbyssalCharge(bot, selfFlags);

            // Opponent state (11..20)
            obs[11] = Clamp(dx / ArenaWidth, -1f, 1f);
            obs[12] = Clamp(dy / ArenaHeight, -1f, 1f);
            obs[13] = Clamp((oVel.x - pVel.x) / 30f, -1.5f, 1.5f);
            obs[14] = Clamp((oVel.y - pVel.y) / 40f, -1.5f, 1.5f);
            obs[15] = Clamp(dist / 72f, 0f, 1.5f);
            obs[16] = hasLos ? 1f : 0f;
            float oMaxHp = Mathf.Max(od.MaxHealth, 1f);
            obs[17] = Clamp(od.health / oMaxHp, 0f, 1f);
            GetAmmoFraction(oGun, out _, out bool oReloading);
            obs[18] = oReloading ? 1f : 0f;
            obs[19] = Clamp(GetBlockCdRemaining(od.block) / 4f, 0f, 1f);

            // Refresh active projectiles (~30 Hz scan is plenty and cheap)
            float now = Time.unscaledTime;
            if (now - _lastProjScanTime >= 0.032f)
            {
                _cachedProjectiles = UnityEngine.Object.FindObjectsOfType<ProjectileHit>();
                _lastProjScanTime = now;
            }

            // Nearest 3 incoming enemy bullets (20..35) + nearest own Remote bullet (35..38)
            float incD0 = float.PositiveInfinity, incD1 = float.PositiveInfinity, incD2 = float.PositiveInfinity;
            ProjectileHit inc0 = null, inc1 = null, inc2 = null;

            float bestRemoteD2 = float.PositiveInfinity;
            ProjectileHit bestRemote = null;
            bool anyOwnRemote = false;

            for (int bi = 0; bi < _cachedProjectiles.Length; bi++)
            {
                ProjectileHit proj = _cachedProjectiles[bi];
                if (proj == null || !proj.gameObject.activeInHierarchy) continue;

                Vector2 bPos = UnityToSimPos(proj.transform.position);
                float bdx = bPos.x - pPos.x;
                float bdy = bPos.y - pPos.y;
                float d2 = bdx * bdx + bdy * bdy;

                if (proj.ownPlayer == opp)
                {
                    if (d2 < incD2)
                    {
                        incD2 = d2;
                        inc2 = proj;
                        if (incD2 < incD1)
                        {
                            (incD1, incD2) = (incD2, incD1);
                            (inc1, inc2) = (inc2, inc1);
                        }
                        if (incD1 < incD0)
                        {
                            (incD0, incD1) = (incD1, incD0);
                            (inc0, inc1) = (inc1, inc0);
                        }
                    }
                }
                else if (proj.ownPlayer == bot && selfFlags.HasRemote)
                {
                    if (proj.GetComponent<RemoteControl>() != null)
                    {
                        anyOwnRemote = true;
                        if (d2 < bestRemoteD2)
                        {
                            bestRemoteD2 = d2;
                            bestRemote = proj;
                        }
                    }
                }
            }

            HasActiveOwnRemoteBullet = anyOwnRemote;

            ProjectileHit[] incoming = { inc0, inc1, inc2 };
            for (int k = 0; k < 3; k++)
            {
                ProjectileHit bl = incoming[k];
                if (bl == null) continue;
                Vector2 bPos = UnityToSimPos(bl.transform.position);
                Vector2 bVel = UnityToSimVec(GetBulletVelocity(bl, out _));
                int baseIdx = 20 + k * 5;
                obs[baseIdx] = Clamp((bPos.x - pPos.x) / 36f, -1.5f, 1.5f);
                obs[baseIdx + 1] = Clamp((bPos.y - pPos.y) / 22f, -1.5f, 1.5f);
                obs[baseIdx + 2] = Clamp((bVel.x - pVel.x) / 60f, -1.5f, 1.5f);
                obs[baseIdx + 3] = Clamp((bVel.y - pVel.y) / 60f, -1.5f, 1.5f);
                bool guided = oppFlags.HasHoming || oppFlags.HasRemote;
                obs[baseIdx + 4] = Clamp(bl.damage / 100f, 0f, 1.5f) + (guided ? 0.5f : 0f);
            }

            if (bestRemote != null)
            {
                Vector2 bPos = UnityToSimPos(bestRemote.transform.position);
                GetBulletVelocity(bestRemote, out float distTravelled);
                obs[35] = Clamp((bPos.x - pPos.x) / 36f, -1.5f, 1.5f);
                obs[36] = Clamp((bPos.y - pPos.y) / 22f, -1.5f, 1.5f);
                obs[37] = Clamp(distTravelled / 40f, 0f, 1.5f);
            }

            // Local obstacle / OOB awareness (38..43)
            float oobD = Mathf.Min(
                Mathf.Min(pPos.x - 0.5f, (ArenaWidth - 0.5f) - pPos.x),
                Mathf.Min(pPos.y - 0.5f, (ArenaHeight - 0.5f) - pPos.y));
            obs[38] = Clamp(oobD / 20f, 0f, 1f);

            Vector2 botUnityPos = bot.transform.position;
            for (int k = 0; k < 4; k++)
            {
                var (rx, ry) = CardinalSimDirs[k];
                float d = CastTerrainRay(botUnityPos, new Vector2(rx, -ry), RAYCAST_MAX, wallMask);
                obs[39 + k] = Clamp(d / RAYCAST_MAX, 0f, 1f);
            }

            // Self build flags (43..55)
            WriteBuildFlags(obs, 43, selfFlags);

            // Grounded / jump-availability (55)
            if (pd.isGrounded) obs[55] = 1f;
            else if (pd.currentJumps > 0) obs[55] = 0.5f;
            else obs[55] = 0f;

            // Opponent build threat flags (56..68)
            WriteBuildFlags(obs, 56, oppFlags);

            // Diagonal terrain/cover raycasts up to 24 units (68..72)
            for (int k = 0; k < 4; k++)
            {
                var (rx, ry) = DiagSimDirs[k];
                float d = CastTerrainRay(botUnityPos, new Vector2(rx, -ry), RAYCAST_MAX, wallMask);
                obs[68 + k] = Clamp(d / RAYCAST_MAX, 0f, 1f);
            }

            // Incoming bullet threat & aim-alignment features (72..76)
            if (inc0 != null)
            {
                Vector2 bPos = UnityToSimPos(inc0.transform.position);
                Vector2 bVel = UnityToSimVec(GetBulletVelocity(inc0, out _));
                float toPx = pPos.x - bPos.x;
                float toPy = pPos.y - bPos.y;
                float bdist = Mathf.Max(Mathf.Sqrt(toPx * toPx + toPy * toPy), 1e-4f);
                float rvx = bVel.x - pVel.x;
                float rvy = bVel.y - pVel.y;
                float closing = Mathf.Max(0f, rvx * (toPx / bdist) + rvy * (toPy / bdist));
                float tti = closing > 0.5f ? Mathf.Min(bdist / closing, 1.5f) / 1.5f : 1f;
                obs[72] = Clamp(tti, 0f, 1f);
                obs[73] = Clamp(closing / 60f, 0f, 1.5f);
            }
            else
            {
                obs[72] = 1f;
                obs[73] = 0f;
            }

            Vector2 uAim = pd.input != null && pd.input.aimDirection.sqrMagnitude > 1e-5f
                ? (Vector2)pd.input.aimDirection.normalized
                : (pd.aimDirection.sqrMagnitude > 1e-5f ? (Vector2)pd.aimDirection.normalized : Vector2.left);
            Vector2 sAim = UnityToSimVec(uAim);
            float aimAngle = Mathf.Atan2(sAim.y, sAim.x);
            float oppBearing = Mathf.Atan2(dy, dx);
            float alignDiff = aimAngle - oppBearing;
            obs[74] = Mathf.Cos(alignDiff);
            obs[75] = Mathf.Sin(alignDiff);

            // Human aim & tempo context features (76..80)
            obs[76] = Clamp(sAim.x, -1f, 1f);
            obs[77] = Clamp(sAim.y, -1f, 1f);

            Vector2 oppUnityPos = opp.transform.position;
            float oppWallD = RAYCAST_MAX;
            for (int k = 0; k < 4; k++)
            {
                var (rx, ry) = CardinalSimDirs[k];
                float d = CastTerrainRay(oppUnityPos, new Vector2(rx, -ry), RAYCAST_MAX, wallMask);
                if (d < oppWallD) oppWallD = d;
            }
            obs[78] = Clamp(oppWallD / RAYCAST_MAX, 0f, 1f);
            obs[79] = Clamp(roundElapsedSecs / 25f, 0f, 1f);
        }

        private int ExtractObjectsInto(
            Player bot,
            Player opp,
            Vector2 pPos,
            Vector2 pVel,
            BuildThreatFlags selfFlags,
            float[] dstFlat)
        {
            int count = 0;

            // 1. Active stage hazards: [dx/36, dy/22, vx/30, vy/30, size/8, kind(+1/-1/+0.5), 0, 0]
            for (int i = 0; i < _cachedHazards.Length && count < MAX_CANDIDATE_OBJECTS; i++)
            {
                CachedHazard hz = _cachedHazards[i];
                if (hz.Go == null || !hz.Go.activeInHierarchy) continue;

                Vector3 worldPos = hz.Col != null ? hz.Col.bounds.center : hz.Tr.position;
                Vector2 sPos = UnityToSimPos(worldPos);
                Vector2 sVel = hz.Rb != null ? UnityToSimVec(hz.Rb.velocity) : Vector2.zero;
                float size = GetWorldSize(hz.Col, hz.Tr);

                PushCandidate(
                    ref count,
                    Clamp((sPos.x - pPos.x) / 36f, -1.5f, 1.5f),
                    Clamp((sPos.y - pPos.y) / 22f, -1.5f, 1.5f),
                    Clamp(sVel.x / 30f, -1.5f, 1.5f),
                    Clamp(sVel.y / 30f, -1.5f, 1.5f),
                    Clamp(size / 8f, 0f, 2f),
                    hz.KindVal,
                    0f,
                    0f);
            }

            // 2. Alive dynamic blocks: [dx/36, dy/22, vx/30, vy/30, size/8, 0, kind(+1/+0.5/-0.5), 0]
            for (int i = 0; i < _cachedDynBlocks.Length && count < MAX_CANDIDATE_OBJECTS; i++)
            {
                CachedDynBlock blk = _cachedDynBlocks[i];
                if (blk.Go == null || !blk.Go.activeInHierarchy) continue;

                Vector3 worldPos = blk.Col != null ? blk.Col.bounds.center : blk.Tr.position;
                Vector2 sPos = UnityToSimPos(worldPos);
                Vector2 sVel = blk.Rb != null ? UnityToSimVec(blk.Rb.velocity) : Vector2.zero;
                float size = GetWorldSize(blk.Col, blk.Tr);

                PushCandidate(
                    ref count,
                    Clamp((sPos.x - pPos.x) / 36f, -1.5f, 1.5f),
                    Clamp((sPos.y - pPos.y) / 22f, -1.5f, 1.5f),
                    Clamp(sVel.x / 30f, -1.5f, 1.5f),
                    Clamp(sVel.y / 30f, -1.5f, 1.5f),
                    Clamp(size / 8f, 0f, 2f),
                    0f,
                    blk.KindVal,
                    0f);
            }

            // 3. Intact ropes / tethers: [dx/36, dy/22, (endX-startX)/36, (endY-startY)/22, 0.25, 0, 0, +1]
            for (int i = 0; i < _cachedRopes.Length && count < MAX_CANDIDATE_OBJECTS; i++)
            {
                CachedRope cr = _cachedRopes[i];
                if (!TryGetRopeEndpoints(cr, out Vector3 uStart, out Vector3 uEnd, out bool intact) || !intact)
                    continue;

                Vector2 a = UnityToSimPos(uStart);
                Vector2 b = UnityToSimPos(uEnd);
                float mx = 0.5f * (a.x + b.x);
                float my = 0.5f * (a.y + b.y);

                PushCandidate(
                    ref count,
                    Clamp((mx - pPos.x) / 36f, -1.5f, 1.5f),
                    Clamp((my - pPos.y) / 22f, -1.5f, 1.5f),
                    Clamp((b.x - a.x) / 36f, -1.5f, 1.5f),
                    Clamp((b.y - a.y) / 22f, -1.5f, 1.5f),
                    0.25f,
                    0f,
                    0f,
                    1.0f);
            }

            // 4. Active enemy bullets (-1.0) & own Remote bullets (+0.5) in slot 7
            for (int i = 0; i < _cachedProjectiles.Length && count < MAX_CANDIDATE_OBJECTS; i++)
            {
                ProjectileHit proj = _cachedProjectiles[i];
                if (proj == null || !proj.gameObject.activeInHierarchy) continue;

                float slot7;
                if (proj.ownPlayer == opp)
                {
                    slot7 = -1.0f;
                }
                else if (proj.ownPlayer == bot && selfFlags.HasRemote && proj.GetComponent<RemoteControl>() != null)
                {
                    slot7 = 0.5f;
                }
                else
                {
                    continue;
                }

                Vector2 bPos = UnityToSimPos(proj.transform.position);
                Vector2 bVel = UnityToSimVec(GetBulletVelocity(proj, out _));

                PushCandidate(
                    ref count,
                    Clamp((bPos.x - pPos.x) / 36f, -1.5f, 1.5f),
                    Clamp((bPos.y - pPos.y) / 22f, -1.5f, 1.5f),
                    Clamp((bVel.x - pVel.x) / 60f, -1.5f, 1.5f),
                    Clamp((bVel.y - pVel.y) / 60f, -1.5f, 1.5f),
                    Clamp(proj.damage / 100f, 0f, 2f),
                    0f,
                    0f,
                    slot7);
            }

            // 5. Static map walls/platforms: [dx/36, dy/22, w/36, h/22, max(w,h)/8, 0, -1.0, 0]
            for (int i = 0; i < _cachedStaticWalls.Length && count < MAX_CANDIDATE_OBJECTS; i++)
            {
                CachedStaticWall wall = _cachedStaticWalls[i];
                if (wall.Col == null || !wall.Col.enabled || wall.Go == null || !wall.Go.activeInHierarchy)
                    continue;

                Bounds b = wall.Col.bounds;
                Vector3 c = b.center;
                Vector3 sz = b.size;
                if (sz.x > 80f || sz.y > 50f || (sz.x <= 1e-4f && sz.y <= 1e-4f))
                    continue;

                Vector2 sPos = UnityToSimPos(c);
                float halfW = sz.x * 0.5f;
                float halfH = sz.y * 0.5f;
                float ndx = Mathf.Max(0f, Mathf.Abs(sPos.x - pPos.x) - halfW) / 36f;
                float ndy = Mathf.Max(0f, Mathf.Abs(sPos.y - pPos.y) - halfH) / 22f;
                float priorityKey = 100.0f + ndx * ndx + ndy * ndy;

                PushCandidateWithKey(
                    ref count,
                    Clamp((sPos.x - pPos.x) / 36f, -1.5f, 1.5f),
                    Clamp((sPos.y - pPos.y) / 22f, -1.5f, 1.5f),
                    Clamp(sz.x / 36f, 0f, 2f),
                    Clamp(sz.y / 22f, 0f, 2f),
                    Clamp(Mathf.Max(sz.x, sz.y) / 8f, 0f, 2f),
                    0f,
                    -1.0f,
                    0f,
                    priorityKey);
            }

            if (count <= NeuralNet.MAX_OBJECTS)
            {
                if (count > 0)
                    Array.Copy(_candFeats, 0, dstFlat, 0, count * NeuralNet.OBJ_FEAT_DIM);
                return count;
            }

            // Keep the nearest MAX_OBJECTS (64) by normalized squared distance (zero-GC insertion/selection)
            for (int i = 0; i < count; i++)
                _candOrder[i] = i;

            for (int i = 0; i < NeuralNet.MAX_OBJECTS; i++)
            {
                int bestIdx = i;
                float bestD = _candDistSq[_candOrder[i]];
                for (int j = i + 1; j < count; j++)
                {
                    float d = _candDistSq[_candOrder[j]];
                    if (d < bestD)
                    {
                        bestD = d;
                        bestIdx = j;
                    }
                }
                if (bestIdx != i)
                {
                    int tmp = _candOrder[i];
                    _candOrder[i] = _candOrder[bestIdx];
                    _candOrder[bestIdx] = tmp;
                }
                int srcOff = _candOrder[i] * NeuralNet.OBJ_FEAT_DIM;
                int dstOff = i * NeuralNet.OBJ_FEAT_DIM;
                for (int k = 0; k < NeuralNet.OBJ_FEAT_DIM; k++)
                    dstFlat[dstOff + k] = _candFeats[srcOff + k];
            }

            return NeuralNet.MAX_OBJECTS;
        }

        private void PushCandidate(
            ref int count,
            float f0, float f1, float f2, float f3,
            float f4, float f5, float f6, float f7)
        {
            PushCandidateWithKey(ref count, f0, f1, f2, f3, f4, f5, f6, f7, f0 * f0 + f1 * f1);
        }

        private void PushCandidateWithKey(
            ref int count,
            float f0, float f1, float f2, float f3,
            float f4, float f5, float f6, float f7,
            float distSqKey)
        {
            int off = count * NeuralNet.OBJ_FEAT_DIM;
            _candFeats[off + 0] = f0;
            _candFeats[off + 1] = f1;
            _candFeats[off + 2] = f2;
            _candFeats[off + 3] = f3;
            _candFeats[off + 4] = f4;
            _candFeats[off + 5] = f5;
            _candFeats[off + 6] = f6;
            _candFeats[off + 7] = f7;
            _candDistSq[count] = distSqKey;
            count++;
        }

        private static float GetWorldSize(Collider2D col, Transform tr)
        {
            if (col != null)
            {
                Vector3 sz = col.bounds.size;
                return Mathf.Max(sz.x, sz.y);
            }
            Vector3 s = tr.lossyScale;
            return Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y));
        }

        private static bool TryGetRopeEndpoints(CachedRope cr, out Vector3 start, out Vector3 end, out bool intact)
        {
            start = Vector3.zero;
            end = Vector3.zero;
            intact = false;

            if (cr.Rope == null || !cr.Rope.gameObject.activeInHierarchy)
                return false;

            LineRenderer lr = cr.Lr;
            if (lr != null && lr.positionCount >= 2)
            {
                start = lr.GetPosition(0);
                end = lr.GetPosition(1);
                intact = lr.enabled;
            }
            else if (cr.Rope.transform.childCount > 0)
            {
                start = cr.Rope.transform.position;
                end = cr.Rope.transform.GetChild(0).position;
                intact = true;
            }
            else
            {
                return false;
            }

            if (intact && FiRopeJoint != null)
            {
                var joint = FiRopeJoint.GetValue(cr.Rope) as AnchoredJoint2D;
                if (joint != null)
                {
                    if ((joint.attachedRigidbody != null && !joint.attachedRigidbody.gameObject.activeSelf) ||
                        (joint.connectedBody != null && !joint.connectedBody.gameObject.activeSelf))
                    {
                        intact = false;
                    }
                }
            }

            return true;
        }

        private static void WriteBuildFlags(float[] obs, int offset, BuildThreatFlags f)
        {
            obs[offset + 0] = f.HasRemote ? 1f : 0f;
            obs[offset + 1] = f.HasGrow ? 1f : 0f;
            obs[offset + 2] = f.HasEmpower ? 1f : 0f;
            obs[offset + 3] = f.HasBounce ? 1f : 0f;
            obs[offset + 4] = f.HasShortRange ? 1f : 0f;
            obs[offset + 5] = f.HasHoming ? 1f : 0f;
            obs[offset + 6] = f.HasAbyssal ? 1f : 0f;
            obs[offset + 7] = f.HasPristine ? 1f : 0f;
            obs[offset + 8] = f.HasOffensiveBlock ? 1f : 0f;
            obs[offset + 9] = f.HasDrill ? 1f : 0f;
            obs[offset + 10] = f.HasChase ? 1f : 0f;
            obs[offset + 11] = f.HasAnyDot ? 1f : 0f;
        }

        private static BuildThreatFlags InspectBuildFlags(CharacterData data, Gun gun)
        {
            var f = new BuildThreatFlags();
            if (gun != null)
            {
                if (gun.reflects > 0 || gun.smartBounce > 0 || gun.randomBounces > 0)
                    f.HasBounce = true;
                if (gun.destroyBulletAfter > 0f && gun.destroyBulletAfter < 0.5f)
                    f.HasShortRange = true;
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
                if (name.Contains("bounc") || name.Contains("trickster") || name.Contains("target bounce") || name.Contains("mayhem"))
                    f.HasBounce = true;
                if (name.Contains("homing")) f.HasHoming = true;
                if (name.Contains("abyssal")) f.HasAbyssal = true;
                if (name.Contains("pristine")) f.HasPristine = true;
                if (name.Contains("drill")) f.HasDrill = true;
                if (name.Contains("chase")) f.HasChase = true;
                if (name.Contains("poison") || name.Contains("parasite") || name.Contains("toxic") || name.Contains("decay"))
                    f.HasAnyDot = true;
                if (c.AffectsBlock && (name.Contains("shock") || name.Contains("emp") || name.Contains("silence") ||
                    name.Contains("supernova") || name.Contains("implode") || name.Contains("saw") ||
                    name.Contains("frost") || name.Contains("static") || name.Contains("teleport") ||
                    name.Contains("overpower") || name.Contains("healing field")))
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
                if (v is Vector2 vec) return vec;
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

        private static float GetBlockCdFraction(Block block)
        {
            if (block == null) return 0f;
            float totalCd = Mathf.Max(0.5f, block.cooldown * block.cdMultiplier + block.cdAdd);
            if (!block.IsOnCD()) return 0f;
            return Mathf.Clamp01((totalCd - block.counter) / totalCd);
        }

        private static bool IsEmpowered(Player player, CharacterData data, BuildThreatFlags flags)
        {
            if (!flags.HasEmpower || data.block == null) return false;
            return data.block.sinceBlock < 3.0f && data.block.sinceBlock >= 0f;
        }

        private static float GetAbyssalCharge(Player player, BuildThreatFlags flags)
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
                return mv.velocity;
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
            if (col == null || col.isTrigger)
                return false;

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

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
