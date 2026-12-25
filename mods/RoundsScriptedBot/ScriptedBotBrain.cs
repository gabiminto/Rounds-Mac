using System;
using UnityEngine;

namespace RoundsScriptedBot
{
    public enum BotDifficulty
    {
        T0Novice,
        T1Casual,
        T2Skilled,
        T3Ace
    }

    public enum BotArchetype
    {
        Rusher,
        CoverPeeker,
        AerialKiter,
        BaitPunisher,
        CautiousReloader
    }

    public enum BotFsmState
    {
        Engage,
        PeekFire,
        ReloadRetreat,
        Punish,
        Recover
    }

    internal struct DifficultyProfile
    {
        public int ReactionMinTicks60;
        public int ReactionMaxTicks60;
        public float AimSlewRadS;
        public float AimJitterSigma;
        public float LeadScale;
        public float LeadNoiseRad;
        public float ReversalLagSecs;
        public int ThreatK;
        public float BlockWhiffProb;
        public float BlockPanicMargin;
        public float BlockIntentCooldown;
        public float DodgeCrispness;
        public float DodgeSaveBlockProb;
        public bool BankEnabled;
        public int BankMaxRays;
        public float BankNoiseRad;
        public float BankCooldownSecs;
        public bool OwnCardTactics;
        public bool OppCardCounters;
        public float RemoteSlewUnitsS;

        public static DifficultyProfile For(BotDifficulty tier)
        {
            switch (tier)
            {
                case BotDifficulty.T0Novice:
                    return new DifficultyProfile
                    {
                        ReactionMinTicks60 = 20, // ~333-400ms
                        ReactionMaxTicks60 = 24,
                        AimSlewRadS = 5.5f,
                        AimJitterSigma = 0.022f,
                        LeadScale = 0.62f,
                        LeadNoiseRad = 0.11f,
                        ReversalLagSecs = 0.22f,
                        ThreatK = 2,
                        BlockWhiffProb = 0.40f,
                        BlockPanicMargin = 1.25f,
                        BlockIntentCooldown = 0.40f,
                        DodgeCrispness = 0.35f,
                        DodgeSaveBlockProb = 0.0f,
                        BankEnabled = false,
                        BankMaxRays = 0,
                        BankNoiseRad = 0.25f,
                        BankCooldownSecs = 2.0f,
                        OwnCardTactics = true,
                        OppCardCounters = false,
                        RemoteSlewUnitsS = 18.0f
                    };
                case BotDifficulty.T1Casual:
                    return new DifficultyProfile
                    {
                        ReactionMinTicks60 = 15, // ~250-300ms
                        ReactionMaxTicks60 = 18,
                        AimSlewRadS = 7.5f,
                        AimJitterSigma = 0.013f,
                        LeadScale = 0.76f,
                        LeadNoiseRad = 0.060f,
                        ReversalLagSecs = 0.15f,
                        ThreatK = 3,
                        BlockWhiffProb = 0.25f,
                        BlockPanicMargin = 0.85f,
                        BlockIntentCooldown = 0.30f,
                        DodgeCrispness = 0.60f,
                        DodgeSaveBlockProb = 0.15f,
                        BankEnabled = true,
                        BankMaxRays = 4,
                        BankNoiseRad = 0.21f,
                        BankCooldownSecs = 0.90f,
                        OwnCardTactics = true,
                        OppCardCounters = false,
                        RemoteSlewUnitsS = 26.0f
                    };
                case BotDifficulty.T3Ace:
                    return new DifficultyProfile
                    {
                        ReactionMinTicks60 = 10, // ~167-200ms; capped at 10.5 rad/s (zero cheats)
                        ReactionMaxTicks60 = 12,
                        AimSlewRadS = 10.5f,
                        AimJitterSigma = 0.0035f,
                        LeadScale = 0.94f,
                        LeadNoiseRad = 0.012f,
                        ReversalLagSecs = 0.05f,
                        ThreatK = 5,
                        BlockWhiffProb = 0.05f,
                        BlockPanicMargin = 0.20f,
                        BlockIntentCooldown = 0.20f,
                        DodgeCrispness = 1.00f,
                        DodgeSaveBlockProb = 0.45f,
                        BankEnabled = true,
                        BankMaxRays = 8,
                        BankNoiseRad = 0.052f,
                        BankCooldownSecs = 0.25f,
                        OwnCardTactics = true,
                        OppCardCounters = true,
                        RemoteSlewUnitsS = 42.0f
                    };
                case BotDifficulty.T2Skilled:
                default:
                    return new DifficultyProfile
                    {
                        ReactionMinTicks60 = 11, // ~183-233ms
                        ReactionMaxTicks60 = 14,
                        AimSlewRadS = 9.5f,
                        AimJitterSigma = 0.006f,
                        LeadScale = 0.86f,
                        LeadNoiseRad = 0.025f,
                        ReversalLagSecs = 0.09f,
                        ThreatK = 4,
                        BlockWhiffProb = 0.12f,
                        BlockPanicMargin = 0.45f,
                        BlockIntentCooldown = 0.22f,
                        DodgeCrispness = 0.85f,
                        DodgeSaveBlockProb = 0.28f,
                        BankEnabled = true,
                        BankMaxRays = 6,
                        BankNoiseRad = 0.105f,
                        BankCooldownSecs = 0.45f,
                        OwnCardTactics = true,
                        OppCardCounters = true,
                        RemoteSlewUnitsS = 34.0f
                    };
            }
        }
    }

    internal struct ArchetypeParams
    {
        public float PreferredRange;
        public float StrafeAgility;
        public float CoverAffinity;
        public float AerialBias;
        public float BaitPatience;
        public float ReloadCoverThresh;
        public float OffensiveBlockBias;
        public float BankShotWeight;

        public static ArchetypeParams For(BotArchetype arch)
        {
            switch (arch)
            {
                case BotArchetype.Rusher:
                    return new ArchetypeParams
                    {
                        PreferredRange = 7.5f,
                        StrafeAgility = 0.82f,
                        CoverAffinity = 0.18f,
                        AerialBias = 0.42f,
                        BaitPatience = 0.15f,
                        ReloadCoverThresh = 0.12f,
                        OffensiveBlockBias = 0.72f,
                        BankShotWeight = 0.22f
                    };
                case BotArchetype.CoverPeeker:
                    return new ArchetypeParams
                    {
                        PreferredRange = 18.5f,
                        StrafeAgility = 0.55f,
                        CoverAffinity = 0.88f,
                        AerialBias = 0.24f,
                        BaitPatience = 0.48f,
                        ReloadCoverThresh = 0.34f,
                        OffensiveBlockBias = 0.22f,
                        BankShotWeight = 0.65f
                    };
                case BotArchetype.AerialKiter:
                    return new ArchetypeParams
                    {
                        PreferredRange = 15.0f,
                        StrafeAgility = 0.88f,
                        CoverAffinity = 0.32f,
                        AerialBias = 0.90f,
                        BaitPatience = 0.30f,
                        ReloadCoverThresh = 0.24f,
                        OffensiveBlockBias = 0.28f,
                        BankShotWeight = 0.40f
                    };
                case BotArchetype.CautiousReloader:
                    return new ArchetypeParams
                    {
                        PreferredRange = 17.0f,
                        StrafeAgility = 0.62f,
                        CoverAffinity = 0.78f,
                        AerialBias = 0.36f,
                        BaitPatience = 0.40f,
                        ReloadCoverThresh = 0.42f,
                        OffensiveBlockBias = 0.18f,
                        BankShotWeight = 0.48f
                    };
                case BotArchetype.BaitPunisher:
                default:
                    return new ArchetypeParams
                    {
                        PreferredRange = 13.5f,
                        StrafeAgility = 0.74f,
                        CoverAffinity = 0.50f,
                        AerialBias = 0.44f,
                        BaitPatience = 0.84f,
                        ReloadCoverThresh = 0.22f,
                        OffensiveBlockBias = 0.46f,
                        BankShotWeight = 0.42f
                    };
            }
        }
    }

    internal struct TacticalModifiers
    {
        public float RangeDelta;
        public float BlockBeforeFire;
        public float OffensiveBlockBonus;
        public float ReloadRushBonus;
        public float StandStillBonus;
        public float KiteBonus;
        public float MagDumpBonus;
        public float BankBonus;
        public float TeleportAggro;
        public string ActiveSummary;
    }

    /// <summary>
    /// Phase 3+ human-like, card-aware scripted bot controller for ROUNDS Local 1v1.
    /// Zero cheats: obeys 60 Hz reaction-delay buffer, 15 Hz decision cadence,
    /// proportional aim slew + OU jitter, 15 Hz delayed Remote steering,
    /// capped-K noisy threat blocking + reactive dodge steering, safe-ground pit/border awareness,
    /// short-term obstacle memory, purposeful wall-jump platforming, and additive card tactics.
    /// </summary>
    internal sealed class ScriptedBotBrain
    {
        private const float SIM_DT = 1f / 60f;
        private const float DECISION_INTERVAL = 4f * SIM_DT; // 15 Hz (66.67 ms)
        private const float HORIZ_SMOOTH_ACCEL = 12.5f;      // Responsive ~80ms stick ramp

        private readonly ScriptedWorldReader _reader = new ScriptedWorldReader();
        private readonly System.Random _rng = new System.Random();

        private float _obsAccum;
        private float _decisionAccum;

        // Motor aim state (SIM coords, Y-down)
        private float _baseAimAngle = Mathf.PI;
        private float _targetAimAngle = Mathf.PI;
        private float _ouJitter;
        private int _roundReactionOffset;

        // Tracking inertia & cooldowns (human-bounded)
        private Vector2 _trackedOppVel;
        private float _blockIntentCd;
        private float _bankCd;
        private float _baitHoldTimer;
        private float _fsmTimer;
        private float _strafeSign = 1f;
        private float _strafeSwitchTimer;
        private Vector2 _remoteCursorSim;
        private bool _hasRemoteCursor;
        private float _remoteOrbitTimer;

        // Safe-ground Recover target hysteresis
        private float _recoverTargetX;
        private float _recoverLockTimer;
        private bool _hasRecoverTarget;

        // Cached 15 Hz decision outputs & 60 Hz smoothed horizontal motor state
        private float _targetMoveDirX;
        private float _moveDirX;
        private bool _emergencyMoveOverride;
        private bool _wantJump;
        private bool _wantShoot;
        private bool _wantBlock;
        private Vector2 _remoteTargetUnity;
        private bool _hasRemoteTarget;

        // Edge-detection button memory
        private bool _prevJump;
        private bool _prevShoot;
        private bool _prevBlock;
        private float _jumpHoldTimer;
        private float _jumpCooldown;

        // Wall-stuck detection & short-term blocked-wall memory
        private Vector2 _stuckAnchorPos;
        private float _stuckTimer;
        private float _unstickTimer;
        private float _unstickDir;
        private bool _unstickClimbing;
        private Vector2 _blockedWallPos;
        private float _blockedWallSide;
        private float _blockedWallTimer;
        private int _blockedWallClimbAttempts;

        // Combat transition state
        private bool _wasCombatActive;
        private bool _needInitialAimSnap = true;

        // Active runtime state for F8 overlay
        public BotArchetype ActiveArchetype { get; private set; } = BotArchetype.BaitPunisher;
        public BotFsmState ActiveFsmState { get; private set; } = BotFsmState.Engage;
        public int EffectiveReactionMs { get; private set; } = 200;
        public string ActiveTacticsSummary { get; private set; } = "Vanilla";

        public void SelectArchetypeForMatch(BotArchetype? forced)
        {
            if (forced.HasValue)
            {
                ActiveArchetype = forced.Value;
                return;
            }

            var all = (BotArchetype[])Enum.GetValues(typeof(BotArchetype));
            ActiveArchetype = all[_rng.Next(all.Length)];
        }

        public void ResetRound()
        {
            _reader.Reset();
            _obsAccum = 0f;
            _decisionAccum = 0f;
            _baseAimAngle = Mathf.PI;
            _targetAimAngle = Mathf.PI;
            _ouJitter = 0f;
            _trackedOppVel = Vector2.zero;
            _blockIntentCd = 0f;
            _bankCd = 0f;
            _baitHoldTimer = 0f;
            _fsmTimer = RandRange(0.45f, 1.05f);
            ActiveFsmState = BotFsmState.Engage;
            _strafeSign = _rng.NextDouble() < 0.5 ? -1f : 1f;
            _strafeSwitchTimer = RandRange(0.45f, 1.15f);
            _hasRemoteCursor = false;
            _remoteOrbitTimer = 0f;

            _recoverTargetX = ScriptedWorldReader.ARENA_W * 0.5f;
            _recoverLockTimer = 0f;
            _hasRecoverTarget = false;

            _targetMoveDirX = 0f;
            _moveDirX = 0f;
            _emergencyMoveOverride = false;
            _wantJump = false;
            _wantShoot = false;
            _wantBlock = false;
            _prevJump = false;
            _prevShoot = false;
            _prevBlock = false;
            _jumpHoldTimer = 0f;
            _jumpCooldown = 0f;

            _stuckAnchorPos = Vector2.zero;
            _stuckTimer = 0f;
            _unstickTimer = 0f;
            _unstickDir = 1f;
            _unstickClimbing = false;
            _blockedWallPos = Vector2.zero;
            _blockedWallSide = 0f;
            _blockedWallTimer = 0f;
            _blockedWallClimbAttempts = 0;

            _hasRemoteTarget = false;
            _wasCombatActive = false;
            _needInitialAimSnap = true;
            _roundReactionOffset = _rng.Next(-1, 2);
            ActiveTacticsSummary = "Vanilla";
        }

        public void StepAndInject(
            GeneralInput input,
            Player bot,
            Player opp,
            BotDifficulty difficulty,
            BotArchetype? forcedArchetype,
            float dt)
        {
            if (input == null || bot == null || opp == null)
                return;

            // Pause guard: never advance timers, slew, or pollute the reaction ring buffer while paused
            if (Time.timeScale <= 0.001f || dt <= 0.0001f)
            {
                SuppressEdgePulses(input);
                return;
            }

            if (forcedArchetype.HasValue)
                ActiveArchetype = forcedArchetype.Value;

            dt = Mathf.Clamp(dt, 0.001f, 0.05f);
            DifficultyProfile prof = DifficultyProfile.For(difficulty);

            bool combatActive =
                !GameManager.lockInput &&
                bot.data != null &&
                bot.data.isPlaying &&
                !bot.data.dead &&
                opp.data != null &&
                !opp.data.dead &&
                !input.stunnedInput;

            if (!combatActive)
            {
                _wasCombatActive = false;
                _needInitialAimSnap = true;
                ClearInput(input);
                return;
            }

            if (!_wasCombatActive || _needInitialAimSnap)
                InitializeCombatEngagement(bot, opp);

            // 1. Capture 60 Hz snapshot into reaction-delay ring buffer
            _obsAccum += dt;
            int obsSteps = 0;
            while (_obsAccum >= SIM_DT && obsSteps < 3)
            {
                _obsAccum -= SIM_DT;
                _reader.CaptureTick(bot, opp);
                obsSteps++;
            }

            // 2. Tick human timers
            TickTimers(dt);

            // 3. 15 Hz scripted decision using ONLY reaction-delayed snapshot
            _decisionAccum += dt;
            if (_decisionAccum >= DECISION_INTERVAL)
            {
                _decisionAccum %= DECISION_INTERVAL;
                int baseDelay = (prof.ReactionMinTicks60 + prof.ReactionMaxTicks60) / 2;
                int maxSlot = Mathf.Min(prof.ReactionMaxTicks60, ScriptedWorldReader.RING_SIZE - 1);
                int delayTicks = Mathf.Clamp(baseDelay + _roundReactionOffset, prof.ReactionMinTicks60, maxSlot);
                EffectiveReactionMs = Mathf.RoundToInt(delayTicks * (1000f / 60f));

                ScriptedSnapshot snap = _reader.GetDelayed(delayTicks);
                UpdateBotAi(snap, prof, ArchetypeParams.For(ActiveArchetype), DECISION_INTERVAL);
            }

            // 4. Proportional human aim slew (capped <= 10.5 rad/s) + OU micro-jitter
            Vector3 unityAim = StepHumanAim(bot, prof, dt);

            // 5. Smooth horizontal steering (bypassed on emergency border/pit/dodge overrides) & write input
            if (_emergencyMoveOverride)
                _moveDirX = _targetMoveDirX;
            else
                _moveDirX = Mathf.MoveTowards(_moveDirX, _targetMoveDirX, HORIZ_SMOOTH_ACCEL * dt);

            WriteGeneralInput(input, unityAim, dt);
        }

        private void InitializeCombatEngagement(Player bot, Player opp)
        {
            Vector2 delta = opp.transform.position - bot.transform.position;
            if (delta.sqrMagnitude > 1e-6f)
            {
                float simBearing = Mathf.Atan2(-delta.y, delta.x);
                _baseAimAngle = simBearing;
                _targetAimAngle = simBearing;
            }

            _ouJitter = 0f;
            _trackedOppVel = Vector2.zero;
            _targetMoveDirX = 0f;
            _moveDirX = 0f;
            _emergencyMoveOverride = false;
            _jumpHoldTimer = 0f;
            _wantJump = false;
            _wantShoot = false;
            _wantBlock = false;
            _hasRemoteTarget = false;
            _hasRemoteCursor = false;
            _hasRecoverTarget = false;
            _blockedWallTimer = 0f;
            _blockedWallClimbAttempts = 0;
            _decisionAccum = DECISION_INTERVAL;
            _reader.Reset();
            _reader.CaptureTick(bot, opp);
            _obsAccum = 0f;
            _wasCombatActive = true;
            _needInitialAimSnap = false;
        }

        private void TickTimers(float dt)
        {
            _blockIntentCd = Mathf.Max(0f, _blockIntentCd - dt);
            _bankCd = Mathf.Max(0f, _bankCd - dt);
            _baitHoldTimer = Mathf.Max(0f, _baitHoldTimer - dt);
            _fsmTimer = Mathf.Max(0f, _fsmTimer - dt);
            _strafeSwitchTimer = Mathf.Max(0f, _strafeSwitchTimer - dt);
            _jumpCooldown = Mathf.Max(0f, _jumpCooldown - dt);
            _unstickTimer = Mathf.Max(0f, _unstickTimer - dt);
            _recoverLockTimer = Mathf.Max(0f, _recoverLockTimer - dt);
            _blockedWallTimer = Mathf.Max(0f, _blockedWallTimer - dt);
        }

        private Vector3 StepHumanAim(Player bot, DifficultyProfile prof, float dt)
        {
            float maxSlew = prof.AimSlewRadS * dt;
            float diff = WrapAngle(_targetAimAngle - _baseAimAngle);
            float propFactor = 1f - Mathf.Pow(1f - 0.28f, dt / SIM_DT);
            float slew = Mathf.Clamp(diff * propFactor, -maxSlew, maxSlew);
            _baseAimAngle = WrapAngle(_baseAimAngle + slew);

            float turnFrac = Mathf.Clamp01(Mathf.Abs(slew) / Mathf.Max(maxSlew, 1e-5f));
            float sigma = prof.AimJitterSigma * (1f + 0.5f * turnFrac) * Mathf.Sqrt(dt / SIM_DT);
            float decay = 0.08f * (dt / SIM_DT);
            _ouJitter += -decay * _ouJitter + sigma * SampleStandardNormal();
            _ouJitter = Mathf.Clamp(_ouJitter, -0.06f, 0.06f);

            float actualSimAngle = _baseAimAngle + _ouJitter;
            Vector3 unityAim = new Vector3(Mathf.Cos(actualSimAngle), -Mathf.Sin(actualSimAngle), 0f);

            if (_hasRemoteTarget && !_wantShoot)
            {
                Vector2 toRemote = _remoteTargetUnity - (Vector2)bot.transform.position;
                if (toRemote.sqrMagnitude > 0.04f)
                {
                    Vector2 dir = toRemote.normalized;
                    unityAim = new Vector3(dir.x, dir.y, 0f);
                }
            }

            return unityAim;
        }

        private void WriteGeneralInput(GeneralInput input, Vector3 unityAim, float dt)
        {
            float deadzonedMove = Mathf.Abs(_moveDirX) < 0.12f ? 0f : _moveDirX;
            input.direction = new Vector3(deadzonedMove, 0f, 0f);
            if (Mathf.Abs(deadzonedMove) >= 0.12f)
                input.latestPressedDirection = input.direction;

            input.aimDirection = unityAim;
            input.lastAimDirection = unityAim;

            // Reliable jump edge state machine: forces a 1-frame release if a new jump arrives while held
            bool jumpPulse = false;
            bool jumpNow = false;
            if (_wantJump)
            {
                if (!_prevJump)
                {
                    jumpPulse = true;
                    jumpNow = true;
                    _wantJump = false;
                }
            }
            else if (_jumpHoldTimer > 0f)
            {
                jumpNow = true;
            }

            if (_jumpHoldTimer > 0f)
                _jumpHoldTimer = Mathf.Max(0f, _jumpHoldTimer - dt);

            input.jumpWasPressed = jumpPulse;
            input.jumpIsPressed = jumpNow;
            _prevJump = jumpNow;

            bool canAct = !input.silencedInput;
            bool shootNow = canAct && _wantShoot;
            input.shootWasPressed = shootNow && !_prevShoot;
            input.shootIsPressed = shootNow;
            input.shootWasReleased = !shootNow && _prevShoot;
            _prevShoot = shootNow;

            bool blockNow = canAct && _wantBlock;
            input.shieldWasPressed = blockNow && !_prevBlock;
            _prevBlock = blockNow;

            input.acceptWasPressed = false;
        }

        private void UpdateBotAi(ScriptedSnapshot s, DifficultyProfile prof, ArchetypeParams arch, float stepDt)
        {
            Vector2 toOpp = s.OppPosSim - s.SelfPosSim;
            float dist = Mathf.Max(0.25f, toOpp.magnitude);
            float dirToOppX = toOpp.x >= 0f ? 1f : -1f;

            // 1. Exponential velocity tracking inertia
            float alpha = 1f - Mathf.Exp(-stepDt / Mathf.Max(0.03f, prof.ReversalLagSecs));
            _trackedOppVel = Vector2.Lerp(_trackedOppVel, s.OppVelSim, alpha);

            // 2. Card-aware additive tactical modifiers
            TacticalModifiers mods = ComputeCardModifiers(s, prof);
            ActiveTacticsSummary = mods.ActiveSummary;

            // 3. FSM state transitions with genuine OOB/pit danger & safe-ground hysteresis
            UpdateFsmState(s, arch, mods, dist);

            // 4. Layered movement: Strafe bias -> Base FSM -> Elevation -> Obstacle memory -> Dodge -> Hazards -> Border/Ledge/Ceiling guard
            bool blockReady = s.SelfBlockCdRem <= 0.02f && !s.SelfBlocking && _blockIntentCd <= 0f;
            bool jumpReady = _jumpCooldown <= 0f &&
                             (s.SelfGrounded || s.SelfJumpsLeft > 0 || s.DistLeftWall < 1.6f || s.DistRightWall < 1.6f);

            float bulletBiasX = ComputeBulletEscapeBiasX(s, prof);
            UpdateStrafeDirection(s, arch, bulletBiasX);

            ComputeBaseTacticalMove(
                s, arch, mods, dist, dirToOppX,
                out float moveX, out bool wantJump, out bool highJump, out bool isIdleStrafe, out bool emergencyOverride, out bool holdingCover);

            bool standingForAbyssal = mods.StandStillBonus > 0.45f && s.SelfAbyssalCharge < 0.92f && dist > 9f && ActiveFsmState != BotFsmState.Recover;
            bool isUnstickJump = false;

            if (ActiveFsmState != BotFsmState.Recover)
            {
                if (!standingForAbyssal)
                    ApplyPurposefulElevation(s, arch, dirToOppX, holdingCover, ref moveX, ref wantJump, ref highJump);

                ApplyObstacleMemoryAndUnstick(s, stepDt, ref moveX, ref wantJump, ref highJump, out isUnstickJump);
            }

            bool savedBlockViaDodge = false;
            if (ActiveFsmState != BotFsmState.Recover)
            {
                ApplyReactiveEvasion(s, prof, blockReady, ref moveX, ref wantJump, ref emergencyOverride, out savedBlockViaDodge);
                ApplyEnvHazardsAndCrates(s, ref moveX, ref wantJump, ref emergencyOverride);
            }

            ApplyBorderLedgeAndCeilingSafety(
                s, isIdleStrafe, isUnstickJump, jumpReady,
                ref moveX, ref wantJump, ref highJump, ref emergencyOverride);

            // 5. Aiming: terrain-clamped linear lead + overhang-safe ballistic drop + optional noisy bank shot
            bool hasBankShot = UpdateTargetAim(s, prof, arch, mods, dist);

            // 6. Blocking: nearest-first capped-K threat estimation + polished card/offensive block tactics
            bool wantBlock = DecideBlocking(s, prof, arch, mods, toOpp, dist, dirToOppX, moveX, blockReady, savedBlockViaDodge);

            // 7. Firing discipline (with Empower block-before-fire, clean ReloadSynergy rules, and BaitPunisher patience)
            bool wantShoot = DecideFiring(s, prof, arch, mods, dist, blockReady, hasBankShot, ref wantBlock);

            // 8. 15 Hz delayed Remote bullet steering
            UpdateRemoteGuidance(s, prof, stepDt);

            _targetMoveDirX = Mathf.Clamp(moveX, -1f, 1f);
            _emergencyMoveOverride = emergencyOverride;

            if (wantJump && jumpReady)
            {
                _wantJump = true;
                _jumpHoldTimer = highJump ? 0.17f : 0.10f;
                _jumpCooldown = highJump ? 0.25f : 0.21f;
            }

            _wantShoot = wantShoot;
            _wantBlock = wantBlock;
        }

        private bool IsEndangeredForRecover(ScriptedSnapshot s)
        {
            bool sideDanger = s.SelfPosSim.x < 5.5f || s.SelfPosSim.x > _reader.ArenaWidth - 5.5f;
            bool bottomDanger = s.SelfPosSim.y > _reader.ArenaHeight - 7.5f;
            bool fallingIntoPit = !s.SelfGrounded &&
                                  s.FloorDropUnder > 14f &&
                                  s.SelfVelSim.y > 3.5f &&
                                  s.SelfPosSim.y > _reader.ArenaHeight - 16f;
            return sideDanger || bottomDanger || fallingIntoPit;
        }

        private void UpdateFsmState(ScriptedSnapshot s, ArchetypeParams arch, TacticalModifiers mods, float dist)
        {
            if (IsEndangeredForRecover(s))
            {
                ActiveFsmState = BotFsmState.Recover;
                _fsmTimer = 0.35f;
                RefreshRecoverTarget(s);
                return;
            }

            // Exit Recover immediately once safely grounded back inside safe margins
            if (ActiveFsmState == BotFsmState.Recover)
            {
                bool safelyLanded = s.SelfGrounded &&
                                    s.HasFloorUnder &&
                                    s.SelfPosSim.x >= 6.5f &&
                                    s.SelfPosSim.x <= _reader.ArenaWidth - 6.5f;
                if (!safelyLanded && _fsmTimer > 0f)
                {
                    RefreshRecoverTarget(s);
                    return;
                }
                _hasRecoverTarget = false;
                _fsmTimer = 0f;
            }

            if ((s.SelfReloading || s.SelfAmmoFrac <= arch.ReloadCoverThresh) && mods.ReloadRushBonus < 0.5f)
            {
                ActiveFsmState = BotFsmState.ReloadRetreat;
                _fsmTimer = 0.40f;
                return;
            }

            if ((s.OppReloading || s.OppBlockCdRem > 1.2f) && !s.SelfReloading && dist < 24f)
            {
                if (ActiveFsmState != BotFsmState.Punish)
                {
                    ActiveFsmState = BotFsmState.Punish;
                    _fsmTimer = RandRange(0.55f, 1.10f);
                }
                return;
            }

            if (_fsmTimer > 0f)
                return;

            ActiveFsmState = (arch.CoverAffinity > 0.65f && _rng.NextDouble() < arch.CoverAffinity)
                ? BotFsmState.PeekFire
                : BotFsmState.Engage;
            _fsmTimer = RandRange(0.50f, 1.30f);
        }

        private void RefreshRecoverTarget(ScriptedSnapshot s)
        {
            if (_hasRecoverTarget && _recoverLockTimer > 0f)
                return;

            float targetX;
            if (s.HasSafeGround)
            {
                targetX = s.NearestSafeGroundXSim;
            }
            else if (s.SelfPosSim.x < 5.5f)
            {
                targetX = Mathf.Max(12f, s.SelfPosSim.x + 8f);
            }
            else if (s.SelfPosSim.x > _reader.ArenaWidth - 5.5f)
            {
                targetX = Mathf.Min(_reader.ArenaWidth - 12f, s.SelfPosSim.x - 8f);
            }
            else
            {
                targetX = Mathf.Clamp(s.OppPosSim.x, 10f, _reader.ArenaWidth - 10f);
            }

            _recoverTargetX = Mathf.Clamp(targetX, 6.5f, _reader.ArenaWidth - 6.5f);
            _hasRecoverTarget = true;
            _recoverLockTimer = 0.35f;
        }

        private void UpdateStrafeDirection(ScriptedSnapshot s, ArchetypeParams arch, float bulletEscapeBiasX)
        {
            float edgeLeft = s.SelfPosSim.x;
            float edgeRight = _reader.ArenaWidth - s.SelfPosSim.x;

            // Force early turn-around if current strafe points straight into an imminent border or terminal drop
            bool strafingIntoDanger =
                (_strafeSign < 0f && (edgeLeft < 7.5f || (s.LedgeDropLeft > 14f && !s.HasLandingAcrossLeft))) ||
                (_strafeSign > 0f && (edgeRight < 7.5f || (s.LedgeDropRight > 14f && !s.HasLandingAcrossRight)));

            if (_strafeSwitchTimer > 0f && !strafingIntoDanger)
                return;

            float rightPref = (-_strafeSign) * 0.55f + RandRange(-0.45f, 0.45f);
            if (edgeLeft < 12.5f) rightPref += (12.5f - edgeLeft) * 0.24f;
            if (edgeRight < 12.5f) rightPref -= (12.5f - edgeRight) * 0.24f;

            if (s.LedgeDropLeft > 14f) rightPref += s.HasLandingAcrossLeft ? 0.55f : 1.75f;
            if (s.LedgeDropRight > 14f) rightPref -= s.HasLandingAcrossRight ? 0.55f : 1.75f;

            if (s.DistLeftWall < 2.8f) rightPref += 0.9f;
            if (s.DistRightWall < 2.8f) rightPref -= 0.9f;

            if (_blockedWallTimer > 0f && Mathf.Abs(s.SelfPosSim.y - _blockedWallPos.y) < 5.0f)
                rightPref += -_blockedWallSide * 2.0f;

            rightPref += bulletEscapeBiasX * 1.5f;

            _strafeSign = rightPref >= 0f ? 1f : -1f;
            _strafeSwitchTimer = RandRange(0.55f, 1.35f) * (1.25f - 0.45f * arch.StrafeAgility);
        }

        private void ComputeBaseTacticalMove(
            ScriptedSnapshot s,
            ArchetypeParams arch,
            TacticalModifiers mods,
            float dist,
            float dirToOppX,
            out float moveX,
            out bool wantJump,
            out bool highJump,
            out bool isIdleStrafe,
            out bool emergencyOverride,
            out bool holdingCover)
        {
            moveX = 0f;
            wantJump = false;
            highJump = false;
            isIdleStrafe = false;
            emergencyOverride = false;
            holdingCover = false;

            if (ActiveFsmState == BotFsmState.Recover)
            {
                emergencyOverride = true;
                if (!_hasRecoverTarget)
                    RefreshRecoverTarget(s);

                float dxSafe = _recoverTargetX - s.SelfPosSim.x;
                if (Mathf.Abs(dxSafe) > 0.75f)
                    moveX = Mathf.Sign(dxSafe);
                else if (s.SelfPosSim.x < 6.5f)
                    moveX = 1f;
                else if (s.SelfPosSim.x > _reader.ArenaWidth - 6.5f)
                    moveX = -1f;
                else
                    moveX = Mathf.Clamp(dxSafe, -1f, 1f);

                // Smoothly spend jumps over pits to stay above ArenaHeight - 8f, only if ceiling is clear
                if (s.DistUpWall > 2.8f)
                {
                    bool airPitSave = !s.SelfGrounded &&
                                      ((s.SelfPosSim.y > _reader.ArenaHeight - 10.5f && s.SelfVelSim.y > 0.5f) ||
                                       (s.SelfPosSim.y > _reader.ArenaHeight - 8.0f && s.SelfVelSim.y > -2.5f) ||
                                       ((s.DistLeftWall < 1.6f || s.DistRightWall < 1.6f) && s.SelfVelSim.y > -1.5f));
                    bool groundedEscape = s.SelfGrounded &&
                                          (s.SelfPosSim.y > _reader.ArenaHeight - 7.5f ||
                                           (moveX > 0.2f && s.DistRightWall < 2.2f) ||
                                           (moveX < -0.2f && s.DistLeftWall < 2.2f));
                    if (airPitSave || groundedEscape)
                    {
                        wantJump = true;
                        highJump = true;
                    }
                }
                return;
            }

            // Stand still for Abyssal Countdown when safe
            if (mods.StandStillBonus > 0.45f && s.SelfAbyssalCharge < 0.92f && dist > 9f)
            {
                moveX = 0f;
                return;
            }

            float preferredRange = Mathf.Clamp(arch.PreferredRange + mods.RangeDelta, 3.0f, 26.0f);
            float strafeMag = 0.50f + 0.42f * arch.StrafeAgility;

            switch (ActiveFsmState)
            {
                case BotFsmState.ReloadRetreat:
                {
                    if (mods.ReloadRushBonus > 0.5f)
                    {
                        moveX = dirToOppX;
                    }
                    else if (!s.HasLineOfSight && dist > 6.5f)
                    {
                        // Already out of LOS: stay behind cover rather than walking back into enemy fire
                        holdingCover = true;
                        moveX = 0f;
                    }
                    else
                    {
                        moveX = -dirToOppX;
                        if (moveX < 0f && (s.DistLeftWall < 3.0f || s.SelfPosSim.x < 8.5f))
                            moveX = s.OpenUpLeft ? -0.6f : 0.7f;
                        else if (moveX > 0f && (s.DistRightWall < 3.0f || s.SelfPosSim.x > _reader.ArenaWidth - 8.5f))
                            moveX = s.OpenUpRight ? 0.6f : -0.7f;
                    }
                    break;
                }
                case BotFsmState.Punish:
                {
                    float punishRange = Mathf.Max(3.5f, preferredRange * 0.72f);
                    if (dist > punishRange + 2.2f)
                    {
                        moveX = dirToOppX;
                    }
                    else if (dist < punishRange - 2.2f)
                    {
                        moveX = -dirToOppX * 0.65f;
                    }
                    else
                    {
                        moveX = _strafeSign * 0.65f;
                        isIdleStrafe = true;
                    }
                    break;
                }
                case BotFsmState.PeekFire:
                {
                    if (!s.HasLineOfSight)
                    {
                        moveX = dirToOppX;
                    }
                    else
                    {
                        moveX = _strafeSign * (0.45f + 0.40f * arch.StrafeAgility);
                        isIdleStrafe = true;
                    }
                    break;
                }
                case BotFsmState.Engage:
                default:
                {
                    float targetRange = mods.KiteBonus > 0.4f
                        ? Mathf.Min(26.0f, preferredRange * 1.15f)
                        : preferredRange;

                    if (dist > targetRange + 2.2f)
                    {
                        float w = Mathf.Clamp01((dist - (targetRange + 2.2f)) / 3.2f);
                        moveX = Mathf.Lerp(_strafeSign * strafeMag, dirToOppX, 0.55f + 0.45f * w);
                    }
                    else if (dist < targetRange - 2.2f)
                    {
                        float w = Mathf.Clamp01(((targetRange - 2.2f) - dist) / 3.2f);
                        moveX = Mathf.Lerp(_strafeSign * strafeMag, -dirToOppX, 0.55f + 0.45f * w);
                    }
                    else
                    {
                        moveX = _strafeSign * strafeMag;
                        isIdleStrafe = true;
                    }
                    break;
                }
            }
        }

        private void ApplyPurposefulElevation(
            ScriptedSnapshot s,
            ArchetypeParams arch,
            float dirToOppX,
            bool holdingCover,
            ref float moveX,
            ref bool wantJump,
            ref bool highJump)
        {
            // Restrained AerialKiter ground hop only when overhead and ground are clear
            if (arch.AerialBias > 0.65f && s.SelfGrounded && s.HasFloorUnder &&
                s.DistUpWall > 4.8f && s.DistTopBorder > 6.5f &&
                _rng.NextDouble() < 0.08 * arch.AerialBias)
            {
                wantJump = true;
            }

            if (holdingCover)
                return;

            bool oppSignificantlyAbove = s.OppPosSim.y < s.SelfPosSim.y - 4.5f;
            bool needClimbOrUnblock = oppSignificantlyAbove || !s.HasLineOfSight;

            if (!needClimbOrUnblock)
            {
                // Normal ground step-up only if walking into a genuinely crest-able step with clear headroom
                if (s.SelfGrounded && s.DistUpWall > 3.2f && s.DistTopBorder > 5.0f)
                {
                    bool stepLeft = moveX < -0.25f && s.DistLeftWall < 2.0f && s.CanCrestLeftWall;
                    bool stepRight = moveX > 0.25f && s.DistRightWall < 2.0f && s.CanCrestRightWall;
                    if (stepLeft || stepRight)
                    {
                        wantJump = true;
                        highJump = true;
                    }
                }
                return;
            }

            // Score upper-left vs upper-right opening, discounting blocked walls & imminent borders/voids
            float leftScore = s.UpLeftClearance + (s.OpenUpLeft ? 3.0f : 0f) + (dirToOppX < 0f ? 1.2f : 0f);
            float rightScore = s.UpRightClearance + (s.OpenUpRight ? 3.0f : 0f) + (dirToOppX > 0f ? 1.2f : 0f);

            if (s.SelfPosSim.x < 9.0f || (s.LedgeDropLeft > 14f && !s.HasLandingAcrossLeft))
                leftScore -= 8.0f;
            if (s.SelfPosSim.x > _reader.ArenaWidth - 9.0f || (s.LedgeDropRight > 14f && !s.HasLandingAcrossRight))
                rightScore -= 8.0f;

            if (_blockedWallTimer > 0f && Mathf.Abs(s.SelfPosSim.y - _blockedWallPos.y) < 5.0f)
            {
                if (_blockedWallSide < 0f && (!s.CanCrestLeftWall || _blockedWallClimbAttempts >= 2))
                    leftScore -= 10.0f;
                if (_blockedWallSide > 0f && (!s.CanCrestRightWall || _blockedWallClimbAttempts >= 2))
                    rightScore -= 10.0f;
            }

            float climbDir = rightScore >= leftScore ? 1f : -1f;

            // Under a ceiling/overhang: run laterally toward the open vertical exit first instead of head-bonking
            if (s.DistUpWall <= 3.8f)
            {
                if (Mathf.Max(leftScore, rightScore) > 2.5f)
                    moveX = climbDir;
                return;
            }

            if (Mathf.Max(leftScore, rightScore) > 2.5f && (oppSignificantlyAbove || !s.HasLineOfSight))
                moveX = Mathf.Lerp(moveX, climbDir, oppSignificantlyAbove ? 0.85f : 0.65f);

            if (s.DistUpWall <= 2.6f || s.DistTopBorder <= 4.5f)
                return;

            // Ground launch toward upper platform / crest-able wall
            bool atVerticalOpening = s.DistUpWall > 5.2f && (oppSignificantlyAbove || s.CanCrestLeftWall || s.CanCrestRightWall);
            if (s.SelfGrounded && atVerticalOpening)
            {
                wantJump = true;
                highJump = true;
                return;
            }

            // Airborne wall-jump & multi-jump chaining near jump apex
            if (!s.SelfGrounded && s.SelfVelSim.y > -2.2f)
            {
                bool nearLeftWall = s.DistLeftWall < 1.6f;
                bool nearRightWall = s.DistRightWall < 1.6f;
                if (nearLeftWall || nearRightWall)
                {
                    wantJump = true;
                    highJump = true;
                    float wallDir = nearRightWall ? 1f : -1f;
                    bool canCrest = nearRightWall ? s.CanCrestRightWall : s.CanCrestLeftWall;
                    moveX = canCrest ? wallDir : climbDir;
                }
                else if (oppSignificantlyAbove && s.SelfJumpsLeft > 0 && s.DistUpWall > 3.5f)
                {
                    wantJump = true;
                    highJump = true;
                }
            }
        }

        private void ApplyObstacleMemoryAndUnstick(
            ScriptedSnapshot s,
            float stepDt,
            ref float moveX,
            ref bool wantJump,
            ref bool highJump,
            out bool isUnstickJump)
        {
            isUnstickJump = false;

            // Clear short-term blocked-wall memory once elevation changes by >5u or LOS opens cleanly away from wall
            if (_blockedWallTimer > 0f)
            {
                bool climbedOver = Mathf.Abs(s.SelfPosSim.y - _blockedWallPos.y) >= 5.0f;
                bool flankedOpen = s.HasLineOfSight && Vector2.Distance(s.SelfPosSim, _blockedWallPos) > 3.5f;
                if (climbedOver || flankedOpen)
                {
                    _blockedWallTimer = 0f;
                    _blockedWallClimbAttempts = 0;
                }
            }

            if (_unstickTimer > 0f)
            {
                if (_unstickClimbing)
                {
                    // Slight ground step-back prevents snagging on lip seams, then lean onto the ledge in mid-air
                    moveX = s.SelfGrounded ? -_blockedWallSide * 0.40f : _blockedWallSide * 0.85f;
                    if (s.DistUpWall > 2.5f && s.DistTopBorder > 3.5f &&
                        (s.SelfGrounded || s.SelfJumpsLeft > 0 || s.DistLeftWall < 1.6f || s.DistRightWall < 1.6f))
                    {
                        wantJump = true;
                        highJump = true;
                        isUnstickJump = true;
                    }
                }
                else
                {
                    moveX = _unstickDir;
                    float flankWallDist = _unstickDir < 0f ? s.DistLeftWall : s.DistRightWall;
                    if (flankWallDist < 2.3f && s.DistUpWall > 2.5f && s.DistTopBorder > 3.5f)
                    {
                        wantJump = true;
                        highJump = true;
                        isUnstickJump = true;
                    }
                }
                return;
            }

            // Detect stalling at a wall for >= 0.35s
            if (Mathf.Abs(moveX) > 0.28f)
            {
                if (Vector2.Distance(s.SelfPosSim, _stuckAnchorPos) < 0.68f)
                {
                    _stuckTimer += stepDt;
                    if (_stuckTimer >= 0.35f)
                        TriggerBlockedWallRecovery(s, ref moveX, ref wantJump, ref highJump, out isUnstickJump);
                }
                else
                {
                    _stuckAnchorPos = s.SelfPosSim;
                    _stuckTimer = 0f;
                }
            }
            else
            {
                _stuckAnchorPos = s.SelfPosSim;
                _stuckTimer = 0f;
            }

            // Enforce 2.5s blocked-wall memory so bot never walks right back into the same obstacle
            if (_blockedWallTimer > 0f && Mathf.Abs(s.SelfPosSim.y - _blockedWallPos.y) < 5.0f && moveX * _blockedWallSide > 0f)
            {
                bool canClimbWall = _blockedWallClimbAttempts < 2 &&
                                    s.DistUpWall > 4.2f &&
                                    s.DistTopBorder > 5.0f &&
                                    (_blockedWallSide > 0f ? s.CanCrestRightWall : s.CanCrestLeftWall);

                if (canClimbWall)
                {
                    wantJump = true;
                    highJump = true;
                    // Only lean toward the wall while airborne to catch/crest the lip; avoid grinding on the ground
                    moveX = s.SelfGrounded ? -_blockedWallSide * 0.35f : _blockedWallSide * 0.85f;
                }
                else
                {
                    moveX = -_blockedWallSide;
                    bool flankSideOpenUp = _blockedWallSide > 0f ? s.OpenUpLeft : s.OpenUpRight;
                    if (flankSideOpenUp && s.SelfGrounded && s.DistUpWall > 4.5f && s.DistTopBorder > 5.0f)
                    {
                        wantJump = true;
                        highJump = true;
                    }
                }
            }
        }

        private void TriggerBlockedWallRecovery(
            ScriptedSnapshot s,
            ref float moveX,
            ref bool wantJump,
            ref bool highJump,
            out bool isUnstickJump)
        {
            _stuckTimer = 0f;
            bool wallLeft = s.DistLeftWall < 2.4f;
            bool wallRight = s.DistRightWall < 2.4f;
            float blockedSide = (wallRight && !wallLeft) ? 1f : (wallLeft && !wallRight ? -1f : Mathf.Sign(moveX));

            bool sameWall = _blockedWallTimer > 0f &&
                            Mathf.Abs(_blockedWallSide - blockedSide) < 0.2f &&
                            Vector2.Distance(s.SelfPosSim, _blockedWallPos) < 4.5f;
            _blockedWallClimbAttempts = sameWall ? _blockedWallClimbAttempts + 1 : 0;
            _blockedWallPos = s.SelfPosSim;
            _blockedWallSide = blockedSide;
            _blockedWallTimer = 2.5f;
            _stuckAnchorPos = s.SelfPosSim;

            bool canCrest = _blockedWallClimbAttempts < 2 &&
                            s.DistUpWall > 4.2f &&
                            s.DistTopBorder > 5.0f &&
                            (blockedSide > 0f ? s.CanCrestRightWall : s.CanCrestLeftWall);

            _unstickClimbing = canCrest;
            _unstickDir = canCrest ? blockedSide * 0.85f : -blockedSide;
            _unstickTimer = canCrest ? 0.42f : 0.55f;
            _strafeSign = -blockedSide;
            moveX = canCrest ? -blockedSide * 0.40f : -blockedSide;

            float flankWallDist = blockedSide > 0f ? s.DistLeftWall : s.DistRightWall;
            if ((canCrest || flankWallDist < 2.3f) && s.DistUpWall > 2.5f && s.DistTopBorder > 3.5f)
            {
                wantJump = true;
                highJump = true;
                isUnstickJump = true;
            }
            else
            {
                isUnstickJump = false;
            }
        }

        private float ComputeBulletEscapeBiasX(ScriptedSnapshot s, DifficultyProfile prof)
        {
            if (s.EnemyBulletCount <= 0) return 0f;
            int limit = Mathf.Min(s.EnemyBulletCount, prof.ThreatK);
            float bias = 0f;

            for (int i = 0; i < limit; i++)
            {
                BulletSnapshot b = s.EnemyBullets[i];
                Vector2 toSelf = s.SelfPosSim - b.PosSim;
                float spdSq = b.VelSim.sqrMagnitude;
                if (toSelf.sqrMagnitude > 676f || spdSq < 4f) continue;

                float proj = Vector2.Dot(toSelf, b.VelSim);
                if (proj <= 0f) continue;

                float tCpa = Mathf.Clamp(proj / spdSq, 0f, 0.50f);
                Vector2 cpa = b.PosSim + b.VelSim * tCpa;
                float miss = Vector2.Distance(cpa, s.SelfPosSim);
                if (miss < 3.6f)
                {
                    float awayX = Mathf.Abs(s.SelfPosSim.x - cpa.x) > 0.2f
                        ? Mathf.Sign(s.SelfPosSim.x - cpa.x)
                        : (s.DistLeftWall > s.DistRightWall ? -1f : 1f);
                    bias += awayX * (1f - miss / 3.6f);
                }
            }
            return Mathf.Clamp(bias, -1f, 1f);
        }

        private void ApplyReactiveEvasion(
            ScriptedSnapshot s,
            DifficultyProfile prof,
            bool blockReady,
            ref float moveX,
            ref bool wantJump,
            ref bool emergencyOverride,
            out bool savedBlockViaDodge)
        {
            savedBlockViaDodge = false;

            // Fast incoming physics crate evasion (e.g. Phys_Crates_Yes)
            for (int i = 0; i < s.DynBlockCount; i++)
            {
                DynBlockSnapshot blk = s.DynBlocks[i];
                float spdSq = blk.VelSim.sqrMagnitude;
                if (spdSq < 42f) continue;

                Vector2 toSelf = s.SelfPosSim - blk.PosSim;
                float proj = Vector2.Dot(toSelf, blk.VelSim);
                if (proj <= 0f) continue;

                float tCpa = Mathf.Clamp(proj / spdSq, 0f, 0.45f);
                Vector2 cpa = blk.PosSim + blk.VelSim * tCpa;
                if (Mathf.Abs(cpa.x - s.SelfPosSim.x) < blk.HalfWidth + 1.8f &&
                    Mathf.Abs(cpa.y - s.SelfPosSim.y) < blk.HalfHeight + 1.8f)
                {
                    float escapeX = ChooseSafeLateralEscape(s, s.SelfPosSim.x >= cpa.x ? 1f : -1f);
                    moveX = Mathf.Lerp(moveX, escapeX, prof.DodgeCrispness);
                    if (s.DistUpWall > 2.6f && s.DistTopBorder > 4.5f && s.HasFloorUnder)
                        wantJump = true;
                    break;
                }
            }

            if (s.EnemyBulletCount <= 0)
                return;

            int bestIdx = -1;
            float bestUrgency = float.PositiveInfinity;
            float bestTcpa = 0.45f;
            float bestMiss = 3.0f;
            Vector2 bestCpa = Vector2.zero;

            int limit = Mathf.Min(s.EnemyBulletCount, prof.ThreatK);
            for (int i = 0; i < limit; i++)
            {
                BulletSnapshot b = s.EnemyBullets[i];
                Vector2 toSelf = s.SelfPosSim - b.PosSim;
                float spdSq = b.VelSim.sqrMagnitude;
                if (toSelf.sqrMagnitude > 676f || spdSq < 4f) continue;

                float proj = Vector2.Dot(toSelf, b.VelSim);
                if (proj <= 0f) continue;

                float tCpa = Mathf.Clamp(proj / spdSq, 0f, 0.45f);
                if (tCpa > 0.45f) continue;

                Vector2 cpa = b.PosSim + b.VelSim * tCpa;
                float missDist = Vector2.Distance(cpa, s.SelfPosSim);
                if (missDist >= 3.0f) continue;

                float urgency = tCpa + 0.08f * missDist;
                if (urgency < bestUrgency)
                {
                    bestUrgency = urgency;
                    bestIdx = i;
                    bestTcpa = tCpa;
                    bestMiss = missDist;
                    bestCpa = cpa;
                }
            }

            if (bestIdx < 0)
                return;

            BulletSnapshot threat = s.EnemyBullets[bestIdx];
            float bulletSpd = threat.VelSim.magnitude;
            bool grazingSlowShot = blockReady &&
                                   bestMiss > 1.65f &&
                                   bestTcpa > 0.24f &&
                                   bulletSpd < 36f &&
                                   _rng.NextDouble() < prof.DodgeSaveBlockProb;

            if (blockReady && !grazingSlowShot)
                return;

            if (grazingSlowShot)
                savedBlockViaDodge = true;

            bool mostlyHorizontal = Mathf.Abs(threat.VelSim.x) >= Mathf.Abs(threat.VelSim.y) * 0.85f;
            bool lowOrBodyHeight = bestCpa.y >= s.SelfPosSim.y - 1.35f && bestCpa.y <= s.SelfPosSim.y + 1.85f;

            if (mostlyHorizontal && lowOrBodyHeight && s.DistUpWall > 2.6f && s.DistTopBorder > 4.5f && s.HasFloorUnder)
                wantJump = true;

            float rawEscapeX = Mathf.Abs(s.SelfPosSim.x - bestCpa.x) > 0.20f
                ? Mathf.Sign(s.SelfPosSim.x - bestCpa.x)
                : (s.DistLeftWall >= s.DistRightWall ? -1f : 1f);
            float safeEscapeX = ChooseSafeLateralEscape(s, rawEscapeX);

            moveX = Mathf.Lerp(moveX, safeEscapeX, prof.DodgeCrispness);
            _strafeSign = safeEscapeX >= 0f ? 1f : -1f;
            if (prof.DodgeCrispness >= 0.75f && bestTcpa < 0.34f)
                emergencyOverride = true;
        }

        private float ChooseSafeLateralEscape(ScriptedSnapshot s, float preferredSign)
        {
            if (IsLateralStepSafe(s, preferredSign))
                return preferredSign;
            if (IsLateralStepSafe(s, -preferredSign))
                return -preferredSign;
            return 0f;
        }

        private bool IsLateralStepSafe(ScriptedSnapshot s, float dirSign)
        {
            if (dirSign < 0f)
            {
                if (s.SelfPosSim.x < 6.5f || s.DistLeftWall < 1.8f) return false;
                if (s.SelfGrounded && s.LedgeDropLeft > 14f && !s.HasLandingAcrossLeft) return false;
                return true;
            }

            if (s.SelfPosSim.x > _reader.ArenaWidth - 6.5f || s.DistRightWall < 1.8f) return false;
            if (s.SelfGrounded && s.LedgeDropRight > 14f && !s.HasLandingAcrossRight) return false;
            return true;
        }

        private void ApplyEnvHazardsAndCrates(
            ScriptedSnapshot s,
            ref float moveX,
            ref bool wantJump,
            ref bool emergencyOverride)
        {
            // Hop over reachable low dynamic blocks/crates (ignore tall physics pillars that caused 167-jump pogo spam)
            if (s.DistUpWall > 2.6f && s.DistTopBorder > 4.5f)
            {
                for (int i = 0; i < s.DynBlockCount; i++)
                {
                    DynBlockSnapshot blk = s.DynBlocks[i];
                    float dx = blk.PosSim.x - s.SelfPosSim.x;
                    float dy = blk.PosSim.y - s.SelfPosSim.y;
                    float blockTopY = blk.PosSim.y - blk.HalfHeight;
                    bool reachableTop = blk.HalfHeight <= 2.8f || blockTopY >= s.SelfPosSim.y - 4.2f;
                    if (reachableTop && Mathf.Abs(dy) < blk.HalfHeight + 1.3f && Mathf.Abs(dx) < blk.HalfWidth + 2.4f && dx * moveX > 0.1f)
                    {
                        wantJump = true;
                        break;
                    }
                }
            }

            // Active DamageBox / KillBox repulsion
            for (int i = 0; i < s.HazardCount; i++)
            {
                HazardSnapshot hz = s.Hazards[i];
                Vector2 fromHz = s.SelfPosSim - hz.PosSim;
                float d = fromHz.magnitude;
                if (d < hz.Radius + (hz.IsKillBox ? 5.5f : 3.5f))
                {
                    moveX = fromHz.x >= 0f ? 1f : -1f;
                    emergencyOverride = true;
                    if (fromHz.y < 1.5f && s.DistUpWall > 2.6f && s.DistTopBorder > 4.5f)
                        wantJump = true;
                    break;
                }
            }
        }

        private void ApplyBorderLedgeAndCeilingSafety(
            ScriptedSnapshot s,
            bool isIdleStrafe,
            bool isUnstickJump,
            bool jumpReady,
            ref float moveX,
            ref bool wantJump,
            ref bool highJump,
            ref bool emergencyOverride)
        {
            float edgeLeft = s.SelfPosSim.x;
            float edgeRight = _reader.ArenaWidth - s.SelfPosSim.x;

            // 1. Soft turn-back inward (edge < 8.5f) + hard inward override (edge < 4.5f)
            if (edgeLeft < 4.5f)
            {
                moveX = 1f;
                emergencyOverride = true;
                if (s.DistRightWall < 2.2f && s.DistUpWall > 2.6f)
                    wantJump = true;
            }
            else if (edgeRight < 4.5f)
            {
                moveX = -1f;
                emergencyOverride = true;
                if (s.DistLeftWall < 2.2f && s.DistUpWall > 2.6f)
                    wantJump = true;
            }
            else if (edgeLeft < 8.5f)
            {
                float t = Mathf.Clamp01((8.5f - edgeLeft) / 4.0f);
                moveX = Mathf.Lerp(moveX, 1f, t * 0.85f);
                moveX = Mathf.Max(moveX, -0.25f * (1f - t));
            }
            else if (edgeRight < 8.5f)
            {
                float t = Mathf.Clamp01((8.5f - edgeRight) / 4.0f);
                moveX = Mathf.Lerp(moveX, -1f, t * 0.85f);
                moveX = Mathf.Min(moveX, 0.25f * (1f - t));
            }

            // 2. Safe grounded ledge handling: jump across ONLY if landing exists across gap & jump ready; else brake/reverse
            if (s.SelfGrounded && ActiveFsmState != BotFsmState.Recover)
            {
                float checkDir = Mathf.Abs(moveX) > 0.15f
                    ? moveX
                    : (Mathf.Abs(s.SelfVelSim.x) > 3.2f ? s.SelfVelSim.x : 0f);

                if (Mathf.Abs(checkDir) > 0.1f)
                {
                    s.GetLedgeLookahead(checkDir, out float fwdDrop, out bool hasLandingAcross);
                    if (fwdDrop > 14.0f)
                    {
                        bool canLeapGap = hasLandingAcross &&
                                          jumpReady &&
                                          !isIdleStrafe &&
                                          Mathf.Abs(moveX) > 0.25f &&
                                          s.DistUpWall > 2.8f &&
                                          s.DistTopBorder > 4.5f;
                        if (canLeapGap)
                        {
                            wantJump = true;
                            highJump = true;
                        }
                        else
                        {
                            float sign = Mathf.Sign(checkDir);
                            _strafeSign = -sign;
                            moveX = -sign * (Mathf.Abs(s.SelfVelSim.x) > 2.2f ? 0.75f : 0.40f);
                            wantJump = false;
                            emergencyOverride = true;
                        }
                    }
                }
            }

            // 3. Mid-air pit guard: steer toward nearest safe ground rather than drifting deeper over a void
            if (!s.SelfGrounded && s.FloorDropUnder > 14.0f && ActiveFsmState != BotFsmState.Recover)
            {
                if (s.HasSafeGround && Mathf.Abs(s.NearestSafeGroundXSim - s.SelfPosSim.x) > 1.2f)
                {
                    s.GetLedgeLookahead(moveX, out _, out bool airLandingAhead);
                    if (!airLandingAhead)
                        moveX = Mathf.Sign(s.NearestSafeGroundXSim - s.SelfPosSim.x);
                }

                if (s.SelfPosSim.y > _reader.ArenaHeight - 10.5f && s.SelfVelSim.y > 0.8f && s.DistUpWall > 2.8f)
                {
                    wantJump = true;
                    highJump = true;
                }
            }

            // 4. Top-border & ceiling awareness: suppress normal jumps into low ceilings or top border
            if (s.DistTopBorder < 2.6f)
            {
                wantJump = false;
            }
            else if (!isUnstickJump && (s.DistUpWall < 2.5f || s.DistTopBorder < 4.5f))
            {
                wantJump = false;
            }
        }

        private bool UpdateTargetAim(ScriptedSnapshot s, DifficultyProfile prof, ArchetypeParams arch, TacticalModifiers mods, float dist)
        {
            float bulletSpd = Mathf.Max(14f, s.SelfBulletSpeed);
            float flightTime = Mathf.Clamp(dist / bulletSpd, 0.02f, 0.70f);
            Vector2 leadDelta = _trackedOppVel * (flightTime * prof.LeadScale);

            // Clamp linear lead against solid floors/walls so falling opponents aren't predicted underground
            float leadMag = leadDelta.magnitude;
            if (leadMag > 0.6f && _reader.RaycastTerrainSim(s.OppPosSim, leadDelta / leadMag, leadMag, out Vector2 hitStop, out Vector2 hitN))
            {
                leadDelta = (hitStop + hitN * 0.85f) - s.OppPosSim;
            }

            Vector2 leadPos = s.OppPosSim + leadDelta;
            leadPos.x = Mathf.Clamp(leadPos.x, 1.5f, _reader.ArenaWidth - 1.5f);
            leadPos.y = Mathf.Clamp(leadPos.y, 1.5f, _reader.ArenaHeight - 2.0f);

            float gravLift = 0.5f * s.SelfBulletGravity * flightTime * flightTime * 0.75f;
            Vector2 arcLeadPos = new Vector2(leadPos.x, leadPos.y - gravLift);

            // Avoid aiming ballistic arc straight into a ceiling lip when direct LOS is clear
            if (s.HasLineOfSight && gravLift > 0.8f && !_reader.HasLineOfSightSim(s.SelfPosSim, arcLeadPos))
                arcLeadPos.y = Mathf.Lerp(leadPos.y, arcLeadPos.y, 0.30f);

            Vector2 toLead = arcLeadPos - s.SelfPosSim;
            float directAngle = Mathf.Atan2(toLead.y, toLead.x) + SampleStandardNormal() * prof.LeadNoiseRad;

            bool hasBankShot = false;
            float chosenAngle = directAngle;

            if (!s.HasLineOfSight && !s.SelfBuild.HasDrill && prof.BankEnabled && _bankCd <= 0f &&
                (s.SelfBuild.HasBounce || arch.BankShotWeight + mods.BankBonus > 0.45f))
            {
                if (TryFindNoisyBankAngle(s, prof, out float bankAngle))
                {
                    chosenAngle = bankAngle;
                    hasBankShot = true;
                    _bankCd = prof.BankCooldownSecs;
                }
            }

            _targetAimAngle = WrapAngle(chosenAngle);
            return hasBankShot;
        }

        private bool DecideBlocking(
            ScriptedSnapshot s,
            DifficultyProfile prof,
            ArchetypeParams arch,
            TacticalModifiers mods,
            Vector2 toOpp,
            float dist,
            float dirToOppX,
            float moveX,
            bool blockReady,
            bool savedBlockViaDodge)
        {
            if (!blockReady)
                return false;

            if (!savedBlockViaDodge && IsThreatenedByBullets(s, prof))
            {
                if (_rng.NextDouble() >= prof.BlockWhiffProb)
                {
                    _blockIntentCd = prof.BlockIntentCooldown;
                    return true;
                }
                _blockIntentCd = prof.BlockIntentCooldown * 0.7f;
                return false;
            }

            // Panic Healing Field at < 50% HP when momentarily clear of bullets
            if (s.SelfBuild.HasHealingField && s.SelfHpFrac < 0.50f && s.EnemyBulletCount == 0 &&
                (dist > 13f || s.OppReloading || !s.HasLineOfSight))
            {
                _blockIntentCd = prof.BlockIntentCooldown;
                return true;
            }

            // Safe-zone Teleport aggression (never blink toward an opponent over an OOB border/pit)
            bool oppInSafeZone = s.OppPosSim.x >= 7.0f &&
                                 s.OppPosSim.x <= _reader.ArenaWidth - 7.0f &&
                                 s.OppPosSim.y <= _reader.ArenaHeight - 8.5f;
            if (s.SelfBuild.HasTeleport && oppInSafeZone && dist > 6f && dist < 24f &&
                mods.TeleportAggro > 0.5f && _rng.NextDouble() < 0.25)
            {
                _blockIntentCd = prof.BlockIntentCooldown;
                return true;
            }

            // Close-range offensive block only when actually closing inside 6.8u and opponent isn't already blocking
            float offBias = arch.OffensiveBlockBias + mods.OffensiveBlockBonus;
            bool actuallyClosing = (moveX * dirToOppX > 0.15f) &&
                                   Vector2.Dot(s.SelfVelSim - s.OppVelSim, toOpp / dist) > 0.75f;
            bool hasOffBlockCard = s.SelfBuild.HasOffensiveBlock || s.SelfBuild.HasSawOrCharge || s.SelfBuild.HasEcho;
            bool validCloseTrigger = hasOffBlockCard || (!s.OppReloading && s.OppAmmoFrac > 0.01f && s.HasLineOfSight && dist < 5.0f);

            if (dist < 6.8f && !s.OppBlocking && actuallyClosing && validCloseTrigger &&
                (s.HasLineOfSight || hasOffBlockCard) &&
                offBias > 0.55f && _rng.NextDouble() < 0.35 * offBias)
            {
                _blockIntentCd = prof.BlockIntentCooldown;
                return true;
            }

            return false;
        }

        private bool DecideFiring(
            ScriptedSnapshot s,
            DifficultyProfile prof,
            ArchetypeParams arch,
            TacticalModifiers mods,
            float dist,
            bool blockReady,
            bool hasBankShot,
            ref bool wantBlock)
        {
            bool canFire = !s.SelfReloading && s.SelfAmmoFrac > 0.001f;
            if (!canFire)
                return false;

            if (blockReady && !wantBlock && mods.BlockBeforeFire > 0.45f &&
                (s.HasLineOfSight || s.SelfBuild.HasDrill) && !s.SelfEmpowered)
            {
                wantBlock = true;
                _blockIntentCd = prof.BlockIntentCooldown;
                return false;
            }

            if (s.OppBlocking && mods.MagDumpBonus < 0.5f)
                return false;

            if (_baitHoldTimer > 0f && mods.MagDumpBonus < 0.5f)
                return false;

            // ReloadSynergy tactical pre-reload: only dump last sliver of mag into open sky (never into walls)
            if (!s.HasLineOfSight && !s.SelfBuild.HasDrill && !hasBankShot)
            {
                bool tacticalDumpLastRound = mods.MagDumpBonus > 0.55f &&
                                             s.SelfAmmoFrac <= 0.28f &&
                                             !s.SelfBuild.HasBounce &&
                                             s.DistLeftWall > 3.5f &&
                                             s.DistRightWall > 3.5f &&
                                             s.DistUpWall > 4.0f;
                return tacticalDumpLastRound;
            }

            float aimErr = Mathf.Abs(WrapAngle(_baseAimAngle - _targetAimAngle));
            float maxErr = s.SelfBuild.HasBuckshot ? 0.30f : (hasBankShot ? 0.18f : 0.14f);
            if (mods.MagDumpBonus > 0.55f)
                maxErr *= 1.30f;

            if (aimErr > maxErr)
                return false;

            if (mods.MagDumpBonus < 0.5f && arch.BaitPatience > 0.65f &&
                s.OppBlockCdRem <= 0.05f && dist < 16f && _baitHoldTimer <= 0f && _rng.NextDouble() < 0.18)
            {
                _baitHoldTimer = 0.22f;
                return false;
            }

            return true;
        }

        private void UpdateRemoteGuidance(ScriptedSnapshot s, DifficultyProfile prof, float stepDt)
        {
            if (!s.HasOwnRemote)
            {
                _hasRemoteTarget = false;
                _hasRemoteCursor = false;
                _remoteOrbitTimer = 0f;
                return;
            }

            _remoteOrbitTimer += stepDt;
            Vector2 desiredSim = s.OppPosSim;
            if (s.SelfBuild.HasGrow && _remoteOrbitTimer < 0.65f)
            {
                float safeY = Mathf.Max(4.5f, s.OwnRemotePosSim.y - 8.5f);
                desiredSim = new Vector2(Mathf.Lerp(s.OwnRemotePosSim.x, s.OppPosSim.x, 0.35f), safeY);
            }

            if (!_hasRemoteCursor)
            {
                _remoteCursorSim = s.OwnRemotePosSim;
                _hasRemoteCursor = true;
            }

            Vector2 delta = desiredSim - _remoteCursorSim;
            float maxStep = prof.RemoteSlewUnitsS * stepDt;
            if (delta.magnitude > maxStep)
                delta = delta.normalized * maxStep;

            _remoteCursorSim += delta;
            _remoteCursorSim.x = Mathf.Clamp(_remoteCursorSim.x, 1.5f, _reader.ArenaWidth - 1.5f);
            _remoteCursorSim.y = Mathf.Clamp(_remoteCursorSim.y, 1.5f, _reader.ArenaHeight - 1.5f);

            _remoteTargetUnity = _reader.SimToUnityPos(_remoteCursorSim.x, _remoteCursorSim.y);
            _hasRemoteTarget = true;
        }

        private TacticalModifiers ComputeCardModifiers(ScriptedSnapshot s, DifficultyProfile prof)
        {
            var m = new TacticalModifiers();
            string tag = "";

            if (prof.OwnCardTactics)
            {
                BuildFlags own = s.SelfBuild;
                if (own.HasEmpower) { m.BlockBeforeFire += 0.85f; tag += "Empower "; }
                if (own.HasTeleport) { m.TeleportAggro += own.HasEmpower ? 0.85f : 0.55f; m.OffensiveBlockBonus += 0.35f; tag += "Teleport "; }
                if (own.HasRadiance) { m.ReloadRushBonus += 0.90f; m.RangeDelta -= 4.5f; tag += "Radiance "; }
                if (own.HasAbyssal) { m.StandStillBonus += 0.70f; m.RangeDelta += 3.5f; tag += "Abyssal "; }
                if (own.HasPristine && s.SelfHpFrac >= 0.88f) { m.KiteBonus += 0.65f; m.RangeDelta += 3.0f; tag += "Pristine "; }
                if (own.HasSawOrCharge || own.HasEcho) { m.OffensiveBlockBonus += 0.65f; m.RangeDelta -= 5.0f; tag += "BrawlBlock "; }
                if (own.HasBounce) { m.BankBonus += 0.55f; tag += "Bounce "; }
                if (own.HasDrill) { m.MagDumpBonus += 0.35f; tag += "Drill "; }
                if (own.HasRemote || own.HasGrow) { m.RangeDelta += 4.0f; tag += own.HasGrow ? "Remote+Grow " : "Remote "; }
                if (own.HasAnyDot && s.OppHpFrac < 0.75f) { m.KiteBonus += 0.50f; tag += "DoT-Kite "; }
                if (own.HasBuckshot || own.HasShortRange) { m.RangeDelta -= 6.5f; tag += "CloseRange "; }
                if (own.HasReloadSynergy) { m.MagDumpBonus += 0.65f; tag += "MagDump "; }
                if (own.HasTankOrHuge) { m.RangeDelta -= 2.0f; tag += "Tank "; }
                if (own.HasQuickShot) { m.RangeDelta += 2.0f; tag += "QuickShot "; }
            }

            if (prof.OppCardCounters)
            {
                BuildFlags opp = s.OppBuild;
                if (opp.HasAbyssal && s.OppAbyssalCharge > 0.35f) { m.RangeDelta -= 4.5f; tag += "RushAbyssal "; }
                if (opp.HasEmpower && s.OppEmpowered) { m.KiteBonus += 0.55f; tag += "RespectEmpower "; }
                if (opp.HasSawOrCharge || opp.HasRadiance || opp.HasBuckshot) { m.RangeDelta += 5.0f; m.KiteBonus += 0.45f; tag += "KiteBrawler "; }
                if (opp.HasPristine && s.OppPristine) { m.MagDumpBonus += 0.30f; tag += "ChipPristine "; }
                if (opp.HasRemote || opp.HasGrow) { m.RangeDelta -= 3.5f; tag += "PressureRemote "; }
            }

            m.ActiveSummary = string.IsNullOrEmpty(tag) ? "Vanilla" : tag.Trim();
            return m;
        }

        private bool IsThreatenedByBullets(ScriptedSnapshot s, DifficultyProfile prof)
        {
            if (s.EnemyBulletCount <= 0) return false;
            float threatRadius = 1.55f + prof.BlockPanicMargin;
            const float horizon = 0.38f;
            int evaluated = 0;

            // EnemyBullets are sorted nearest-first, so ThreatK evaluates the closest active threats
            for (int i = 0; i < s.EnemyBulletCount; i++)
            {
                BulletSnapshot b = s.EnemyBullets[i];
                Vector2 toSelf = s.SelfPosSim - b.PosSim;
                if (toSelf.sqrMagnitude > 676f) continue;

                float spdSq = b.VelSim.sqrMagnitude;
                if (spdSq < 4f) continue;

                float proj = Vector2.Dot(toSelf, b.VelSim);
                if (proj <= 0f) continue;

                evaluated++;
                float tCpa = Mathf.Clamp(proj / spdSq, 0f, horizon);
                Vector2 closest = b.PosSim + b.VelSim * tCpa;
                float missDist = Vector2.Distance(closest, s.SelfPosSim);

                if (missDist <= threatRadius && tCpa <= horizon)
                    return true;

                if (evaluated >= prof.ThreatK)
                    break;
            }
            return false;
        }

        private bool TryFindNoisyBankAngle(ScriptedSnapshot s, DifficultyProfile prof, out float bankAngle)
        {
            bankAngle = 0f;
            int rays = Mathf.Clamp(prof.BankMaxRays, 2, 8);
            for (int i = 0; i < rays; i++)
            {
                float testAngle = -Mathf.PI + (2f * Mathf.PI * i) / rays + RandRange(-0.18f, 0.18f);
                Vector2 dir = new Vector2(Mathf.Cos(testAngle), Mathf.Sin(testAngle));
                if (!_reader.RaycastTerrainSim(s.SelfPosSim, dir, 22f, out Vector2 hitPt, out Vector2 hitN))
                    continue;

                Vector2 refl = Vector2.Reflect(dir, hitN).normalized;
                Vector2 toOpp = s.OppPosSim - hitPt;
                float d = toOpp.magnitude;
                if (d <= 1.5f || d >= 26f)
                    continue;

                float align = Vector2.Dot(refl, toOpp / d);
                if (align > 0.92f && _reader.HasLineOfSightSim(hitPt + hitN * 0.25f, s.OppPosSim))
                {
                    bankAngle = testAngle + SampleStandardNormal() * prof.BankNoiseRad;
                    return true;
                }
            }
            return false;
        }

        private static void SuppressEdgePulses(GeneralInput input)
        {
            input.jumpWasPressed = false;
            input.shootWasPressed = false;
            input.shootWasReleased = false;
            input.shieldWasPressed = false;
            input.acceptWasPressed = false;
        }

        private void ClearInput(GeneralInput input)
        {
            input.direction = Vector3.zero;
            SuppressEdgePulses(input);
            input.jumpIsPressed = false;
            input.shootIsPressed = false;
            _prevJump = false;
            _prevShoot = false;
            _prevBlock = false;
            _targetMoveDirX = 0f;
            _moveDirX = 0f;
        }

        private float RandRange(float min, float max)
        {
            return min + (float)_rng.NextDouble() * (max - min);
        }

        private float SampleStandardNormal()
        {
            double u1 = Math.Max(1e-7, _rng.NextDouble());
            double u2 = _rng.NextDouble() * Math.PI * 2.0;
            return (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(u2));
        }

        private static float WrapAngle(float a)
        {
            if (float.IsNaN(a) || float.IsInfinity(a)) return 0f;
            const float twoPi = Mathf.PI * 2f;
            return Mathf.Repeat(a + Mathf.PI, twoPi) - Mathf.PI;
        }
    }
}
