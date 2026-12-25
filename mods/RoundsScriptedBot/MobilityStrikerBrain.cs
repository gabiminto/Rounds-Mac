using System;
using UnityEngine;

namespace RoundsScriptedBot
{
    /// <summary>
    /// Mobility Striker: Fast, vertical arena acrobat and relentless flanker.
    /// Chains wall-jumps and mid-air direction reversals, uses boundary/wall shield-bounces
    /// for survival and slingshot mobility, dives aggressively into enemy reload windows,
    /// and adapts preferred range dynamically to drafted gun/block stats.
    /// </summary>
    internal sealed class MobilityStrikerBrain : IBotBrain
    {
        private const float BaseReactionSec = 0.165f;
        private const float FocusedCloseReactionSec = 0.135f;
        private const float UtilityEvalIntervalSec = 0.064f;
        private const float HysteresisBonus = 0.11f;

        private readonly BotLocomotion _locomotion;
        private readonly BotCombat _combat;

        private TacticalIntent _committedIntent = TacticalIntent.FlankHighGround;
        private bool _tier1RecoverActive;
        private string _survivalNote;

        private float _intentCommitTimer;
        private float _utilityEvalTimer;
        private int _flankSide = 1;
        private float _flankSwapTimer = 0.55f;
        private bool _wantDropFeint;
        private float _dropFeintTimer = 0.8f;
        private bool _prevOppReloading;
        private bool _prevSelfReloading;
        private bool _inCloseFocus;

        private string _statusSummary = "Initializing";

        public MobilityStrikerBrain()
        {
            _locomotion = new BotLocomotion(new LocomotionTuning
            {
                MinStrafeHoldSec = 0.28f,
                NeutralFlipPauseSec = 0.032f,
                StickSlewPerSec = 19.5f,
                ReloadHopIntervalSec = 0.34f,
                WallClimbAggression = 0.92f,
                AllowOffensiveShieldBounce = true
            });

            _combat = new BotCombat(new CombatTuning
            {
                MaxAimSlewRadSec = 11.4f,
                BaseAimNoiseRad = 0.026f,
                SpeedAimNoiseScale = 0.0015f,
                LeadVelocityScale = 0.93f,
                MaxStandardFireDist = 27.5f,
                DodgeOverBlockBias = 0.74f,
                CloseTempoBlockRange = 5.8f,
                EnableProbeBlockBait = false,
                EnablePredictiveLosBlock = false,
                MaxBankBounces = 1
            }, seed: 0xA7C3194Du);
        }

        public BotStyle Style => BotStyle.MobilityStriker;
        public string DisplayName => "Mobility Striker";
        public int ReactionDelayMs => _inCloseFocus ? 135 : 165;
        public TacticalIntent ActiveIntent => _tier1RecoverActive ? TacticalIntent.Recover : _committedIntent;
        public string StatusSummary => _statusSummary;

        public void ResetRound()
        {
            _locomotion.Reset();
            _combat.Reset();
            _committedIntent = TacticalIntent.FlankHighGround;
            _tier1RecoverActive = false;
            _survivalNote = null;
            _intentCommitTimer = 0f;
            _utilityEvalTimer = 0f;
            _flankSide = 1;
            _flankSwapTimer = 0.55f;
            _wantDropFeint = false;
            _dropFeintTimer = 0.8f;
            _prevOppReloading = false;
            _prevSelfReloading = false;
            _inCloseFocus = false;
        }

        public void StepAndInject(Player bot, Player opp, GeneralInput input, BotWorldSensor sensor, float dt)
        {
            if (Time.timeScale <= 0.001f || dt <= 0.0001f)
            {
                GeneralInputWriter.SuppressEdgePulsesOnPause(input);
                return;
            }

            if (!GeneralInputWriter.CanRunActiveCombat(bot, opp, input))
            {
                GeneralInputWriter.WriteNeutral(input);
                return;
            }

            float reactionSec = _inCloseFocus ? FocusedCloseReactionSec : BaseReactionSec;
            sensor.Capture(bot, opp, reactionSec, dt, out WorldSnapshot w);
            _inCloseFocus = w.DirectLineOfSightNow && w.DistToOpp < 15.5f;

            UpdateUtilityIntent(in w, dt);
            AdvanceAcrobaticTimers(in w, dt);

            _combat.Step(
                in w,
                sensor,
                _committedIntent,
                wantLocomotionShieldBounce: false,
                isSilenced: input.silencedInput,
                dt,
                out CombatOutput combatOut);

            LocomotionGoal goal = BuildLocomotionGoal(in w, in combatOut);
            _locomotion.Step(in w, in goal, dt, out LocomotionOutput locoOut);

            if (locoOut.WantShieldBounce && w.SelfBlockReady && !input.silencedInput)
                combatOut.ShieldWasPressed = true;

            _tier1RecoverActive = locoOut.Tier1OverrideActive;
            _survivalNote = locoOut.SurvivalReason;
            UpdateStatusText(in w, in locoOut, in combatOut);

            GeneralInputWriter.WriteFrame(input, in locoOut, in combatOut);
        }

        private void UpdateUtilityIntent(in WorldSnapshot w, float dt)
        {
            if (_intentCommitTimer > 0f)
                _intentCommitTimer = Mathf.Max(0f, _intentCommitTimer - dt);
            if (_utilityEvalTimer > 0f)
                _utilityEvalTimer = Mathf.Max(0f, _utilityEvalTimer - dt);

            bool oppStartedReload = w.Opp.Reloading && !_prevOppReloading;
            bool selfReloadChanged = w.SelfReloading != _prevSelfReloading;
            _prevOppReloading = w.Opp.Reloading;
            _prevSelfReloading = w.SelfReloading;

            bool snapInterrupt = selfReloadChanged || (oppStartedReload && !w.SelfReloading);
            if (!snapInterrupt && (_intentCommitTimer > 0f || _utilityEvalTimer > 0f))
                return;

            _utilityEvalTimer = UtilityEvalIntervalSec;

            TacticalIntent bestIntent = _committedIntent;
            float bestScore = float.NegativeInfinity;

            ScoreCandidate(TacticalIntent.TakeCoverReload, ScoreTakeCoverReload(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.DivePunish, ScoreDivePunish(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.KiteSpace, ScoreKiteSpace(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.FlankHighGround, ScoreFlankHighGround(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.Engage, ScoreEngage(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.PeekBait, ScorePeekBait(in w), ref bestIntent, ref bestScore);

            if (bestIntent != _committedIntent)
            {
                _committedIntent = bestIntent;
                _intentCommitTimer = GetCommitDurationForIntent(bestIntent);
            }
            else if (_intentCommitTimer <= 0f)
            {
                _intentCommitTimer = 0.38f;
            }
        }

        private void ScoreCandidate(TacticalIntent candidate, float rawScore, ref TacticalIntent bestIntent, ref float bestScore)
        {
            float score = rawScore + (candidate == _committedIntent ? HysteresisBonus : 0f);
            if (score > bestScore)
            {
                bestScore = score;
                bestIntent = candidate;
            }
        }

        private static float ScoreTakeCoverReload(in WorldSnapshot w)
        {
            if (w.SelfReloading)
                return w.SelfWeapon.HasSawOrCloseAura && w.SelfHpFrac > 0.55f ? 0.55f : 0.90f;
            if (w.SelfHpFrac < 0.24f && !w.SelfBlockReady)
                return 0.72f;
            return 0.05f;
        }

        private static float ScoreDivePunish(in WorldSnapshot w)
        {
            if (w.SelfReloading && !w.SelfWeapon.HasSawOrCloseAura)
                return 0.08f;
            if (w.SelfWeapon.SelfBlastDanger && w.DistToOpp < w.SelfWeapon.SafeMinFireDist + 2f)
                return 0.12f;

            float score = 0.30f;
            if (w.Opp.Reloading)
                score += 0.52f;
            if (!w.OppBlockReady)
                score += 0.22f;
            if (w.SelfWeapon.IsCloseRangeBuild || w.SelfWeapon.HasBlockAttack)
                score += 0.24f;
            if (w.OppWeapon.IsSniperLaserBuild && w.DistToOpp > 9f)
                score += 0.14f;

            return Mathf.Clamp01(score);
        }

        private static float ScoreKiteSpace(in WorldSnapshot w)
        {
            float minSafe = w.SelfWeapon.SelfBlastDanger
                ? w.SelfWeapon.SafeMinFireDist + 3.5f
                : (w.OppWeapon.HasSawOrCloseAura && !w.SelfWeapon.HasSawOrCloseAura ? 12.5f : 4.5f);

            if (w.DistToOpp >= minSafe)
                return 0.08f;

            return 0.58f + 0.36f * Mathf.Clamp01((minSafe - w.DistToOpp) / 7.5f);
        }

        private static float ScoreFlankHighGround(in WorldSnapshot w)
        {
            float verticalDrive = 0.52f;
            if (!w.DirectLineOfSightNow)
                verticalDrive += 0.20f;
            if (w.SelfPosSim.y >= w.Opp.PosSim.y - 1.0f)
                verticalDrive += 0.16f;
            if (w.OppWeapon.SelfBlastDanger || w.OppWeapon.ReflectCount > 0)
                verticalDrive += 0.12f;
            return Mathf.Clamp01(verticalDrive);
        }

        private static float ScoreEngage(in WorldSnapshot w)
        {
            if (w.SelfReloading)
                return 0.12f;

            float desiredRange = ResolveStrikerPreferredRange(in w);
            float fit = 1f - Mathf.Clamp01(Mathf.Abs(w.DistToOpp - desiredRange) / 15f);
            return 0.46f + 0.26f * fit;
        }

        private static float ScorePeekBait(in WorldSnapshot w)
        {
            if (!w.HasNearbyCover || w.SelfReloading || w.SelfHpFrac > 0.42f)
                return 0.06f;
            return w.OppWeapon.IsSniperLaserBuild ? 0.56f : 0.24f;
        }

        private static float ResolveStrikerPreferredRange(in WorldSnapshot w)
        {
            if (w.SelfWeapon.SelfBlastDanger)
                return Mathf.Max(14.5f, w.SelfWeapon.SafeMinFireDist + 4.5f);
            if (w.SelfWeapon.HasSawOrCloseAura)
                return 4.2f;
            if (w.SelfWeapon.IsCloseRangeBuild || w.SelfWeapon.HasBlockAttack)
                return 7.2f;
            if (w.SelfWeapon.IsSniperLaserBuild)
                return 16.5f;
            return 10.5f;
        }

        private static float GetCommitDurationForIntent(TacticalIntent intent)
        {
            switch (intent)
            {
                case TacticalIntent.DivePunish:
                    return 0.56f;
                case TacticalIntent.FlankHighGround:
                    return 0.52f;
                case TacticalIntent.TakeCoverReload:
                    return 0.62f;
                case TacticalIntent.KiteSpace:
                    return 0.40f;
                default:
                    return 0.45f;
            }
        }

        private void AdvanceAcrobaticTimers(in WorldSnapshot w, float dt)
        {
            _flankSwapTimer -= dt;
            if (_flankSwapTimer <= 0f)
            {
                _flankSwapTimer = _committedIntent == TacticalIntent.DivePunish ? 0.48f : 0.65f;
                if (w.SelfPosSim.x < 13f)
                    _flankSide = 1;
                else if (w.SelfPosSim.x > BotWorldSensor.ArenaW - 13f)
                    _flankSide = -1;
                else
                    _flankSide = -_flankSide;
            }

            _dropFeintTimer -= dt;
            if (_dropFeintTimer <= 0f)
            {
                _wantDropFeint = !_wantDropFeint && !w.SelfGrounded && w.SelfPosSim.y < 23f && w.HasFloorBelow;
                _dropFeintTimer = _wantDropFeint ? 0.16f : 0.95f;
            }
        }

        private LocomotionGoal BuildLocomotionGoal(in WorldSnapshot w, in CombatOutput combat)
        {
            var goal = new LocomotionGoal
            {
                ArrivalDeadband = 1.4f,
                AllowGapJump = true,
                WantClimb = false,
                WantFastFall = _wantDropFeint,
                ActiveReloadEvasion = w.SelfReloading,
                AllowMobilityBounce = true,
                UrgentDodgeDirX = combat.UrgentDodgeDirX,
                UrgentDodgeVertical = combat.UrgentDodgeVertical
            };

            float desiredRange = ResolveStrikerPreferredRange(in w);
            float awaySign = w.SelfPosSim.x >= w.Opp.PosSim.x ? 1f : -1f;
            if (w.SelfPosSim.x > BotWorldSensor.ArenaW - 11f) awaySign = -1f;
            else if (w.SelfPosSim.x < 11f) awaySign = 1f;

            switch (_committedIntent)
            {
                case TacticalIntent.TakeCoverReload:
                    // Vertical & lateral angle-break escape rather than sitting still in one corner
                    if (w.HasHighGround && Vector2.Distance(w.BestHighGroundPos, w.Opp.PosSim) > 9f)
                    {
                        goal.TargetPosSim = w.BestHighGroundPos;
                    }
                    else if (w.HasNearbyCover)
                    {
                        goal.TargetPosSim = w.BestCoverPos;
                    }
                    else
                    {
                        float evadeX = Mathf.Clamp(w.Opp.PosSim.x + awaySign * 17f, 10f, BotWorldSensor.ArenaW - 10f);
                        goal.TargetPosSim = new Vector2(evadeX, 13f);
                    }
                    goal.WantClimb = true;
                    goal.WantFastFall = false;
                    break;

                case TacticalIntent.DivePunish:
                    float diveOffset = Mathf.Max(3.6f, w.SelfWeapon.SafeMinFireDist + 1.4f);
                    if (w.SelfWeapon.HasSawOrCloseAura && !w.SelfWeapon.SelfBlastDanger)
                        diveOffset = 2.2f;

                    float diveX = Mathf.Clamp(w.Opp.PosSim.x + _flankSide * diveOffset, 8.5f, BotWorldSensor.ArenaW - 8.5f);
                    float diveY = Mathf.Max(8f, w.Opp.PosSim.y - 3.2f);
                    goal.TargetPosSim = new Vector2(diveX, diveY);
                    goal.ArrivalDeadband = 1.15f;
                    goal.WantClimb = w.SelfPosSim.y > w.Opp.PosSim.y - 1.0f;
                    break;

                case TacticalIntent.FlankHighGround:
                    // Cross-over aerial flank above opponent or wall-climb high perch
                    float crossX = Mathf.Clamp(w.Opp.PosSim.x + _flankSide * Mathf.Max(8f, desiredRange * 0.85f), 9.5f, BotWorldSensor.ArenaW - 9.5f);
                    float highY = w.HasHighGround
                        ? Mathf.Min(w.BestHighGroundPos.y, w.Opp.PosSim.y - 4.5f)
                        : Mathf.Max(7f, w.Opp.PosSim.y - 6.5f);
                    goal.TargetPosSim = new Vector2(crossX, highY);
                    goal.WantClimb = true;
                    goal.WantFastFall = false;
                    break;

                case TacticalIntent.KiteSpace:
                    float safeDist = Mathf.Max(13.5f, desiredRange + 3f);
                    float kiteX = Mathf.Clamp(w.Opp.PosSim.x + awaySign * safeDist, 9.5f, BotWorldSensor.ArenaW - 9.5f);
                    goal.TargetPosSim = new Vector2(kiteX, 14f);
                    goal.WantClimb = true;
                    break;

                case TacticalIntent.PeekBait:
                    goal.TargetPosSim = w.HasNearbyCover ? w.BestPeekPos : w.SelfPosSim;
                    goal.ArrivalDeadband = 1.3f;
                    break;

                default: // Engage: dynamic aerial/lateral strafe around preferred weapon distance
                    float sweepX = Mathf.Clamp(w.Opp.PosSim.x + _flankSide * desiredRange, 9.5f, BotWorldSensor.ArenaW - 9.5f);
                    float sweepY = Mathf.Max(9f, w.Opp.PosSim.y - 3.0f);
                    goal.TargetPosSim = new Vector2(sweepX, sweepY);
                    goal.ArrivalDeadband = 1.6f;
                    goal.WantClimb = w.SelfPosSim.y > w.Opp.PosSim.y + 1.2f;
                    break;
            }

            return goal;
        }

        private void UpdateStatusText(in WorldSnapshot w, in LocomotionOutput loco, in CombatOutput combat)
        {
            float pref = ResolveStrikerPreferredRange(in w);
            string actionNote;
            if (_tier1RecoverActive && !string.IsNullOrEmpty(_survivalNote))
                actionNote = _survivalNote;
            else if (loco.WantShieldBounce)
                actionNote = "Slingshot Shield-Bounce";
            else if (combat.UsingBankShot)
                actionNote = "Aerial Bank Shot";
            else
                actionNote = _committedIntent.ToString();

            _statusSummary = $"{w.SelfWeapon.SummaryTag} (pref {pref:0}u) · {actionNote}";
        }
    }
}
