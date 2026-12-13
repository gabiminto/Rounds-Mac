using System;
using UnityEngine;

namespace RoundsNeuralBot
{
    public enum DifficultyPreset
    {
        Casual,      // ~260 ms reaction delay (16 ticks at 60 Hz)
        Competitive, // ~200 ms reaction delay (12 ticks at 60 Hz, matches training 11-14 ticks)
        Sweaty       // ~150 ms reaction delay (9 ticks at 60 Hz)
    }

    /// <summary>
    /// Human-like motor controller matching layer2-arena's HumanMotorState & apply_neural_decision:
    /// - 60 Hz observation ring buffer capture
    /// - 15 Hz (66.7 ms) neural policy decision cadence using reaction-delayed observations
    /// - Relative lead-angle aiming around delayed opponent bearing
    /// - 10.5 rad/s aim slew-rate clamping + Ornstein-Uhlenbeck micro-jitter
    /// - Remote bullet steering around delayed opponent position
    /// - Clean GeneralInput injection for Player 2 during Local 1v1 combat
    /// </summary>
    internal sealed class HumanMotorController
    {
        private const float SIM_DT = 1f / 60f;
        private const float DECISION_INTERVAL = 4f * SIM_DT; // 15 Hz (66.67 ms)
        private const float MAX_AIM_SLEW_RAD_PER_SEC = 10.5f;
        private const float MAX_AIM_SLEW_PER_60HZ_TICK = MAX_AIM_SLEW_RAD_PER_SEC * SIM_DT; // 0.175 rad/tick
        private const float HALF_PI = Mathf.PI * 0.5f;

        private readonly RoundsObsExtractor _extractor = new RoundsObsExtractor();
        private readonly float[] _outBuf = new float[NeuralNet.OUT_DIM];
        private readonly float[] _prevDelayedObs = new float[NeuralNet.BASE_OBS_DIM];
        private readonly float[] _obs160 = new float[NeuralNet.OBS_DIM];
        private bool _hasPrevObs;
        private readonly System.Random _rng = new System.Random();

        // Accumulators for 60 Hz obs capture & 15 Hz neural decisions
        private float _obsAccum;
        private float _decisionAccum;
        private float _roundElapsed;

        // Motor aim state (in SIM coordinates, Y-down)
        private float _baseAimAngle = Mathf.PI; // Facing left initially (Player 2)
        private float _targetAimAngle = Mathf.PI;
        private float _ouJitter;
        private int _roundReactionJitterTicks;

        // Cached 15 Hz decision outputs
        private float _moveDirX;
        private bool _wantJump;
        private bool _wantShoot;
        private bool _wantBlock;
        private Vector2 _remoteTargetUnity;
        private bool _hasRemoteTarget;

        // Previous-frame button state for clean edge detection
        private bool _prevJump;
        private bool _prevShoot;
        private bool _prevBlock;
        private float _jumpHoldTimer;

        // Telemetry for F8 overlay
        public float LastValuePred { get; private set; }
        public int EffectiveReactionMs { get; private set; } = 200;

        public void ResetRound()
        {
            _extractor.Reset();
            Array.Clear(_prevDelayedObs, 0, NeuralNet.BASE_OBS_DIM);
            _hasPrevObs = false;
            _obsAccum = 0f;
            _decisionAccum = 0f;
            _roundElapsed = 0f;
            _baseAimAngle = Mathf.PI;
            _targetAimAngle = Mathf.PI;
            _ouJitter = 0f;
            _moveDirX = 0f;
            _wantJump = false;
            _wantShoot = false;
            _wantBlock = false;
            _prevJump = false;
            _prevShoot = false;
            _prevBlock = false;
            _jumpHoldTimer = 0f;
            _hasRemoteTarget = false;
            _roundReactionJitterTicks = _rng.Next(-1, 2); // +/- 16.7ms natural human variance per round
        }

        private int GetReactionDelayTicks(DifficultyPreset preset)
        {
            int baseTicks;
            switch (preset)
            {
                case DifficultyPreset.Casual:
                    baseTicks = 16; // 267 ms
                    break;
                case DifficultyPreset.Sweaty:
                    baseTicks = 9; // 150 ms
                    break;
                case DifficultyPreset.Competitive:
                default:
                    baseTicks = 12; // 200 ms (center of training 11..14 ticks)
                    break;
            }
            int ticks = Mathf.Clamp(baseTicks + _roundReactionJitterTicks, 6, RoundsObsExtractor.RING_SIZE - 1);
            EffectiveReactionMs = Mathf.RoundToInt(ticks * (1000f / 60f));
            return ticks;
        }

        /// <summary>
        /// Steps the neural bot and writes inputs directly into <paramref name="input"/>.
        /// Called once per Unity frame from Harmony prefix on GeneralInput.Update.
        /// </summary>
        public void StepAndInject(
            GeneralInput input,
            Player bot,
            Player opp,
            NeuralNet net,
            DifficultyPreset preset,
            float dt)
        {
            if (input == null || bot == null || opp == null || net == null)
                return;

            dt = Mathf.Clamp(dt, 0.001f, 0.05f);
            _roundElapsed += dt;

            // Respect ROUNDS lock/stun/silence states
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
                ClearInput(input);
                return;
            }

            // 1. Capture 60 Hz observation into reaction-delay ring buffer
            _obsAccum += dt;
            int obsSteps = 0;
            while (_obsAccum >= SIM_DT && obsSteps < 3)
            {
                _obsAccum -= SIM_DT;
                _extractor.CaptureTick(bot, opp, _roundElapsed);
                obsSteps++;
            }

            // 2. Run 15 Hz neural decision using ONLY reaction-delayed observation
            _decisionAccum += dt;
            if (_decisionAccum >= DECISION_INTERVAL)
            {
                _decisionAccum %= DECISION_INTERVAL;
                int delayTicks = GetReactionDelayTicks(preset);
                float[] delayedObs = _extractor.GetDelayedObs(delayTicks);

                Array.Copy(delayedObs, 0, _obs160, 0, NeuralNet.BASE_OBS_DIM);
                for (int k = 0; k < NeuralNet.BASE_OBS_DIM; k++)
                {
                    _obs160[NeuralNet.BASE_OBS_DIM + k] = _hasPrevObs ? (delayedObs[k] - _prevDelayedObs[k]) : 0f;
                }
                Array.Copy(delayedObs, 0, _prevDelayedObs, 0, NeuralNet.BASE_OBS_DIM);
                _hasPrevObs = true;

                net.ActDeterministic(
                    _obs160,
                    _outBuf,
                    out float moveX,
                    out float aimLeadNorm,
                    out float remoteDx,
                    out float remoteDy,
                    out bool wantJump,
                    out bool wantShoot,
                    out bool wantBlock,
                    out float valuePred);

                LastValuePred = valuePred;

                // Relative lead-angle aiming around delayed opponent bearing (exact match to sim.rs)
                float delayedDx = delayedObs[11] * _extractor.ArenaWidth;
                float delayedDy = delayedObs[12] * _extractor.ArenaHeight;
                float delayedBearing = Mathf.Atan2(delayedDy, delayedDx);
                float leadRad = Mathf.Clamp(aimLeadNorm, -1f, 1f) * HALF_PI;
                _targetAimAngle = WrapAngle(delayedBearing + leadRad);

                // Remote bullet cursor around delayed opponent position
                float delayedOx = delayedObs[0] * _extractor.ArenaWidth + delayedDx;
                float delayedOy = delayedObs[1] * _extractor.ArenaHeight + delayedDy;
                float steerSimX = Mathf.Clamp(delayedOx + Mathf.Clamp(remoteDx, -1f, 1f) * 14f, 1f, _extractor.ArenaWidth - 1f);
                float steerSimY = Mathf.Clamp(delayedOy + Mathf.Clamp(remoteDy, -1f, 1f) * 10f, 1f, _extractor.ArenaHeight - 1f);
                _remoteTargetUnity = _extractor.SimToUnityPos(steerSimX, steerSimY);
                _hasRemoteTarget = _extractor.HasActiveOwnRemoteBullet;

                _moveDirX = Mathf.Clamp(moveX, -1f, 1f);
                _wantJump = wantJump;
                _wantShoot = wantShoot;
                _wantBlock = wantBlock;

                if (_wantJump)
                {
                    _jumpHoldTimer = 0.18f;
                }
            }

            // 3. Smooth human aim slew (10.5 rad/s) + OU micro-jitter
            float maxSlew = MAX_AIM_SLEW_RAD_PER_SEC * dt;
            float diff = WrapAngle(_targetAimAngle - _baseAimAngle);
            float slew = Mathf.Clamp(diff, -maxSlew, maxSlew);
            _baseAimAngle = WrapAngle(_baseAimAngle + slew);

            float turnFrac = Mathf.Clamp01(Mathf.Abs(slew) / Mathf.Max(maxSlew, 1e-5f));
            float sigma = 0.025f * (1f + 0.5f * turnFrac) * Mathf.Sqrt(dt / SIM_DT);
            float noise = SampleStandardNormal();
            float decay = 0.25f * (dt / SIM_DT);
            _ouJitter += -decay * _ouJitter + sigma * noise;
            _ouJitter = Mathf.Clamp(_ouJitter, -0.12f, 0.12f);

            float actualSimAngle = _baseAimAngle + _ouJitter;
            // Convert SIM (Y-down) aim vector back to Unity (Y-up)
            Vector3 unityAim = new Vector3(Mathf.Cos(actualSimAngle), -Mathf.Sin(actualSimAngle), 0f);

            // When steering an active Remote bullet and not actively firing a new shot,
            // point aimDirection toward the neural Remote cursor so ROUNDS' RemoteControl tracks it.
            if (_hasRemoteTarget && !_wantShoot)
            {
                Vector2 toRemote = _remoteTargetUnity - (Vector2)bot.transform.position;
                if (toRemote.sqrMagnitude > 0.04f)
                {
                    Vector2 dir = toRemote.normalized;
                    unityAim = new Vector3(dir.x, dir.y, 0f);
                }
            }

            // 4. Write clean inputs into GeneralInput
            float deadzonedMove = Mathf.Abs(_moveDirX) < 0.12f ? 0f : _moveDirX;
            input.direction = new Vector3(deadzonedMove, 0f, 0f);
            if (Mathf.Abs(deadzonedMove) >= 0.12f)
                input.latestPressedDirection = input.direction;

            input.aimDirection = unityAim;
            input.lastAimDirection = unityAim;

            // Jump: brief hold matches sim.rs jump_hold = 0.2s
            bool jumpNow = _wantJump || _jumpHoldTimer > 0f;
            if (_jumpHoldTimer > 0f) _jumpHoldTimer = Mathf.Max(0f, _jumpHoldTimer - dt);
            input.jumpWasPressed = _wantJump && !_prevJump;
            input.jumpIsPressed = jumpNow;
            _prevJump = _wantJump;

            // Shoot
            bool canAct = !input.silencedInput;
            bool shootNow = canAct && _wantShoot;
            input.shootWasPressed = shootNow && !_prevShoot;
            input.shootIsPressed = shootNow;
            input.shootWasReleased = !shootNow && _prevShoot;
            _prevShoot = shootNow;

            // Block (Shield)
            bool blockNow = canAct && _wantBlock;
            input.shieldWasPressed = blockNow && !_prevBlock;
            _prevBlock = blockNow;

            input.acceptWasPressed = false;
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
