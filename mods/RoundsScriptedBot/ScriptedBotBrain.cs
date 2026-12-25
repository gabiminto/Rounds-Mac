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
    /// Phase 3 human-like, card-aware scripted bot controller for ROUNDS Local 1v1.
    /// Zero cheats: obeys 60 Hz reaction-delay buffer, 15 Hz decision cadence,
    /// proportional aim slew + OU jitter, 15 Hz delayed Remote steering,
    /// capped-K noisy threat blocking, 5 FSM archetypes, and additive card tactics.
    /// </summary>
    internal sealed class ScriptedBotBrain
    {
        private const float SIM_DT = 1f / 60f;
        private const float DECISION_INTERVAL = 4f * SIM_DT; // 15 Hz (66.67 ms)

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

        // Cached 15 Hz decision outputs
        private float _moveDirX;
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

        // Wall-stuck detection & recovery
        private Vector2 _stuckAnchorPos;
        private float _stuckTimer;
        private float _unstickTimer;
        private float _unstickDir;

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
            }
            else
            {
                var all = (BotArchetype[])Enum.GetValues(typeof(BotArchetype));
                ActiveArchetype = all[_rng.Next(all.Length)];
            }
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
            _strafeSwitchTimer = RandRange(0.4f, 1.1f);
            _hasRemoteCursor = false;
            _remoteOrbitTimer = 0f;
            _moveDirX = 0f;
            _wantJump = false;
            _wantShoot = false;
            _wantBlock = false;
            _prevJump = false;
            _prevShoot = false;
            _prevBlock = false;
            _jumpHoldTimer = 0f;
            _jumpCooldown = 0f;
            _stuckTimer = 0f;
            _unstickTimer = 0f;
            _unstickDir = 1f;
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
                _jumpHoldTimer = 0f;
                _wantShoot = false;
                _wantBlock = false;
                _hasRemoteTarget = false;
                _hasRemoteCursor = false;
                _decisionAccum = DECISION_INTERVAL;
                _reader.Reset();
                _reader.CaptureTick(bot, opp);
                _obsAccum = 0f;
                _wasCombatActive = true;
                _needInitialAimSnap = false;
            }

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
            _blockIntentCd = Mathf.Max(0f, _blockIntentCd - dt);
            _bankCd = Mathf.Max(0f, _bankCd - dt);
            _baitHoldTimer = Mathf.Max(0f, _baitHoldTimer - dt);
            _fsmTimer = Mathf.Max(0f, _fsmTimer - dt);
            _strafeSwitchTimer = Mathf.Max(0f, _strafeSwitchTimer - dt);
            _jumpCooldown = Mathf.Max(0f, _jumpCooldown - dt);
            _unstickTimer = Mathf.Max(0f, _unstickTimer - dt);

            // 3. 15 Hz scripted decision using ONLY reaction-delayed snapshot
            _decisionAccum += dt;
            if (_decisionAccum >= DECISION_INTERVAL)
            {
                _decisionAccum %= DECISION_INTERVAL;
                int baseDelay = (prof.ReactionMinTicks60 + prof.ReactionMaxTicks60) / 2;
                int delayTicks = Mathf.Clamp(baseDelay + _roundReactionOffset, prof.ReactionMinTicks60, Mathf.Min(prof.ReactionMaxTicks60, ScriptedWorldReader.RING_SIZE - 1));
                EffectiveReactionMs = Mathf.RoundToInt(delayTicks * (1000f / 60f));

                ScriptedSnapshot snap = _reader.GetDelayed(delayTicks);
                UpdateBotAi(snap, prof, ArchetypeParams.For(ActiveArchetype), DECISION_INTERVAL);
            }

            // 4. Proportional human aim slew (capped by tier <= 10.5 rad/s) + OU micro-jitter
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

            // 5. Write clean GeneralInput
            float deadzonedMove = Mathf.Abs(_moveDirX) < 0.12f ? 0f : _moveDirX;
            input.direction = new Vector3(deadzonedMove, 0f, 0f);
            if (Mathf.Abs(deadzonedMove) >= 0.12f)
                input.latestPressedDirection = input.direction;

            input.aimDirection = unityAim;
            input.lastAimDirection = unityAim;

            bool jumpPulse = _wantJump && !_prevJump;
            bool jumpNow = jumpPulse || _jumpHoldTimer > 0f;
            if (_jumpHoldTimer > 0f) _jumpHoldTimer = Mathf.Max(0f, _jumpHoldTimer - dt);
            input.jumpWasPressed = jumpPulse;
            input.jumpIsPressed = jumpNow;
            _prevJump = jumpNow;
            _wantJump = false;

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

            // 1. Exponential velocity tracking inertia (replaces exact velocity read)
            float alpha = 1f - Mathf.Exp(-stepDt / Mathf.Max(0.03f, prof.ReversalLagSecs));
            _trackedOppVel = Vector2.Lerp(_trackedOppVel, s.OppVelSim, alpha);

            // 2. Card-aware additive tactical modifiers
            TacticalModifiers mods = ComputeCardModifiers(s, prof, dist);
            ActiveTacticsSummary = mods.ActiveSummary;

            // 3. FSM state transitions with Markov commitment timers
            UpdateFsmState(s, arch, mods, dist);

            // 4. Movement & OOB/pit/hazard safety
            float preferredRange = Mathf.Clamp(arch.PreferredRange + mods.RangeDelta, 3.0f, 26.0f);
            float moveX = 0f;
            bool wantJump = false;

            if (_strafeSwitchTimer <= 0f)
            {
                _strafeSign = -_strafeSign;
                _strafeSwitchTimer = RandRange(0.45f, 1.25f) * (1.25f - 0.5f * arch.StrafeAgility);
            }

            // Stand still for Abyssal Countdown when safe
            if (mods.StandStillBonus > 0.45f && s.SelfAbyssalCharge < 0.92f && dist > 9f)
            {
                moveX = 0f;
            }
            else
            {
                switch (ActiveFsmState)
                {
                    case BotFsmState.Recover:
                    {
                        float centerX = _reader.ArenaWidth * 0.5f;
                        moveX = s.SelfPosSim.x < centerX ? 1f : -1f;
                        if (!s.SelfGrounded || s.SelfPosSim.y > _reader.ArenaHeight * 0.72f)
                            wantJump = true;
                        break;
                    }
                    case BotFsmState.ReloadRetreat:
                    {
                        if (mods.ReloadRushBonus > 0.5f)
                        {
                            // Radiance: rush opponent during reload!
                            moveX = dirToOppX;
                        }
                        else
                        {
                            // Duck away from opponent / toward nearby cover
                            moveX = -dirToOppX;
                            if (s.DistLeftWall < 5.5f && moveX < 0f) moveX = 0.5f;
                            if (s.DistRightWall < 5.5f && moveX > 0f) moveX = -0.5f;
                        }
                        break;
                    }
                    case BotFsmState.Punish:
                    {
                        moveX = dist > preferredRange * 0.72f ? dirToOppX : _strafeSign * 0.65f;
                        if (s.OppPosSim.y < s.SelfPosSim.y - 3.5f && s.SelfJumpsLeft > 0)
                            wantJump = true;
                        break;
                    }
                    case BotFsmState.PeekFire:
                    {
                        if (!s.HasLineOfSight)
                            moveX = dirToOppX;
                        else
                            moveX = _strafeSign * (0.45f + 0.45f * arch.StrafeAgility);
                        break;
                    }
                    case BotFsmState.Engage:
                    default:
                    {
                        if (mods.KiteBonus > 0.4f && dist < preferredRange * 1.15f)
                            moveX = -dirToOppX;
                        else if (dist > preferredRange + 2.2f)
                            moveX = dirToOppX;
                        else if (dist < preferredRange - 2.2f)
                            moveX = -dirToOppX;
                        else
                            moveX = _strafeSign * (0.55f + 0.4f * arch.StrafeAgility);
                        break;
                    }
                }
            }

            // Aerial bias & wall/crate/pit navigation (restrained so bot doesn't jump-spam 80% of frames)
            if (arch.AerialBias > 0.65f && s.SelfGrounded && _rng.NextDouble() < 0.12 * arch.AerialBias)
                wantJump = true;
            if (!s.HasLineOfSight && s.SelfGrounded && _rng.NextDouble() < 0.14)
                wantJump = true;
            if (s.SelfGrounded && ((moveX < -0.2f && s.DistLeftWall < 2.0f) || (moveX > 0.2f && s.DistRightWall < 2.0f)))
                wantJump = true;

            // Wall-stuck detection & purposeful climb/reverse recovery
            if (_unstickTimer > 0f)
            {
                moveX = _unstickDir;
                if (s.SelfGrounded || (s.SelfJumpsLeft > 0 && _jumpCooldown <= 0f))
                    wantJump = true;
            }
            else if (Mathf.Abs(moveX) > 0.3f)
            {
                if (Vector2.Distance(s.SelfPosSim, _stuckAnchorPos) < 0.65f)
                {
                    _stuckTimer += stepDt;
                    if (_stuckTimer >= 0.45f)
                    {
                        _stuckTimer = 0f;
                        _unstickTimer = 0.55f;
                        // Jump over / push away from the blocking wall
                        bool blockedLeft = s.DistLeftWall < 2.2f;
                        bool blockedRight = s.DistRightWall < 2.2f;
                        if (blockedLeft && !blockedRight) _unstickDir = 1f;
                        else if (blockedRight && !blockedLeft) _unstickDir = -1f;
                        else _unstickDir = -Mathf.Sign(moveX);
                        wantJump = true;
                        moveX = _unstickDir;
                    }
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

            // Dynamic block hop-over if blocking horizontal path
            for (int i = 0; i < s.DynBlockCount; i++)
            {
                DynBlockSnapshot blk = s.DynBlocks[i];
                float dx = blk.PosSim.x - s.SelfPosSim.x;
                float dy = blk.PosSim.y - s.SelfPosSim.y;
                if (Mathf.Abs(dy) < blk.HalfHeight + 1.4f && Mathf.Abs(dx) < blk.HalfWidth + 2.6f && dx * moveX > 0f)
                {
                    wantJump = true;
                    break;
                }
            }

            // Hazard avoidance
            for (int i = 0; i < s.HazardCount; i++)
            {
                HazardSnapshot hz = s.Hazards[i];
                Vector2 fromHz = s.SelfPosSim - hz.PosSim;
                float d = fromHz.magnitude;
                if (d < hz.Radius + (hz.IsKillBox ? 5.5f : 3.5f))
                {
                    moveX = fromHz.x >= 0f ? 1f : -1f;
                    if (fromHz.y < 1.5f) wantJump = true;
                    break;
                }
            }

            // Edge & pit hysteresis safety
            float edgeLeft = s.SelfPosSim.x;
            float edgeRight = _reader.ArenaWidth - s.SelfPosSim.x;
            if (edgeLeft < 4.5f) { moveX = 1f; if (s.PitDropLeft > 14f) wantJump = true; }
            else if (edgeRight < 4.5f) { moveX = -1f; if (s.PitDropRight > 14f) wantJump = true; }
            if (s.PitDropCenter > 18f && s.SelfVelSim.y > 2.5f && s.SelfJumpsLeft > 0)
                wantJump = true;
            if (moveX < -0.2f && s.PitDropLeft > 16f && s.SelfGrounded)
                wantJump = true;
            if (moveX > 0.2f && s.PitDropRight > 16f && s.SelfGrounded)
                wantJump = true;

            // 5. Aiming: calibrated linear lead + ballistic gravity drop + optional noisy bank shot
            float bulletSpd = Mathf.Max(14f, s.SelfBulletSpeed);
            float flightTime = Mathf.Clamp(dist / bulletSpd, 0.02f, 0.70f);
            Vector2 leadPos = s.OppPosSim + _trackedOppVel * (flightTime * prof.LeadScale);
            // Compensate for projectile gravity (Y-down sim coords: aim slightly higher = negative Y)
            leadPos.y -= 0.5f * s.SelfBulletGravity * flightTime * flightTime * 0.75f;
            Vector2 toLead = leadPos - s.SelfPosSim;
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

            // 6. Blocking: capped-K noisy threat estimation + offensive/card block tactics
            bool wantBlock = false;
            bool blockReady = s.SelfBlockCdRem <= 0.02f && !s.SelfBlocking && _blockIntentCd <= 0f;

            if (blockReady)
            {
                // Defensive bullet threat (capped to top-K nearest bullets, human-imperfect)
                if (IsThreatenedByBullets(s, prof))
                {
                    if (_rng.NextDouble() >= prof.BlockWhiffProb)
                    {
                        wantBlock = true;
                        _blockIntentCd = prof.BlockIntentCooldown;
                    }
                    else
                    {
                        _blockIntentCd = prof.BlockIntentCooldown * 0.7f;
                    }
                }

                // Offensive close-range block (Saw / Shield Charge / Echo / Teleport / Healing Field)
                if (!wantBlock)
                {
                    float offBias = arch.OffensiveBlockBias + mods.OffensiveBlockBonus;
                    // Only pop Healing Field proactively when safe (don't waste block right before taking a lethal shot)
                    if (s.SelfBuild.HasHealingField && s.SelfHpFrac < 0.55f && s.EnemyBulletCount == 0 && (dist > 14f || s.OppReloading))
                    {
                        wantBlock = true;
                        _blockIntentCd = prof.BlockIntentCooldown;
                    }
                    else if (s.SelfBuild.HasTeleport && dist > 6f && dist < 24f && mods.TeleportAggro > 0.5f && _rng.NextDouble() < 0.25)
                    {
                        wantBlock = true;
                        _blockIntentCd = prof.BlockIntentCooldown;
                    }
                    else if (dist < 6.8f && offBias > 0.55f && _rng.NextDouble() < 0.35 * offBias)
                    {
                        wantBlock = true;
                        _blockIntentCd = prof.BlockIntentCooldown;
                    }
                }
            }

            // 7. Firing discipline (with Empower block-before-fire & BaitPunisher patience)
            bool wantShoot = false;
            bool canFire = !s.SelfReloading && s.SelfAmmoFrac > 0.001f;
            float aimErr = Mathf.Abs(WrapAngle(_baseAimAngle - _targetAimAngle));

            if (canFire)
            {
                // Empower: proactively block right before firing if block is ready and we have LOS
                if (blockReady && !wantBlock && mods.BlockBeforeFire > 0.45f && (s.HasLineOfSight || s.SelfBuild.HasDrill) && !s.SelfEmpowered)
                {
                    wantBlock = true;
                    _blockIntentCd = prof.BlockIntentCooldown;
                }
                else if (s.OppBlocking && mods.MagDumpBonus < 0.5f)
                {
                    // Don't feed free reflects into an active opponent block
                    wantShoot = false;
                }
                else if (_baitHoldTimer > 0f)
                {
                    wantShoot = false;
                }
                else if (s.HasLineOfSight || s.SelfBuild.HasDrill || hasBankShot || mods.MagDumpBonus > 0.55f)
                {
                    float maxErr = s.SelfBuild.HasBuckshot ? 0.30f : (hasBankShot ? 0.18f : 0.14f);
                    if (aimErr <= maxErr)
                    {
                        // BaitPunisher occasionally holds 0.22s to bait opponent block before punishing
                        if (arch.BaitPatience > 0.65f && s.OppBlockCdRem <= 0.05f && dist < 16f && _baitHoldTimer <= 0f && _rng.NextDouble() < 0.18)
                        {
                            _baitHoldTimer = 0.22f;
                            wantShoot = false;
                        }
                        else
                        {
                            wantShoot = true;
                        }
                    }
                }
            }

            // 8. 15 Hz delayed Remote bullet steering (slew-limited cursor, zero 60/71 Hz cheat)
            if (s.HasOwnRemote)
            {
                _remoteOrbitTimer += stepDt;
                Vector2 desiredSim = s.OppPosSim;
                if (s.SelfBuild.HasGrow && _remoteOrbitTimer < 0.65f)
                {
                    // Orbit upward briefly to build Grow multiplier while staying below ceiling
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
            else
            {
                _hasRemoteTarget = false;
                _hasRemoteCursor = false;
                _remoteOrbitTimer = 0f;
            }

            _moveDirX = Mathf.Clamp(moveX, -1f, 1f);
            bool canJumpNow = _jumpCooldown <= 0f && (s.SelfGrounded || s.SelfJumpsLeft > 0 || s.DistLeftWall < 1.6f || s.DistRightWall < 1.6f);
            if (wantJump && canJumpNow)
            {
                _wantJump = true;
                _jumpHoldTimer = 0.09f;
                _jumpCooldown = 0.20f;
            }
            else
            {
                _wantJump = false;
            }
            _wantShoot = wantShoot;
            _wantBlock = wantBlock;
        }

        private void UpdateFsmState(ScriptedSnapshot s, ArchetypeParams arch, TacticalModifiers mods, float dist)
        {
            // High-priority safety override: OOB / pit recovery
            if (s.SelfPosSim.x < 3.5f || s.SelfPosSim.x > _reader.ArenaWidth - 3.5f ||
                s.SelfPosSim.y > _reader.ArenaHeight - 4.0f || (s.PitDropCenter > 18f && !s.SelfGrounded))
            {
                ActiveFsmState = BotFsmState.Recover;
                _fsmTimer = 0.35f;
                return;
            }

            // Reload retreat (unless Radiance wants to rush)
            if ((s.SelfReloading || s.SelfAmmoFrac <= arch.ReloadCoverThresh) && mods.ReloadRushBonus < 0.5f)
            {
                ActiveFsmState = BotFsmState.ReloadRetreat;
                _fsmTimer = 0.40f;
                return;
            }

            // Punish window: opponent reloading or block on cooldown
            if ((s.OppReloading || s.OppBlockCdRem > 1.2f) && !s.SelfReloading && dist < 24f)
            {
                if (ActiveFsmState != BotFsmState.Punish)
                {
                    ActiveFsmState = BotFsmState.Punish;
                    _fsmTimer = RandRange(0.55f, 1.10f);
                }
                return;
            }

            // Markov commitment timer
            if (_fsmTimer > 0f)
                return;

            double r = _rng.NextDouble();
            if (arch.CoverAffinity > 0.65f && r < arch.CoverAffinity)
                ActiveFsmState = BotFsmState.PeekFire;
            else
                ActiveFsmState = BotFsmState.Engage;

            _fsmTimer = RandRange(0.45f, 1.30f);
        }

        private TacticalModifiers ComputeCardModifiers(ScriptedSnapshot s, DifficultyProfile prof, float dist)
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

            // Scan all visible enemy bullets up to ThreatK closing threats using true segment CPA over [0, horizon]
            for (int i = 0; i < s.EnemyBulletCount; i++)
            {
                BulletSnapshot b = s.EnemyBullets[i];
                Vector2 toSelf = s.SelfPosSim - b.PosSim;
                float dist = toSelf.magnitude;
                if (dist > 26f) continue;

                float spdSq = b.VelSim.sqrMagnitude;
                if (spdSq < 4f) continue;

                float proj = Vector2.Dot(toSelf, b.VelSim);
                if (proj <= 0f) continue;

                evaluated++;
                float tCpa = Mathf.Clamp(proj / spdSq, 0f, horizon);
                Vector2 closest = b.PosSim + b.VelSim * tCpa;
                float missDist = Vector2.Distance(closest, s.SelfPosSim);

                // Only block if bullet will reach near us within the reaction+block horizon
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
                if (_reader.RaycastTerrainSim(s.SelfPosSim, dir, 22f, out Vector2 hitPt, out Vector2 hitN))
                {
                    Vector2 refl = Vector2.Reflect(dir, hitN).normalized;
                    Vector2 toOpp = s.OppPosSim - hitPt;
                    float d = toOpp.magnitude;
                    if (d > 1.5f && d < 26f)
                    {
                        float align = Vector2.Dot(refl, toOpp / d);
                        if (align > 0.92f && _reader.HasLineOfSightSim(hitPt + hitN * 0.25f, s.OppPosSim))
                        {
                            bankAngle = testAngle + SampleStandardNormal() * prof.BankNoiseRad;
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private void ClearInput(GeneralInput input)
        {
            input.direction = Vector3.zero;
            input.jumpWasPressed = false;
            input.jumpIsPressed = false;
            input.shootWasPressed = false;
            input.shootIsPressed = false;
            input.shootWasReleased = false;
            input.shieldWasPressed = false;
            input.acceptWasPressed = false;
            _prevJump = false;
            _prevShoot = false;
            _prevBlock = false;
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
