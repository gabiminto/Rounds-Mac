using System;
using UnityEngine;

namespace RoundsScriptedBot
{
    /// <summary>
    /// Tactical Duelist: Grounded, methodical corner-fighter and patient punisher.
    /// Holds high ground and cover, jiggle-peeks ledges/boxes, fires single probe shots
    /// to bait enemy blocks, predicts blocks via LoS/cadence, immediately disengages on
    /// reload or whiffed block, and favors clean ballistic + analytical bank shots.
    /// </summary>
    internal sealed class TacticalDuelistBrain : IBotBrain
    {
        private const float BaseReactionSec = 0.180f;
        private const float FocusedLosReactionSec = 0.145f;
        private const float UtilityEvalIntervalSec = 0.082f;
        private const float HysteresisBonus = 0.18f;

        private readonly BotLocomotion _locomotion;
        private readonly BotCombat _combat;

        private TacticalIntent _committedIntent = TacticalIntent.Engage;
        private bool _tier1RecoverActive;
        private string _survivalNote;

        private float _intentCommitTimer;
        private float _utilityEvalTimer;
        private float _peekCycleTimer;
        private bool _peekExposedPhase;
        private int _strafeAnchorSign = -1;
        private float _strafeAnchorTimer;
        private bool _prevReloading;
        private bool _hadContinuousLos;

        private string _statusSummary = "Initializing";

        public TacticalDuelistBrain()
        {
            _locomotion = new BotLocomotion(new LocomotionTuning
            {
                MinStrafeHoldSec = 0.45f,
                NeutralFlipPauseSec = 0.052f,
                StickSlewPerSec = 15.0f,
                ReloadHopIntervalSec = 0.46f,
                WallClimbAggression = 0.45f,
                AllowOffensiveShieldBounce = false
            });

            _combat = new BotCombat(new CombatTuning
            {
                MaxAimSlewRadSec = 9.8f,
                BaseAimNoiseRad = 0.017f,
                SpeedAimNoiseScale = 0.0011f,
                LeadVelocityScale = 0.89f,
                MaxStandardFireDist = 32.0f,
                DodgeOverBlockBias = 0.68f,
                CloseTempoBlockRange = 4.6f,
                EnableProbeBlockBait = true,
                EnablePredictiveLosBlock = true,
                MaxBankBounces = 2
            }, seed: 0x51A7D201u);
        }

        public BotStyle Style => BotStyle.TacticalDuelist;
        public string DisplayName => "Tactical Duelist";
        public int ReactionDelayMs => _hadContinuousLos ? 145 : 180;
        public TacticalIntent ActiveIntent => _tier1RecoverActive ? TacticalIntent.Recover : _committedIntent;
        public string StatusSummary => _statusSummary;

        public void ResetRound()
        {
            _locomotion.Reset();
            _combat.Reset();
            _committedIntent = TacticalIntent.Engage;
            _tier1RecoverActive = false;
            _survivalNote = null;
            _intentCommitTimer = 0f;
            _utilityEvalTimer = 0f;
            _peekCycleTimer = 0f;
            _peekExposedPhase = true;
            _strafeAnchorTimer = 0f;
            _prevReloading = false;
            _hadContinuousLos = false;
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

            float reactionSec = _hadContinuousLos ? FocusedLosReactionSec : BaseReactionSec;
            sensor.Capture(bot, opp, reactionSec, dt, out WorldSnapshot w);
            _hadContinuousLos = w.DirectLineOfSightNow;

            UpdateUtilityIntent(in w, dt);
            AdvancePeekAndAnchorTimers(in w, dt);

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
            UpdateStatusText(in w, in combatOut);

            GeneralInputWriter.WriteFrame(input, in locoOut, in combatOut);
        }

        private void UpdateUtilityIntent(in WorldSnapshot w, float dt)
        {
            if (_intentCommitTimer > 0f)
                _intentCommitTimer = Mathf.Max(0f, _intentCommitTimer - dt);
            if (_utilityEvalTimer > 0f)
                _utilityEvalTimer = Mathf.Max(0f, _utilityEvalTimer - dt);

            // Immediate tactical interrupts: start of reload or whiffed block forces instant cover/disengage re-score
            bool enteredReload = w.SelfReloading && !_prevReloading;
            _prevReloading = w.SelfReloading;

            bool urgentInterrupt = enteredReload ||
                                   (w.SelfJustWhiffedBlock && _committedIntent != TacticalIntent.TakeCoverReload) ||
                                   (!w.SelfReloading && _committedIntent == TacticalIntent.TakeCoverReload && !w.SelfJustWhiffedBlock);

            if (!urgentInterrupt && (_intentCommitTimer > 0f || _utilityEvalTimer > 0f))
                return;

            _utilityEvalTimer = UtilityEvalIntervalSec;

            TacticalIntent bestIntent = _committedIntent;
            float bestScore = float.NegativeInfinity;

            ScoreCandidate(TacticalIntent.TakeCoverReload, ScoreTakeCoverReload(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.KiteSpace, ScoreKiteSpace(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.DivePunish, ScoreDivePunish(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.PeekBait, ScorePeekBait(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.FlankHighGround, ScoreFlankHighGround(in w), ref bestIntent, ref bestScore);
            ScoreCandidate(TacticalIntent.Engage, ScoreEngage(in w), ref bestIntent, ref bestScore);

            if (bestIntent != _committedIntent)
            {
                _committedIntent = bestIntent;
                _intentCommitTimer = GetCommitDurationForIntent(bestIntent);
            }
            else if (_intentCommitTimer <= 0f)
            {
                _intentCommitTimer = 0.55f;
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
                return 0.96f;
            if (w.SelfJustWhiffedBlock && !w.Opp.Reloading)
                return 0.88f;
            if (w.SelfHpFrac < 0.30f && !w.SelfBlockReady && w.HasNearbyCover)
                return 0.72f;
            return 0.05f;
        }

        private static float ScoreKiteSpace(in WorldSnapshot w)
        {
            float minSafe = Mathf.Max(8.0f, w.SelfWeapon.SafeMinFireDist + 2.5f);
            if (w.OppWeapon.HasSawOrCloseAura || w.OppWeapon.IsCloseRangeBuild)
                minSafe = Mathf.Max(minSafe, 14.5f);

            if (w.DistToOpp >= minSafe)
                return 0.10f;

            float urgency = Mathf.Clamp01((minSafe - w.DistToOpp) / 9.0f);
            return 0.52f + 0.40f * urgency;
        }

        private static float ScoreDivePunish(in WorldSnapshot w)
        {
            if (w.SelfReloading || w.SelfCurrentAmmo <= 0 || w.SelfHpFrac < 0.32f)
                return 0.05f;

            float punishWindow = 0f;
            if (w.Opp.Reloading)
                punishWindow += 0.48f;
            if (!w.OppBlockReady && w.Opp.BlockCdRem > 1.3f)
                punishWindow += 0.32f;
            if (w.Opp.HpFrac < 0.35f && w.SelfHpFrac > 0.55f)
                punishWindow += 0.16f;

            if (punishWindow < 0.25f || w.DistToOpp > 32f)
                return 0.12f;

            return Mathf.Clamp01(0.36f + punishWindow);
        }

        private static float ScorePeekBait(in WorldSnapshot w)
        {
            if (w.SelfReloading || !w.HasNearbyCover)
                return 0.08f;

            float score = 0.44f;
            if (w.OppBlockReady)
                score += 0.22f;
            if (w.OppWeapon.IsSniperLaserBuild || w.OppWeapon.SelfBlastDanger)
                score += 0.18f;
            if (w.SelfWeapon.ReflectCount > 0)
                score += 0.08f;
            return Mathf.Clamp01(score);
        }

        private static float ScoreFlankHighGround(in WorldSnapshot w)
        {
            if (!w.HasHighGround)
                return 0.14f;

            float heightDisadvantage = Mathf.Clamp01((w.SelfPosSim.y - w.Opp.PosSim.y) / 8.0f);
            float lowInArena = Mathf.Clamp01((w.SelfPosSim.y - 22.0f) / 10.0f);
            return 0.38f + 0.32f * heightDisadvantage + 0.18f * lowInArena;
        }

        private static float ScoreEngage(in WorldSnapshot w)
        {
            if (w.SelfReloading)
                return 0.10f;

            float rangeErr = Mathf.Abs(w.DistToOpp - Mathf.Max(13.5f, w.SelfWeapon.PreferredRange));
            float rangeFit = 1f - Mathf.Clamp01(rangeErr / 18f);
            return 0.42f + 0.24f * rangeFit + (w.DirectLineOfSightNow ? 0.08f : 0f);
        }

        private static float GetCommitDurationForIntent(TacticalIntent intent)
        {
            switch (intent)
            {
                case TacticalIntent.TakeCoverReload:
                    return 0.95f;
                case TacticalIntent.PeekBait:
                    return 1.05f;
                case TacticalIntent.FlankHighGround:
                    return 0.90f;
                case TacticalIntent.KiteSpace:
                    return 0.72f;
                case TacticalIntent.DivePunish:
                    return 0.78f;
                default:
                    return 0.85f;
            }
        }

        private void AdvancePeekAndAnchorTimers(in WorldSnapshot w, float dt)
        {
            _peekCycleTimer -= dt;
            if (_peekCycleTimer <= 0f)
            {
                _peekExposedPhase = !_peekExposedPhase;
                _peekCycleTimer = _peekExposedPhase ? 0.44f : 0.52f;
            }

            _strafeAnchorTimer -= dt;
            if (_strafeAnchorTimer <= 0f)
            {
                _strafeAnchorTimer = 0.95f;
                if (w.SelfPosSim.x < 18f)
                    _strafeAnchorSign = 1;
                else if (w.SelfPosSim.x > BotWorldSensor.ArenaW - 18f)
                    _strafeAnchorSign = -1;
                else
                    _strafeAnchorSign = -_strafeAnchorSign;
            }
        }

        private LocomotionGoal BuildLocomotionGoal(in WorldSnapshot w, in CombatOutput combat)
        {
            var goal = new LocomotionGoal
            {
                ArrivalDeadband = 2.1f,
                AllowGapJump = false,
                WantClimb = false,
                WantFastFall = false,
                ActiveReloadEvasion = w.SelfReloading,
                AllowMobilityBounce = false,
                UrgentDodgeDirX = combat.UrgentDodgeDirX,
                UrgentDodgeVertical = combat.UrgentDodgeVertical
            };

            float awaySign = w.SelfPosSim.x >= w.Opp.PosSim.x ? 1f : -1f;
            if (w.SelfPosSim.x > BotWorldSensor.ArenaW - 12f) awaySign = -1f;
            else if (w.SelfPosSim.x < 12f) awaySign = 1f;

            switch (_committedIntent)
            {
                case TacticalIntent.TakeCoverReload:
                    if (w.HasNearbyCover)
                    {
                        goal.TargetPosSim = w.BestCoverPos;
                        goal.AllowGapJump = Mathf.Abs(w.BestCoverPos.x - w.SelfPosSim.x) > 4.5f;
                        goal.WantClimb = w.BestCoverPos.y < w.SelfPosSim.y - 2.4f;
                    }
                    else if (w.HasHighGround)
                    {
                        goal.TargetPosSim = w.BestHighGroundPos;
                        goal.AllowGapJump = true;
                        goal.WantClimb = true;
                    }
                    else
                    {
                        float retreatX = Mathf.Clamp(w.Opp.PosSim.x + awaySign * 19f, 11f, BotWorldSensor.ArenaW - 11f);
                        goal.TargetPosSim = new Vector2(retreatX, 18f);
                        goal.AllowGapJump = true;
                    }
                    goal.ArrivalDeadband = 1.6f;
                    break;

                case TacticalIntent.PeekBait:
                    bool duckCover = !_peekExposedPhase || combat.WaitingOnProbeBait || w.Opp.Blocking;
                    goal.TargetPosSim = duckCover ? w.BestCoverPos : w.BestPeekPos;
                    goal.ArrivalDeadband = 1.25f;
                    goal.AllowGapJump = false;
                    goal.WantClimb = goal.TargetPosSim.y < w.SelfPosSim.y - 2.4f;
                    break;

                case TacticalIntent.FlankHighGround:
                    goal.TargetPosSim = w.HasHighGround
                        ? w.BestHighGroundPos
                        : new Vector2(Mathf.Clamp(BotWorldSensor.ArenaW * 0.5f, 16f, 55f), 16f);
                    goal.ArrivalDeadband = 2.0f;
                    goal.AllowGapJump = true;
                    goal.WantClimb = true;
                    break;

                case TacticalIntent.KiteSpace:
                    float kiteDist = Mathf.Max(16.5f, w.SelfWeapon.PreferredRange + 3f);
                    float kiteX = Mathf.Clamp(w.Opp.PosSim.x + awaySign * kiteDist, 10f, BotWorldSensor.ArenaW - 10f);
                    goal.TargetPosSim = new Vector2(kiteX, Mathf.Min(w.SelfPosSim.y, 20f));
                    goal.ArrivalDeadband = 2.2f;
                    goal.AllowGapJump = true;
                    goal.WantClimb = w.Opp.PosSim.y < w.SelfPosSim.y + 1.5f;
                    break;

                case TacticalIntent.DivePunish:
                    float punishDist = Mathf.Max(9.5f, w.SelfWeapon.SafeMinFireDist + 3.5f);
                    float punishSide = w.SelfPosSim.x <= w.Opp.PosSim.x ? -1f : 1f;
                    float punishX = Mathf.Clamp(w.Opp.PosSim.x + punishSide * punishDist, 10f, BotWorldSensor.ArenaW - 10f);
                    goal.TargetPosSim = new Vector2(punishX, Mathf.Max(10f, w.Opp.PosSim.y - 2.5f));
                    goal.ArrivalDeadband = 2.4f;
                    goal.AllowGapJump = true;
                    goal.WantClimb = w.Opp.PosSim.y < w.SelfPosSim.y - 2.0f;
                    break;

                default: // Engage: calm disciplined spacing with natural grounded pauses
                    float prefDist = Mathf.Clamp(w.SelfWeapon.PreferredRange + 1.5f, 12.5f, 23f);
                    float side = w.SelfPosSim.x <= w.Opp.PosSim.x ? -1f : 1f;
                    float baseStandX = w.Opp.PosSim.x + side * prefDist + _strafeAnchorSign * 2.2f;
                    float clampedX = Mathf.Clamp(baseStandX, 11f, BotWorldSensor.ArenaW - 11f);
                    goal.TargetPosSim = new Vector2(clampedX, Mathf.Min(w.Opp.PosSim.y - 1.5f, 22f));
                    goal.ArrivalDeadband = 2.5f;
                    goal.AllowGapJump = Mathf.Abs(clampedX - w.SelfPosSim.x) > 8.5f;
                    goal.WantClimb = w.SelfPosSim.y > w.Opp.PosSim.y + 3.5f;
                    break;
            }

            return goal;
        }

        private void UpdateStatusText(in WorldSnapshot w, in CombatOutput combat)
        {
            string modeNote = _tier1RecoverActive && !string.IsNullOrEmpty(_survivalNote)
                ? _survivalNote
                : (combat.UsingBankShot ? "Bank Shot" : (combat.WaitingOnProbeBait ? "Block-Bait Probe" : _committedIntent.ToString()));

            _statusSummary = $"{w.SelfWeapon.SummaryTag} (pref {w.SelfWeapon.PreferredRange:0}u) · {modeNote}";
        }
    }
}
