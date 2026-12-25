using System;
using UnityEngine;

namespace RoundsScriptedBot
{
    internal struct CombatTuning
    {
        public float MaxAimSlewRadSec;
        public float BaseAimNoiseRad;
        public float SpeedAimNoiseScale;
        public float LeadVelocityScale;
        public float MaxStandardFireDist;
        public float DodgeOverBlockBias;
        public float CloseTempoBlockRange;
        public bool EnableProbeBlockBait;
        public bool EnablePredictiveLosBlock;
        public int MaxBankBounces;
    }

    internal sealed class BotCombat
    {
        private static readonly float[] BankProbeAnglesDeg =
        {
            -90f, 90f, 180f, 0f,
            -62f, 62f, -118f, 118f,
            -36f, 36f, -144f, 144f
        };

        private readonly CombatTuning _tuning;
        private uint _rngState;

        private float _currentAimAngleSim;
        private bool _aimPrimed;
        private float _ouNoiseRad;

        private bool _prevShootHeld;
        private float _triggerHoldTimer;
        private float _burstPauseTimer;

        private float _probeWaitTimer;
        private bool _waitingForBaitedBlock;
        private bool _wasInLosLastFrame;
        private float _losEntryTimer;

        public BotCombat(CombatTuning tuning, uint seed)
        {
            _tuning = tuning;
            _rngState = seed != 0 ? seed : 0x9E3779B9u;
        }

        public void Reset()
        {
            _aimPrimed = false;
            _ouNoiseRad = 0f;
            _prevShootHeld = false;
            _triggerHoldTimer = 0f;
            _burstPauseTimer = 0f;
            _probeWaitTimer = 0f;
            _waitingForBaitedBlock = false;
            _wasInLosLastFrame = false;
            _losEntryTimer = 99f;
        }

        public void Step(
            in WorldSnapshot w,
            BotWorldSensor sensor,
            TacticalIntent intent,
            bool wantLocomotionShieldBounce,
            bool isSilenced,
            float dt,
            out CombatOutput output)
        {
            output = default;
            float clampedDt = Mathf.Clamp(dt, 0.0005f, 0.08f);

            UpdateLosTransitionTimers(in w, clampedDt);

            EvaluateJointDefense(
                in w,
                wantLocomotionShieldBounce,
                isSilenced,
                out bool wantShield,
                out output.UrgentDodgeDirX,
                out output.UrgentDodgeVertical);

            SolveDesiredAimDirectionSim(
                in w,
                sensor,
                out Vector2 desiredAimSim,
                out bool validShotSolution,
                out bool isBankShot,
                out float targetFlightTime);

            Vector2 currentAimSim = StepUnifiedHumanAimMotor(in w, desiredAimSim, clampedDt);
            output.AimDirUnity = BotWorldSensor.SimToUnityVec(currentAimSim).normalized;
            output.UsingBankShot = isBankShot;

            EvaluateFireDiscipline(
                in w,
                sensor,
                intent,
                currentAimSim,
                desiredAimSim,
                validShotSolution,
                isBankShot,
                targetFlightTime,
                isSilenced,
                clampedDt,
                ref wantShield,
                out bool wantShootHold,
                out output.HasCleanShot,
                out output.WaitingOnProbeBait);

            output.ShieldWasPressed = !isSilenced && wantShield;
            output.ShootWasPressed = !isSilenced && wantShootHold && !_prevShootHeld;
            output.ShootIsPressed = !isSilenced && wantShootHold;
            output.ShootWasReleased = _prevShootHeld && (!wantShootHold || isSilenced);
            _prevShootHeld = output.ShootIsPressed;
        }

        private void UpdateLosTransitionTimers(in WorldSnapshot w, float dt)
        {
            if (w.DirectLineOfSightNow && !_wasInLosLastFrame)
                _losEntryTimer = 0f;
            else if (w.DirectLineOfSightNow)
                _losEntryTimer += dt;
            else
                _losEntryTimer = 99f;

            _wasInLosLastFrame = w.DirectLineOfSightNow;
        }

        private void EvaluateJointDefense(
            in WorldSnapshot w,
            bool wantLocomotionShieldBounce,
            bool isSilenced,
            out bool wantShield,
            out int dodgeX,
            out int dodgeVertical)
        {
            wantShield = false;
            dodgeX = 0;
            dodgeVertical = 0;

            if (wantLocomotionShieldBounce && w.SelfBlockReady && !isSilenced)
            {
                wantShield = true;
                return;
            }

            if (w.CanParryCrateNow && w.SelfBlockReady && !isSilenced)
            {
                wantShield = true;
                return;
            }

            // Evaluate actionable projectile threats jointly: dodge to save block CD vs parry/block
            if (w.ThreatCount > 0 && w.TopThreat.IsActionableNow)
            {
                ProjectileThreat t = w.TopThreat;
                float hitRadius = w.BodyRadius + t.SplashRadius + 0.52f;
                float dodgeTravel = 11.5f * Mathf.Max(0.05f, t.ImpactEta);
                bool canSidestepCleanly = !t.Unblockable
                    ? (t.MinApproachDist + dodgeTravel > hitRadius + 0.65f && t.SplashRadius < 1.8f && w.ThreatCount == 1)
                    : true;

                // Always output physical evasion steering when under fire
                if (t.MinApproachDist < hitRadius + 1.15f)
                {
                    dodgeX = t.BestDodgeX;
                    if (t.ImpactEta < 0.42f)
                        dodgeVertical = t.BestDodgeVertical;
                }

                if (!t.Unblockable && w.SelfBlockReady && !w.SelfBlocking && !isSilenced)
                {
                    bool imminentHit = t.ImpactEta <= 0.21f && t.MinApproachDist <= hitRadius + 0.30f;
                    bool lethalOrHeavy = t.Damage >= w.SelfHpFrac * 85f || t.SplashRadius >= 1.6f || w.ThreatCount >= 2;
                    bool chooseBlockOverDodge = !canSidestepCleanly || lethalOrHeavy || NextFloat01() > _tuning.DodgeOverBlockBias;

                    if (imminentHit && chooseBlockOverDodge)
                    {
                        wantShield = true;
                        return;
                    }
                }
            }

            if (!w.SelfBlockReady || w.SelfBlocking || isSilenced)
                return;

            // Close-range melee / saw / block-attack duel clash (matches human v3 melee block behavior)
            if (w.DistToOpp <= _tuning.CloseTempoBlockRange && w.DirectLineOfSightNow)
            {
                bool dangerClose = (w.OppWeapon.HasSawOrCloseAura || w.OppWeapon.HasBlockAttack || !w.Opp.Reloading) && w.DistToOpp < 4.8f;
                bool offensiveBlock = w.SelfWeapon.HasBlockAttack && w.DistToOpp < _tuning.CloseTempoBlockRange;
                if ((dangerClose || offensiveBlock) && NextFloat01() < 0.22f)
                {
                    wantShield = true;
                    return;
                }
            }

            // Tactical Duelist predictive LoS/cadence block vs Fastball / Sniper builds
            if (_tuning.EnablePredictiveLosBlock &&
                w.OppWeapon.IsSniperLaserBuild &&
                !w.Opp.Reloading &&
                w.Opp.AmmoFrac > 0.05f &&
                w.DistToOpp < 30f &&
                _losEntryTimer <= 0.07f &&
                w.TimeSinceOppLastShot >= w.EstimatedOppCadenceSec * 0.80f)
            {
                float predProb = w.SelfHpFrac < 0.55f ? 0.42f : 0.24f;
                if (NextFloat01() < predProb)
                    wantShield = true;
            }
        }

        private void SolveDesiredAimDirectionSim(
            in WorldSnapshot w,
            BotWorldSensor sensor,
            out Vector2 desiredAimSim,
            out bool validShotSolution,
            out bool isBankShot,
            out float flightTime)
        {
            isBankShot = false;
            flightTime = 0.25f;

            // 1. Remote-guided active projectile steering (routed through the same human aim motor!)
            if (w.HasOwnRemote)
            {
                Vector2 toTarget = w.Opp.PosSim - w.OwnRemotePosSim;
                desiredAimSim = toTarget.sqrMagnitude > 1e-4f ? toTarget.normalized : Vector2.right;
                validShotSolution = false;
                return;
            }

            // 2. Gravity + launch-lift + velocity-lead ballistic intercept solver
            bool ballisticOk = TrySolveBallisticIntercept(
                w.MuzzlePosSim,
                w.Opp.PosSim,
                w.Opp.VelSim,
                in w.SelfWeapon,
                sensor,
                out Vector2 ballisticDir,
                out flightTime);

            if (ballisticOk)
            {
                desiredAimSim = ballisticDir;
                validShotSolution = true;
                return;
            }

            // 3. Analytical 1-2 mirror reflection bank-shot solver when gun has bounce cards
            int maxBounces = Mathf.Min(_tuning.MaxBankBounces, w.SelfWeapon.ReflectCount);
            if (maxBounces > 0 && w.DistToOpp < 34f)
            {
                if (TrySolveAnalyticalBankShot(w.MuzzlePosSim, w.Opp.PosSim, w.Opp.VelSim, in w.SelfWeapon, maxBounces, sensor, out Vector2 bankDir, out float bankTime))
                {
                    desiredAimSim = bankDir;
                    validShotSolution = true;
                    isBankShot = true;
                    flightTime = bankTime;
                    return;
                }
            }

            // 4. Pre-aim smoothly toward predicted enemy position even while behind cover
            desiredAimSim = ballisticDir;
            validShotSolution = w.SelfWeapon.IgnoreWalls;
        }

        private bool TrySolveBallisticIntercept(
            Vector2 muzzleSim,
            Vector2 targetPosSim,
            Vector2 targetVelSim,
            in WeaponBuildProfile weapon,
            BotWorldSensor sensor,
            out Vector2 aimDirSim,
            out float flightTime)
        {
            float speed = Mathf.Max(12f, weapon.BulletSpeedSim);
            float grav = weapon.BulletGravitySim;
            float lift = weapon.BulletLaunchLiftSim;
            float drag = weapon.BulletDrag;

            Vector2 rawDelta = targetPosSim - muzzleSim;
            float dist = rawDelta.magnitude;
            if (dist < 0.25f)
            {
                aimDirSim = rawDelta.sqrMagnitude > 1e-5f ? rawDelta.normalized : Vector2.right;
                flightTime = 0.02f;
                return true;
            }

            float t = dist / speed;
            Vector2 aimVec = rawDelta;

            for (int iter = 0; iter < 2; iter++)
            {
                float tEff = t * (1f + 0.35f * drag * t);
                float dampedLeadT = Mathf.Min(tEff, 0.65f) * _tuning.LeadVelocityScale / (1f + 0.6f * tEff);
                Vector2 predTarget = targetPosSim + targetVelSim * dampedLeadT;
                predTarget.x = Mathf.Clamp(predTarget.x, 3.0f, BotWorldSensor.ArenaW - 3.0f);
                predTarget.y = Mathf.Clamp(predTarget.y, 2.5f, BotWorldSensor.ArenaH - 2.5f);

                // P_bullet(t) = P0 + S*t*u + (0, -lift*t + 0.5*grav*t^2)
                Vector2 delta = predTarget - muzzleSim;
                float verticalDrop = -lift * tEff + 0.5f * grav * tEff * tEff;
                delta.y -= verticalDrop;

                aimVec = delta;
                t = Mathf.Clamp(delta.magnitude / speed, 0.015f, 1.35f);
            }

            flightTime = t;
            aimDirSim = aimVec.sqrMagnitude > 1e-5f ? aimVec.normalized : Vector2.right;

            if (weapon.IgnoreWalls)
                return true;

            // Verify 2-segment parabolic arc clearance (catches low ceilings clipping lobbed shots)
            Vector2 v0 = aimDirSim * speed + new Vector2(0f, -lift);
            float tMid = 0.5f * t;
            Vector2 midPos = muzzleSim + v0 * tMid + new Vector2(0f, 0.5f * grav * tMid * tMid);
            Vector2 endPos = muzzleSim + v0 * t + new Vector2(0f, 0.5f * grav * t * t);

            return sensor.HasLineOfSightSim(muzzleSim, midPos) && sensor.HasLineOfSightSim(midPos, endPos);
        }

        private bool TrySolveAnalyticalBankShot(
            Vector2 muzzleSim,
            Vector2 oppPosSim,
            Vector2 oppVelSim,
            in WeaponBuildProfile weapon,
            int maxBounces,
            BotWorldSensor sensor,
            out Vector2 bestBankDirSim,
            out float bestFlightTime)
        {
            bestBankDirSim = Vector2.right;
            bestFlightTime = 0.4f;

            float speed = Mathf.Max(14f, weapon.BulletSpeedSim);
            float safeMinBounceDist = weapon.SafeMinFireDist + 0.6f;
            Vector2 baseAim = (oppPosSim - muzzleSim).sqrMagnitude > 1e-4f ? (oppPosSim - muzzleSim).normalized : Vector2.right;
            float baseDeg = Mathf.Atan2(baseAim.y, baseAim.x) * Mathf.Rad2Deg;

            float shortestTotalDist = float.PositiveInfinity;
            bool found = false;

            for (int i = 0; i < BankProbeAnglesDeg.Length; i++)
            {
                float rad = (baseDeg + BankProbeAnglesDeg[i]) * Mathf.Deg2Rad;
                Vector2 probeDir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));

                if (!sensor.RaycastTerrainSim(muzzleSim, probeDir, 24f, out Vector2 wallPt, out Vector2 wallNormal, out float d1))
                    continue;
                if (d1 < safeMinBounceDist || wallNormal.sqrMagnitude < 0.25f)
                    continue;

                // Mirror predicted target across the discovered wall plane (wallPt, wallNormal) for exact 1-bounce geometry
                float approxT = (d1 + Vector2.Distance(wallPt, oppPosSim)) / speed;
                Vector2 predOpp = oppPosSim + oppVelSim * (Mathf.Min(approxT, 0.45f) * 0.7f);
                float signedDistToPlane = Vector2.Dot(predOpp - wallPt, wallNormal);
                if (signedDistToPlane <= 0.35f)
                    continue;

                Vector2 mirroredTarget = predOpp - 2f * signedDistToPlane * wallNormal;
                Vector2 exactDir = (mirroredTarget - muzzleSim).normalized;

                if (!sensor.RaycastTerrainSim(muzzleSim, exactDir, 26f, out Vector2 exactHit, out Vector2 exactNormal, out float exactD1))
                    continue;
                if (exactD1 < safeMinBounceDist || Vector2.Dot(exactNormal, wallNormal) < 0.92f)
                    continue;

                Vector2 bounceOrigin = exactHit + exactNormal * 0.16f;
                float d2 = Vector2.Distance(bounceOrigin, predOpp);
                float totalDist = exactD1 + d2;
                if (totalDist >= shortestTotalDist || totalDist > 38f)
                    continue;

                if (sensor.HasLineOfSightSim(bounceOrigin, predOpp))
                {
                    // Mild gravity lift compensation on the first leg
                    float tTotal = totalDist / speed;
                    Vector2 lifted = exactDir * speed + new Vector2(0f, -0.28f * weapon.BulletGravitySim * tTotal);
                    bestBankDirSim = lifted.normalized;
                    bestFlightTime = tTotal;
                    shortestTotalDist = totalDist;
                    found = true;
                    continue;
                }

                // Optional 2-bounce probe along reflected ray when ReflectCount >= 2
                if (maxBounces >= 2)
                {
                    Vector2 reflDir1 = Vector2.Reflect(exactDir, exactNormal).normalized;
                    if (sensor.RaycastTerrainSim(bounceOrigin, reflDir1, 18f, out Vector2 hit2, out Vector2 norm2, out float leg2Dist))
                    {
                        Vector2 bounce2 = hit2 + norm2 * 0.16f;
                        float leg3Dist = Vector2.Distance(bounce2, predOpp);
                        float dist2Bounce = exactD1 + leg2Dist + leg3Dist;
                        if (dist2Bounce < shortestTotalDist && dist2Bounce < 36f && sensor.HasLineOfSightSim(bounce2, predOpp))
                        {
                            Vector2 reflDir2 = Vector2.Reflect(reflDir1, norm2).normalized;
                            Vector2 toOpp = (predOpp - bounce2).normalized;
                            if (Vector2.Dot(reflDir2, toOpp) >= 0.95f)
                            {
                                bestBankDirSim = exactDir;
                                bestFlightTime = dist2Bounce / speed;
                                shortestTotalDist = dist2Bounce;
                                found = true;
                            }
                        }
                    }
                }
            }

            return found;
        }

        private Vector2 StepUnifiedHumanAimMotor(in WorldSnapshot w, Vector2 desiredAimSim, float dt)
        {
            float targetAngle = Mathf.Atan2(desiredAimSim.y, desiredAimSim.x);
            if (!_aimPrimed)
            {
                _currentAimAngleSim = targetAngle;
                _aimPrimed = true;
            }

            // Smooth low-frequency Ornstein-Uhlenbeck human micro-wander scaled by enemy speed & distance
            float oppSpd = w.Opp.VelSim.magnitude;
            float rangeFactor = Mathf.Clamp(w.DistToOpp / 18f, 0.45f, 1.5f);
            float sigma = (_tuning.BaseAimNoiseRad + oppSpd * _tuning.SpeedAimNoiseScale) * rangeFactor;

            float decay = Mathf.Exp(-3.2f * dt);
            float white = (NextFloat01() * 2f - 1f) + (NextFloat01() * 2f - 1f);
            _ouNoiseRad = _ouNoiseRad * decay + sigma * Mathf.Sqrt(Mathf.Max(0.0001f, 1f - decay * decay)) * white * 0.55f;

            float noisyTarget = targetAngle + _ouNoiseRad;
            float delta = WrapAngleRad(noisyTarget - _currentAimAngleSim);
            float maxStep = _tuning.MaxAimSlewRadSec * dt;
            float step = Mathf.Clamp(delta * Mathf.Min(1f, 14f * dt), -maxStep, maxStep);

            _currentAimAngleSim = WrapAngleRad(_currentAimAngleSim + step);
            return new Vector2(Mathf.Cos(_currentAimAngleSim), Mathf.Sin(_currentAimAngleSim));
        }

        private void EvaluateFireDiscipline(
            in WorldSnapshot w,
            BotWorldSensor sensor,
            TacticalIntent intent,
            Vector2 currentAimSim,
            Vector2 desiredAimSim,
            bool validShotSolution,
            bool isBankShot,
            float flightTime,
            bool isSilenced,
            float dt,
            ref bool wantShield,
            out bool wantShootHold,
            out bool hasCleanShot,
            out bool waitingOnProbe)
        {
            wantShootHold = false;
            hasCleanShot = false;
            waitingOnProbe = false;

            if (_triggerHoldTimer > 0f)
                _triggerHoldTimer = Mathf.Max(0f, _triggerHoldTimer - dt);
            if (_burstPauseTimer > 0f)
                _burstPauseTimer = Mathf.Max(0f, _burstPauseTimer - dt);

            // Handle Tactical Duelist probe-shot block-bait window
            if (_probeWaitTimer > 0f)
            {
                _probeWaitTimer = Mathf.Max(0f, _probeWaitTimer - dt);
                // If opponent took the bait and their active 0.3s shield just dropped onto CD, punish immediately!
                if (_waitingForBaitedBlock && !w.Opp.Blocking && !w.OppBlockReady)
                {
                    _probeWaitTimer = 0f;
                    _waitingForBaitedBlock = false;
                }
            }
            else
            {
                _waitingForBaitedBlock = false;
            }

            // HARD RULE: Zero shooting during reload, empty mag, silence, or active remote guidance
            if (isSilenced || w.SelfReloading || w.SelfCurrentAmmo <= 0 || w.HasOwnRemote)
            {
                _triggerHoldTimer = 0f;
                return;
            }

            // Never feed shots into an active enemy shield unless our bullets are unblockable
            if (w.Opp.Blocking && !w.SelfWeapon.Unblockable)
            {
                _triggerHoldTimer = 0f;
                return;
            }

            if (_probeWaitTimer > 0f)
            {
                waitingOnProbe = true;
                return;
            }

            // Range & explosive self-blast gates
            float maxEngageDist = Mathf.Min(
                w.SelfWeapon.EffectiveRange * 1.12f,
                w.SelfWeapon.IsSniperLaserBuild ? 48f : _tuning.MaxStandardFireDist);
            if (isBankShot)
                maxEngageDist = Mathf.Max(maxEngageDist, 32f);

            if (!validShotSolution || w.DistToOpp > maxEngageDist || w.DistToOpp < w.SelfWeapon.SafeMinFireDist)
                return;

            // Barrel-clearance sweep along ACTUAL current aim vector (prevents diagonal wall-shooting & self-explosions)
            if (!w.SelfWeapon.IgnoreWalls)
            {
                float minClearDist = isBankShot
                    ? Mathf.Max(1.6f, w.SelfWeapon.SafeMinFireDist)
                    : Mathf.Min(w.DistToOpp - 0.65f, Mathf.Max(2.5f, w.SelfWeapon.SafeMinFireDist + 0.6f));

                if (!sensor.SweepBarrelClearanceSim(w.MuzzlePosSim, currentAimSim, 0.14f, minClearDist, out _))
                    return;
            }

            // Aim alignment threshold (tighter at long range, slightly more forgiving for buckshot/close range)
            float aimErrRad = Mathf.Acos(Mathf.Clamp(Vector2.Dot(currentAimSim, desiredAimSim), -1f, 1f));
            float angularTargetRadius = Mathf.Atan2(0.95f + (w.SelfWeapon.ProjectilesPerShot >= 4 ? 0.85f : 0f), Mathf.Max(2.5f, w.DistToOpp));
            float allowedErr = Mathf.Clamp(angularTargetRadius * 1.35f + (flightTime > 0.45f ? 0.03f : 0f), 0.055f, 0.34f);
            hasCleanShot = aimErrRad <= allowedErr;

            // Charge weapons (e.g. Wind Up): hold to charge while tracking, release to fire on clean alignment
            if (w.SelfWeapon.UseCharge)
            {
                float neededCharge = w.DistToOpp < 7.5f ? 0.45f : 0.80f;
                if (w.SelfCurrentCharge < neededCharge)
                {
                    wantShootHold = validShotSolution;
                }
                else
                {
                    wantShootHold = !hasCleanShot;
                }
                return;
            }

            if (!hasCleanShot)
                return;

            // Optional Empower pre-fire block ONLY when safe (no incoming threats, good HP, clean shot ready)
            if (!wantShield &&
                w.SelfWeapon.HasEmpower &&
                !w.SelfEmpowered &&
                w.SelfBlockReady &&
                w.ThreatCount == 0 &&
                w.SelfHpFrac > 0.45f &&
                w.DistToOpp < 23f)
            {
                wantShield = true;
            }

            if (_triggerHoldTimer > 0f)
            {
                wantShootHold = true;
                return;
            }

            // Guarantee a clean 1+ frame trigger release after a squeeze finishes so semi-auto & burst edges register
            if (_prevShootHeld)
            {
                _burstPauseTimer = Mathf.Max(_burstPauseTimer, w.SelfWeapon.DontAllowAutoFire ? 0.07f : 0.035f);
                return;
            }

            if (_burstPauseTimer > 0f)
                return;

            // Trigger pull!
            _triggerHoldTimer = 0.055f;
            wantShootHold = true;

            // Tactical Duelist 1-shot block-baiting when opponent's block is ready at midrange
            bool shouldBaitBlock = _tuning.EnableProbeBlockBait &&
                                   (intent == TacticalIntent.PeekBait || intent == TacticalIntent.Engage) &&
                                   w.OppBlockReady &&
                                   w.SelfCurrentAmmo >= 2 &&
                                   w.DistToOpp >= 8.5f &&
                                   w.DistToOpp <= 24.5f &&
                                   !w.Opp.Reloading;

            if (shouldBaitBlock)
            {
                _probeWaitTimer = 0.34f;
                _waitingForBaitedBlock = true;
            }
        }

        private float NextFloat01()
        {
            uint x = _rngState;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _rngState = x;
            return (x & 0x00FFFFFFu) / 16777216f;
        }

        private static float WrapAngleRad(float a)
        {
            while (a > Mathf.PI) a -= 2f * Mathf.PI;
            while (a < -Mathf.PI) a += 2f * Mathf.PI;
            return a;
        }
    }
}
