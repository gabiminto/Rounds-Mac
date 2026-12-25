using System;
using UnityEngine;

namespace RoundsScriptedBot
{
    internal struct LocomotionTuning
    {
        public float MinStrafeHoldSec;
        public float NeutralFlipPauseSec;
        public float StickSlewPerSec;
        public float ReloadHopIntervalSec;
        public float WallClimbAggression;
        public bool AllowOffensiveShieldBounce;
    }

    internal sealed class BotLocomotion
    {
        private const float PitEmergencyY = 31.8f;
        private const float DeepOverhangEscapeY = 26.2f;
        private const float SideBorderSafeMargin = 5.2f;

        private readonly LocomotionTuning _tuning;
        private uint _rngState = 0x6C8E9CF5u;

        private float _currentMoveX;
        private int _committedDir;
        private float _dirHoldTimer;
        private float _neutralPauseTimer;
        private int _pendingDirAfterNeutral;

        private bool _jumpHeld;
        private float _jumpHoldRemaining;
        private bool _forceReleaseOneFrame;

        private float _stuckTimer;
        private Vector2 _stuckAnchorPos;
        private float _unstickRemaining;
        private int _unstickDir;

        private float _reloadHopTimer;
        private float _shieldBounceCd;

        public BotLocomotion(LocomotionTuning tuning)
        {
            _tuning = tuning;
        }

        public void Reset()
        {
            _currentMoveX = 0f;
            _committedDir = 0;
            _dirHoldTimer = 0f;
            _neutralPauseTimer = 0f;
            _pendingDirAfterNeutral = 0;
            _jumpHeld = false;
            _jumpHoldRemaining = 0f;
            _forceReleaseOneFrame = false;
            _stuckTimer = 0f;
            _stuckAnchorPos = Vector2.zero;
            _unstickRemaining = 0f;
            _unstickDir = 0;
            _reloadHopTimer = 0.22f;
            _shieldBounceCd = 0f;
        }

        public void Step(in WorldSnapshot w, in LocomotionGoal goal, float dt, out LocomotionOutput output)
        {
            output = default;
            float clampedDt = Mathf.Clamp(dt, 0.0005f, 0.08f);

            if (_shieldBounceCd > 0f)
                _shieldBounceCd = Mathf.Max(0f, _shieldBounceCd - clampedDt);

            int desiredDir;
            bool wantJump;
            float jumpHoldDur;
            bool wantFastFall = false;

            if (TryEvaluateTier1Survival(in w, in goal, clampedDt, out desiredDir, out wantJump, out jumpHoldDur, out bool wantBounce, out string reason))
            {
                output.Tier1OverrideActive = true;
                output.WantShieldBounce = wantBounce;
                output.SurvivalReason = reason;
                _committedDir = desiredDir;
                _dirHoldTimer = 0.16f;
                _neutralPauseTimer = 0f;
            }
            else
            {
                EvaluateTier2Navigation(
                    in w,
                    in goal,
                    clampedDt,
                    out desiredDir,
                    out wantJump,
                    out jumpHoldDur,
                    out wantFastFall,
                    out bool mobilityBounce);

                output.WantShieldBounce = mobilityBounce;
            }

            if (output.WantShieldBounce)
                _shieldBounceCd = 0.45f;

            ActuateMotorAndJumpEdge(
                in w,
                desiredDir,
                wantJump,
                jumpHoldDur,
                wantFastFall,
                clampedDt,
                ref output);
        }

        private bool TryEvaluateTier1Survival(
            in WorldSnapshot w,
            in LocomotionGoal goal,
            float dt,
            out int dir,
            out bool wantJump,
            out float jumpHoldDur,
            out bool wantShieldBounce,
            out string reason)
        {
            dir = 0;
            wantJump = false;
            jumpHoldDur = 0.18f;
            wantShieldBounce = false;
            reason = null;

            Vector2 pos = w.SelfPosSim;
            Vector2 vel = w.SelfVelSim;

            // 1A. Imminent OOB border contact -> High-skill boundary shield-bounce (0 dmg + 46 launch + jump refill)
            if (TryCheckEmergencyBorderShieldBounce(in w, out int bounceSteerDir, out bool bounceJump))
            {
                dir = bounceSteerDir;
                wantJump = bounceJump;
                jumpHoldDur = 0.20f;
                wantShieldBounce = true;
                reason = "Shield-Bounce Save";
                _stuckTimer = 0f;
                return true;
            }

            // 1B. Deep pit / bottom fall rescue (fixes 57/60 unjumped OOB deaths & overhang-bonk pit cycles)
            bool inDeepDanger = pos.y > PitEmergencyY || (!w.HasFloorBelow && pos.y > 26.8f && vel.y > 0.5f);
            if (inDeepDanger)
            {
                if (w.HasOverheadRoof && w.RoofDist < 7.5f)
                {
                    // Steer horizontally out past the overhang edge FIRST so we don't slam our head in a pit cycle
                    dir = w.OverhangEscapeDir != 0 ? w.OverhangEscapeDir : (pos.x < BotWorldSensor.ArenaW * 0.5f ? 1 : -1);
                    bool mustSaveFromBottom = pos.y > 33.0f && vel.y > 0.8f;
                    wantJump = mustSaveFromBottom && CanExecuteJumpNow(in w);
                    jumpHoldDur = w.RoofDist < 3.4f ? 0.08f : 0.15f;
                    reason = "Overhang Pit Escape";
                }
                else
                {
                    float targetX = ResolvePitRecoveryTargetX(in w);
                    dir = Mathf.Abs(targetX - pos.x) < 0.9f ? 0 : (targetX > pos.x ? 1 : -1);
                    bool descendingOrLow = vel.y > -2.5f || pos.y > 34.0f;
                    wantJump = descendingOrLow && CanExecuteJumpNow(in w);
                    jumpHoldDur = 0.20f;
                    reason = "Pit Jump Rescue";
                }

                _stuckTimer = 0f;
                return true;
            }

            // 1C. Overhang horizontal exit before climbing (prevents repeated ceiling-bonks under floating boxes/stairs)
            bool wantsUpward = goal.WantClimb || goal.TargetPosSim.y < pos.y - 2.2f || pos.y > DeepOverhangEscapeY;
            if (w.HasOverheadRoof && wantsUpward && w.RoofDist < 6.8f)
            {
                dir = w.OverhangEscapeDir != 0 ? w.OverhangEscapeDir : (pos.x < BotWorldSensor.ArenaW * 0.5f ? 1 : -1);
                bool gapAhead = (dir < 0 && !w.HasFloorAheadLeft) || (dir > 0 && !w.HasFloorAheadRight);
                wantJump = gapAhead && w.RoofDist > 2.6f && CanExecuteJumpNow(in w);
                jumpHoldDur = 0.10f;
                reason = "Overhang Detour";
                _stuckTimer = 0f;
                return true;
            }

            // 1D. Velocity-aware side-border turnback (fixes unforced walks across x < 0 or x > 71.12)
            float stopDist = (vel.x * vel.x) / 40.0f + Mathf.Abs(vel.x) * 0.16f;
            float leftLimit = SideBorderSafeMargin + (vel.x < 0f ? stopDist : 0f);
            float rightLimit = (BotWorldSensor.ArenaW - SideBorderSafeMargin) - (vel.x > 0f ? stopDist : 0f);

            if (pos.x < leftLimit)
            {
                dir = 1;
                wantJump = (!w.HasFloorAheadRight || pos.y > 29.5f) && CanExecuteJumpNow(in w);
                jumpHoldDur = 0.16f;
                reason = "Left Border Margin";
                _stuckTimer = 0f;
                return true;
            }

            if (pos.x > rightLimit)
            {
                dir = -1;
                wantJump = (!w.HasFloorAheadLeft || pos.y > 29.5f) && CanExecuteJumpNow(in w);
                jumpHoldDur = 0.16f;
                reason = "Right Border Margin";
                _stuckTimer = 0f;
                return true;
            }

            // 1E. Exact OBB hazard & incoming dynamic crate avoidance
            if (w.NearestHazardDist < w.BodyRadius + 1.85f && w.HazardPushDirSim.sqrMagnitude > 0.01f)
            {
                dir = w.HazardPushDirSim.x >= 0f ? 1 : -1;
                if (pos.x < 7f) dir = 1;
                else if (pos.x > BotWorldSensor.ArenaW - 7f) dir = -1;

                wantJump = w.HazardPushDirSim.y < -0.25f && (!w.HasOverheadRoof || w.RoofDist > 2.5f) && CanExecuteJumpNow(in w);
                jumpHoldDur = 0.15f;
                reason = "Hazard Avoidance";
                _stuckTimer = 0f;
                return true;
            }

            if (w.HasIncomingCrate && w.CrateImpactEta < 0.42f && !w.CanParryCrateNow)
            {
                dir = w.CrateDodgeDirX != 0 ? w.CrateDodgeDirX : (pos.x < BotWorldSensor.ArenaW * 0.5f ? 1 : -1);
                wantJump = w.SelfGrounded && (!w.HasOverheadRoof || w.RoofDist > 3.0f);
                jumpHoldDur = 0.14f;
                reason = "Crate Evade";
                _stuckTimer = 0f;
                return true;
            }

            // 1F. Clean committed anti-stuck maneuver
            if (_unstickRemaining > 0f)
            {
                _unstickRemaining -= dt;
                dir = _unstickDir;
                wantJump = (!w.HasOverheadRoof || w.RoofDist > 2.4f) && CanExecuteJumpNow(in w);
                jumpHoldDur = 0.18f;
                reason = "Unstick Maneuver";
                return true;
            }

            if (Mathf.Abs(_committedDir) > 0 && Mathf.Abs(vel.x) < 1.15f)
            {
                if ((pos - _stuckAnchorPos).sqrMagnitude > 1.35f)
                {
                    _stuckAnchorPos = pos;
                    _stuckTimer = 0f;
                }
                else
                {
                    _stuckTimer += dt;
                    if (_stuckTimer >= 0.36f)
                    {
                        _stuckTimer = 0f;
                        _unstickRemaining = 0.42f;
                        if (w.CanWallJumpLeft) _unstickDir = 1;
                        else if (w.CanWallJumpRight) _unstickDir = -1;
                        else _unstickDir = -_committedDir;

                        if (pos.x < 8f) _unstickDir = 1;
                        else if (pos.x > BotWorldSensor.ArenaW - 8f) _unstickDir = -1;

                        dir = _unstickDir;
                        wantJump = (!w.HasOverheadRoof || w.RoofDist > 2.4f) && CanExecuteJumpNow(in w);
                        jumpHoldDur = 0.18f;
                        reason = "Unstick Trigger";
                        return true;
                    }
                }
            }
            else
            {
                _stuckTimer = 0f;
                _stuckAnchorPos = pos;
            }

            return false;
        }

        private bool TryCheckEmergencyBorderShieldBounce(in WorldSnapshot w, out int steerDir, out bool jumpAfter)
        {
            steerDir = w.SelfPosSim.x < BotWorldSensor.ArenaW * 0.5f ? 1 : -1;
            jumpAfter = false;

            if (!w.SelfBlockReady || w.SelfBlocking || _shieldBounceCd > 0f)
                return false;

            Vector2 p = w.SelfPosSim;
            Vector2 v = w.SelfVelSim;
            Vector2 pred = p + v * 0.13f;

            // Bottom border imminent & out of air jumps (or too deep/fast for a jump to arrest descent)
            if ((pred.y >= 38.5f || p.y >= 38.2f) && v.y > 2.5f && (w.SelfJumpsLeft <= 0 || p.y >= 37.9f))
            {
                steerDir = w.HasOverheadRoof && w.OverhangEscapeDir != 0 ? w.OverhangEscapeDir : steerDir;
                jumpAfter = true;
                return true;
            }

            // Left border impact imminent
            if ((pred.x <= 1.6f || p.x <= 1.8f) && v.x < -3.5f)
            {
                steerDir = 1;
                jumpAfter = p.y > 28f;
                return true;
            }

            // Right border impact imminent
            if ((pred.x >= BotWorldSensor.ArenaW - 1.6f || p.x >= BotWorldSensor.ArenaW - 1.8f) && v.x > 3.5f)
            {
                steerDir = -1;
                jumpAfter = p.y > 28f;
                return true;
            }

            // Top border impact imminent from massive upward knockback
            if ((pred.y <= 1.2f || p.y <= 1.4f) && v.y < -9.0f)
            {
                return true;
            }

            return false;
        }

        private static float ResolvePitRecoveryTargetX(in WorldSnapshot w)
        {
            if (w.SelfJumpsLeft <= 0)
            {
                if (w.LeftWallDist < 5.5f && w.LeftWallDist <= w.RightWallDist)
                    return w.SelfPosSim.x - w.LeftWallDist;
                if (w.RightWallDist < 5.5f)
                    return w.SelfPosSim.x + w.RightWallDist;
            }

            return Mathf.Clamp(w.BestSafeFloorPos.x, 9f, BotWorldSensor.ArenaW - 9f);
        }

        private void EvaluateTier2Navigation(
            in WorldSnapshot w,
            in LocomotionGoal goal,
            float dt,
            out int dir,
            out bool wantJump,
            out float jumpHoldDur,
            out bool wantFastFall,
            out bool wantMobilityBounce)
        {
            wantJump = false;
            jumpHoldDur = 0.16f;
            wantFastFall = goal.WantFastFall && !w.SelfGrounded && w.SelfPosSim.y < 27.5f && w.HasFloorBelow;
            wantMobilityBounce = false;

            if (_dirHoldTimer > 0f)
                _dirHoldTimer = Mathf.Max(0f, _dirHoldTimer - dt);

            // Urgent incoming projectile dodge breaks casual strafe hold cleanly
            if (goal.UrgentDodgeDirX != 0 || goal.UrgentDodgeVertical != 0)
            {
                dir = goal.UrgentDodgeDirX != 0 ? goal.UrgentDodgeDirX : _committedDir;
                _committedDir = dir;
                _dirHoldTimer = 0.18f;
                _neutralPauseTimer = 0f;

                if (goal.UrgentDodgeVertical < 0 && (!w.HasOverheadRoof || w.RoofDist > 2.6f))
                {
                    wantJump = CanExecuteJumpNow(in w);
                    jumpHoldDur = 0.15f;
                }
                else if (goal.UrgentDodgeVertical > 0 && !w.SelfGrounded && w.SelfPosSim.y < 28f && w.HasFloorBelow)
                {
                    wantFastFall = true;
                }
                return;
            }

            // Compute raw horizontal intent with deadband so bot rests naturally at move_x = 0 like a human
            float dx = goal.TargetPosSim.x - w.SelfPosSim.x;
            float deadband = Mathf.Max(1.1f, goal.ArrivalDeadband);
            int rawDir = Mathf.Abs(dx) <= deadband ? 0 : (dx > 0f ? 1 : -1);

            // Human strafe hysteresis + neutral finger-lift transition (eliminates 11 flips/s oscillation)
            dir = ApplyHumanStrafeHysteresis(rawDir, dt);

            // Ledge & gap discipline: either jump cleanly across the gap or stop at the platform lip
            bool walkingIntoPitLeft = dir < 0 && !w.HasFloorAheadLeft;
            bool walkingIntoPitRight = dir > 0 && !w.HasFloorAheadRight;
            if (w.SelfGrounded && (walkingIntoPitLeft || walkingIntoPitRight))
            {
                if (goal.AllowGapJump && (!w.HasOverheadRoof || w.RoofDist > 3.0f))
                {
                    wantJump = true;
                    jumpHoldDur = 0.19f;
                }
                else
                {
                    dir = 0;
                    _committedDir = 0;
                }
            }

            // Vertical climbing & responsive wall-jump chaining
            float dy = goal.TargetPosSim.y - w.SelfPosSim.y;
            bool targetSignificantlyHigher = dy < -2.6f || goal.WantClimb;
            if (targetSignificantlyHigher && (!w.HasOverheadRoof || w.RoofDist > 3.2f))
            {
                if (w.SelfGrounded)
                {
                    wantJump = true;
                    jumpHoldDur = 0.20f;
                }
                else if (w.SinceJumpReadyForWallChain() && (w.CanWallJumpLeft || w.CanWallJumpRight))
                {
                    dir = w.CanWallJumpLeft ? -1 : 1;
                    wantJump = true;
                    jumpHoldDur = 0.18f;
                }
                else if (w.SelfJumpsLeft > 0 && w.SelfVelSim.y > -3.5f && w.SelfSinceJump >= 0.18f)
                {
                    wantJump = true;
                    jumpHoldDur = 0.19f;
                }
            }

            // Step over low chest-high obstacles blocking horizontal travel
            bool blockedByLowStep = (dir < 0 && w.LeftWallDist < 1.25f) || (dir > 0 && w.RightWallDist < 1.25f);
            if (!wantJump && blockedByLowStep && (!w.HasOverheadRoof || w.RoofDist > 3.0f))
            {
                if (w.SelfGrounded || (w.SinceJumpReadyForWallChain() && NextFloat01() < _tuning.WallClimbAggression))
                {
                    wantJump = CanExecuteJumpNow(in w);
                    jumpHoldDur = 0.15f;
                }
            }

            // Active reload evasion hops (matching human ~34% jump rate during reload)
            if (goal.ActiveReloadEvasion)
            {
                _reloadHopTimer -= dt;
                if (_reloadHopTimer <= 0f)
                {
                    _reloadHopTimer = _tuning.ReloadHopIntervalSec;
                    if ((!w.HasOverheadRoof || w.RoofDist > 3.2f) && w.SelfPosSim.y < 31f && CanExecuteJumpNow(in w))
                    {
                        wantJump = true;
                        jumpHoldDur = 0.14f;
                    }
                }
            }

            // Mobility Striker proactive boundary/wall slingshot shield-bounce when safe
            if (_tuning.AllowOffensiveShieldBounce &&
                goal.AllowMobilityBounce &&
                w.SelfBlockReady &&
                !w.SelfBlocking &&
                _shieldBounceCd <= 0f &&
                w.ThreatCount == 0 &&
                w.SelfHpFrac > 0.45f)
            {
                bool nearLeftEdge = w.SelfPosSim.x < 3.6f && dx > 10f;
                bool nearRightEdge = w.SelfPosSim.x > BotWorldSensor.ArenaW - 3.6f && dx < -10f;
                if (nearLeftEdge || nearRightEdge)
                {
                    wantMobilityBounce = true;
                    dir = nearLeftEdge ? 1 : -1;
                }
            }
        }

        private int ApplyHumanStrafeHysteresis(int rawDir, float dt)
        {
            if (_neutralPauseTimer > 0f)
            {
                _neutralPauseTimer -= dt;
                if (_neutralPauseTimer <= 0f)
                {
                    _committedDir = _pendingDirAfterNeutral;
                    _dirHoldTimer = _tuning.MinStrafeHoldSec;
                    return _committedDir;
                }
                return 0;
            }

            if (rawDir == _committedDir)
                return _committedDir;

            if (_committedDir != 0 && _dirHoldTimer > 0f)
                return _committedDir;

            if (_committedDir != 0 && rawDir != 0 && rawDir != _committedDir)
            {
                _pendingDirAfterNeutral = rawDir;
                _neutralPauseTimer = _tuning.NeutralFlipPauseSec;
                _committedDir = 0;
                return 0;
            }

            _committedDir = rawDir;
            if (rawDir != 0)
                _dirHoldTimer = _tuning.MinStrafeHoldSec;
            return _committedDir;
        }

        private void ActuateMotorAndJumpEdge(
            in WorldSnapshot w,
            int desiredDir,
            bool wantJump,
            float jumpHoldDur,
            bool wantFastFall,
            float dt,
            ref LocomotionOutput output)
        {
            float targetX = Mathf.Clamp(desiredDir, -1f, 1f);
            _currentMoveX = Mathf.MoveTowards(_currentMoveX, targetX, _tuning.StickSlewPerSec * dt);
            output.MoveX = Mathf.Abs(_currentMoveX) < 0.12f ? 0f : _currentMoveX;
            output.MoveY = wantFastFall ? 1.0f : 0f;

            if (_forceReleaseOneFrame)
            {
                _forceReleaseOneFrame = false;
                _jumpHeld = false;
                _jumpHoldRemaining = 0f;
                output.JumpWasPressed = false;
                output.JumpIsPressed = false;
                return;
            }

            if (_jumpHeld)
            {
                _jumpHoldRemaining -= dt;
                bool needFreshEdgeForChain = wantJump && w.SelfSinceJump >= 0.135f && CanExecuteJumpNow(in w);
                if (needFreshEdgeForChain)
                {
                    _jumpHeld = false;
                    _jumpHoldRemaining = 0f;
                    output.JumpWasPressed = false;
                    output.JumpIsPressed = false;
                    return;
                }

                if (_jumpHoldRemaining > 0f)
                {
                    output.JumpWasPressed = false;
                    output.JumpIsPressed = true;
                    return;
                }

                _jumpHeld = false;
            }

            if (wantJump && w.SelfSinceJump >= 0.105f)
            {
                _jumpHeld = true;
                _jumpHoldRemaining = Mathf.Clamp(jumpHoldDur, 0.07f, 0.21f);
                output.JumpWasPressed = true;
                output.JumpIsPressed = true;
            }
            else
            {
                output.JumpWasPressed = false;
                output.JumpIsPressed = false;
            }
        }

        private static bool CanExecuteJumpNow(in WorldSnapshot w)
        {
            if (w.SelfSinceJump < 0.105f)
                return false;
            return w.SelfGrounded || w.SelfJumpsLeft > 0 || w.CanWallJumpLeft || w.CanWallJumpRight || w.SelfIsWallGrab;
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
    }

    internal static class WorldSnapshotJumpExtensions
    {
        public static bool SinceJumpReadyForWallChain(this in WorldSnapshot w)
        {
            return w.SelfSinceJump >= 0.15f;
        }
    }
}
