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

    /// <summary>
    /// Extracts the exact 80-float observation vector from live Unity ROUNDS state,
    /// mapping Unity world coordinates (Y-up) into the simulator's screen coordinate space (Y-down),
    /// and buffers observations in a 32-slot ring buffer for human reaction-time delay.
    /// </summary>
    internal sealed class RoundsObsExtractor
    {
        public const int RING_SIZE = 32; // Power of 2; supports up to ~533 ms delay at 60 Hz

        private readonly float[][] _ring = new float[RING_SIZE][];
        private int _writeTick;
        private bool _primed;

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
                _ring[i] = new float[NeuralNet.BASE_OBS_DIM];
        }

        public void Reset()
        {
            _writeTick = 0;
            _primed = false;
            HasActiveOwnRemoteBullet = false;
            _cachedProjectiles = Array.Empty<ProjectileHit>();
            _lastProjScanTime = -10f;
        }

        public void UpdateArenaBounds()
        {
            Camera cam = Camera.main;
            if (cam != null && cam.orthographic && cam.orthographicSize > 1f)
            {
                float h = cam.orthographicSize * 2f;
                float w = h * Mathf.Clamp(cam.aspect, 1.2f, 2.5f);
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
        /// Captures the live 80-float observation into the ring buffer at 60 Hz cadence.
        /// </summary>
        public void CaptureTick(Player bot, Player opp, float roundElapsedSecs)
        {
            UpdateArenaBounds();
            float[] dst = _ring[_writeTick & (RING_SIZE - 1)];
            ExtractInto(bot, opp, roundElapsedSecs, dst);

            if (!_primed)
            {
                for (int k = 0; k < RING_SIZE; k++)
                {
                    if (k != (_writeTick & (RING_SIZE - 1)))
                        Array.Copy(dst, _ring[k], NeuralNet.BASE_OBS_DIM);
                }
                _primed = true;
            }

            _writeTick++;
        }

        /// <summary>
        /// Returns the observation delayed by <paramref name="delayTicks"/> (at 60 Hz).
        /// </summary>
        public float[] GetDelayedObs(int delayTicks)
        {
            if (!_primed) return _ring[0];
            int clamped = Mathf.Clamp(delayTicks, 0, RING_SIZE - 1);
            int latest = _writeTick - 1;
            int idx = (latest - clamped) & (RING_SIZE - 1);
            return _ring[idx];
        }

        private void ExtractInto(Player bot, Player opp, float roundElapsedSecs, float[] obs)
        {
            Array.Clear(obs, 0, NeuralNet.BASE_OBS_DIM);

            CharacterData pd = bot.data;
            CharacterData od = opp.data;
            if (pd == null || od == null) return;

            Vector2 pPos = UnityToSimPos(bot.transform.position);
            Vector2 oPos = UnityToSimPos(opp.transform.position);
            Vector2 pVel = UnityToSimVec(GetVelocity(pd));
            Vector2 oVel = UnityToSimVec(GetVelocity(od));

            float dx = oPos.x - pPos.x;
            float dy = oPos.y - pPos.y;
            float dist = Mathf.Sqrt(dx * dx + dy * dy);

            int wallMask = GetWallLayerMask(pd);
            bool hasLos = !Physics2D.Linecast(bot.transform.position, opp.transform.position, wallMask);

            Gun pGun = pd.weaponHandler != null ? pd.weaponHandler.gun : null;
            Gun oGun = od.weaponHandler != null ? od.weaponHandler.gun : null;

            BuildThreatFlags selfFlags = InspectBuildFlags(pd, pGun);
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
            // Empower is active right after blocking until next shot; approximate cleanly via sinceBlock window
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
            // Fallback: Default + Ground/Map layers (exclude Player & IgnoreRaycast)
            int mask = LayerMask.GetMask("Default", "Ground", "Map", "Wall");
            return mask != 0 ? mask : ~(1 << 2);
        }

        private static float CastTerrainRay(Vector2 origin, Vector2 dir, float maxDist, int mask)
        {
            RaycastHit2D hit = Physics2D.Raycast(origin, dir, maxDist, mask);
            if (hit.collider != null) return hit.distance;
            return maxDist;
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }
    }
}
