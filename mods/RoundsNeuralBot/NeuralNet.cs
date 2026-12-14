using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoundsNeuralBot
{
    /// <summary>
    /// Serializable metadata + weights matching layer2-arena's v3 NeuralCheckpoint JSON schema.
    /// </summary>
    public sealed class NeuralCheckpointData
    {
        public string Version = NeuralNet.CHECKPOINT_VERSION;
        public int Generation;
        public string CheckpointId = "unknown";
        public ulong Seed;
        public int[] Arch = new int[4];
        public int[] CriticArch = new int[4];
        public int[] ObjArch = new int[2];
        public float[] ObjWeights;
        public float[] ActorWeights;
        public float[] CriticWeights;
        public float[] ObsRmsMean;
        public float[] ObsRmsVar;
        public ulong ObsRmsCount;
        public double Elo;
        public double HoldoutWinRate;
        public long MatchesPlayed;
    }

    /// <summary>
    /// Pure C# zero-dependency v3 Shared Object Encoder + Decoupled Actor-Critic network:
    /// - RunningMeanStd normalization over 136 obs floats (80 base + 56 dynamic deltas)
    /// - Shared Object Encoder: 8 -> 16 (tanh) + attention pooling (16) + max pooling (16) = 32 pooled floats (161 params)
    /// - Actor MLP:  168 -> 128 (tanh) -> 64 (tanh) -> 7 (linear) + 4 log_std = 30,347 params
    /// - Critic MLP: 168 ->  96 (tanh) -> 48 (tanh) -> 1 (linear)             = 20,929 params
    /// Numerically identical to Rust's NeuralPolicy::forward in layer2-arena/src/nn_policy.rs.
    /// </summary>
    public sealed class NeuralNet
    {
        public const string CHECKPOINT_VERSION = "v3-obj-encoder";

        public const int BASE_OBS_DIM = 80;
        public const int DELTA_OBS_DIM = 56;
        public const int OBS_DIM = BASE_OBS_DIM + DELTA_OBS_DIM; // 136

        // Shared Object Encoder dimensions
        public const int OBJ_FEAT_DIM = 8;
        public const int OBJ_EMB_DIM = 16;
        public const int MAX_OBJECTS = 64;
        public const int POOLED_DIM = OBJ_EMB_DIM * 2; // 32
        public const int INPUT_DIM = OBS_DIM + POOLED_DIM; // 168

        public const int OUT_DIM = 8; // 7 actor outputs + 1 critic value

        // Actor dimensions
        public const int ACTOR_H1_DIM = 128;
        public const int ACTOR_H2_DIM = 64;
        public const int ACTOR_OUT_DIM = 7;
        public const int LOG_STD_DIM = 4;

        // Critic dimensions
        public const int CRITIC_H1_DIM = 96;
        public const int CRITIC_H2_DIM = 48;
        public const int CRITIC_OUT_DIM = 1;

        // Shared Object Encoder parameter layout (161 floats)
        private const int OBJ_W_LEN = OBJ_EMB_DIM * OBJ_FEAT_DIM; // 128
        private const int OBJ_B_LEN = OBJ_EMB_DIM;                // 16
        private const int OBJ_ATT_W_LEN = OBJ_EMB_DIM;            // 16
        private const int OBJ_ATT_B_LEN = 1;                      // 1
        public const int OBJ_PARAM_COUNT = OBJ_W_LEN + OBJ_B_LEN + OBJ_ATT_W_LEN + OBJ_ATT_B_LEN; // 161

        private const int OBJ_W_OFF = 0;
        private const int OBJ_B_OFF = OBJ_W_OFF + OBJ_W_LEN;
        private const int OBJ_ATT_W_OFF = OBJ_B_OFF + OBJ_B_LEN;
        private const int OBJ_ATT_B_OFF = OBJ_ATT_W_OFF + OBJ_ATT_W_LEN;

        // Actor MLP parameter layout (30,347 floats)
        private const int W1_LEN = INPUT_DIM * ACTOR_H1_DIM;      // 21,504
        private const int B1_LEN = ACTOR_H1_DIM;                  // 128
        private const int W2_LEN = ACTOR_H1_DIM * ACTOR_H2_DIM;   // 8,192
        private const int B2_LEN = ACTOR_H2_DIM;                  // 64
        private const int W3_LEN = ACTOR_H2_DIM * ACTOR_OUT_DIM;  // 448
        private const int B3_LEN = ACTOR_OUT_DIM;                 // 7
        private const int LOG_STD_LEN = LOG_STD_DIM;              // 4
        public const int ACTOR_PARAM_COUNT = W1_LEN + B1_LEN + W2_LEN + B2_LEN + W3_LEN + B3_LEN + LOG_STD_LEN; // 30,347

        private const int W1_OFF = 0;
        private const int B1_OFF = W1_OFF + W1_LEN;
        private const int W2_OFF = B1_OFF + B1_LEN;
        private const int B2_OFF = W2_OFF + W2_LEN;
        private const int W3_OFF = B2_OFF + B2_LEN;
        private const int B3_OFF = W3_OFF + W3_LEN;

        // Critic MLP parameter layout (20,929 floats)
        private const int CW1_LEN = INPUT_DIM * CRITIC_H1_DIM;        // 16,128
        private const int CB1_LEN = CRITIC_H1_DIM;                    // 96
        private const int CW2_LEN = CRITIC_H1_DIM * CRITIC_H2_DIM;    // 4,608
        private const int CB2_LEN = CRITIC_H2_DIM;                    // 48
        private const int CW3_LEN = CRITIC_H2_DIM * CRITIC_OUT_DIM;   // 48
        private const int CB3_LEN = CRITIC_OUT_DIM;                   // 1
        public const int CRITIC_PARAM_COUNT = CW1_LEN + CB1_LEN + CW2_LEN + CB2_LEN + CW3_LEN + CB3_LEN; // 20,929

        private const int CW1_OFF = 0;
        private const int CB1_OFF = CW1_OFF + CW1_LEN;
        private const int CW2_OFF = CB1_OFF + CB1_LEN;
        private const int CB2_OFF = CW2_OFF + CW2_LEN;
        private const int CW3_OFF = CB2_OFF + CB2_LEN;
        private const int CB3_OFF = CW3_OFF + CW3_LEN;

        private const float LOGIT_CLAMP = 12.0f;

        public NeuralCheckpointData Metadata { get; }
        public bool IsFallback { get; }

        private readonly float[] _objWeights;
        private readonly float[] _actorWeights;
        private readonly float[] _criticWeights;
        private readonly float[] _obsRmsMean;
        private readonly float[] _obsRmsVar;
        private readonly ulong _obsRmsCount;

        // Pre-allocated zero-GC inference scratch buffers
        private readonly float[] _objEmbs = new float[MAX_OBJECTS * OBJ_EMB_DIM];
        private readonly float[] _objLogits = new float[MAX_OBJECTS];
        private readonly float[] _objAttWeights = new float[MAX_OBJECTS];
        private readonly float[] _attPool = new float[OBJ_EMB_DIM];
        private readonly float[] _maxPool = new float[OBJ_EMB_DIM];
        private readonly float[] _input168 = new float[INPUT_DIM];
        private readonly float[] _actorH1 = new float[ACTOR_H1_DIM];
        private readonly float[] _actorH2 = new float[ACTOR_H2_DIM];
        private readonly float[] _criticH1 = new float[CRITIC_H1_DIM];
        private readonly float[] _criticH2 = new float[CRITIC_H2_DIM];

        private NeuralNet(
            NeuralCheckpointData meta,
            float[] objWeights,
            float[] actorWeights,
            float[] criticWeights,
            float[] obsRmsMean,
            float[] obsRmsVar,
            ulong obsRmsCount,
            bool isFallback)
        {
            Metadata = meta;
            _objWeights = objWeights;
            _actorWeights = actorWeights;
            _criticWeights = criticWeights;
            _obsRmsMean = obsRmsMean;
            _obsRmsVar = obsRmsVar;
            _obsRmsCount = obsRmsCount;
            IsFallback = isFallback;
        }

        public static NeuralNet CreateFallback()
        {
            var objW = new float[OBJ_PARAM_COUNT];
            var actW = new float[ACTOR_PARAM_COUNT];
            var crtW = new float[CRITIC_PARAM_COUNT];
            var rmsMean = new float[OBS_DIM];
            var rmsVar = new float[OBS_DIM];
            for (int i = 0; i < OBS_DIM; i++) rmsVar[i] = 1f;

            // Bias shoot slightly positive when untrained so fallback bot at least fires
            actW[B3_OFF + 5] = 0.15f;

            var meta = new NeuralCheckpointData
            {
                Version = CHECKPOINT_VERSION,
                Generation = 0,
                CheckpointId = "fallback-untrained",
                Arch = new[] { INPUT_DIM, ACTOR_H1_DIM, ACTOR_H2_DIM, ACTOR_OUT_DIM },
                CriticArch = new[] { INPUT_DIM, CRITIC_H1_DIM, CRITIC_H2_DIM, CRITIC_OUT_DIM },
                ObjArch = new[] { OBJ_FEAT_DIM, OBJ_EMB_DIM },
                ObjWeights = objW,
                ActorWeights = actW,
                CriticWeights = crtW,
                ObsRmsMean = rmsMean,
                ObsRmsVar = rmsVar,
                ObsRmsCount = 0,
                Elo = 1000.0,
                HoldoutWinRate = 0.0,
                MatchesPlayed = 0
            };

            return new NeuralNet(meta, objW, actW, crtW, rmsMean, rmsVar, 0, true);
        }

        public static NeuralNet LoadFromJson(string json, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Checkpoint JSON is empty.";
                return null;
            }

            try
            {
                var root = MiniJson.ParseObject(json);
                if (root == null)
                {
                    error = "Checkpoint JSON root is not an object.";
                    return null;
                }

                string version = MiniJson.GetString(root, "version", "");
                if (!string.IsNullOrEmpty(version) && !string.Equals(version, CHECKPOINT_VERSION, StringComparison.Ordinal))
                {
                    error = $"Unsupported checkpoint version '{version}', expected '{CHECKPOINT_VERSION}'.";
                    return null;
                }

                var meta = new NeuralCheckpointData
                {
                    Version = string.IsNullOrEmpty(version) ? CHECKPOINT_VERSION : version,
                    Generation = MiniJson.GetInt(root, "generation", 0),
                    CheckpointId = MiniJson.GetString(root, "checkpoint_id", "unknown"),
                    Seed = (ulong)Math.Max(0L, MiniJson.GetLong(root, "seed", 0L)),
                    Elo = MiniJson.GetDouble(root, "elo", 1000.0),
                    HoldoutWinRate = MiniJson.GetDouble(root, "holdout_win_rate", 0.0),
                    MatchesPlayed = MiniJson.GetLong(root, "matches_played", 0L)
                };

                if (root.TryGetValue("arch", out var archObj) && archObj is List<object> archList && archList.Count == 4)
                {
                    meta.Arch = new[]
                    {
                        Convert.ToInt32(archList[0], CultureInfo.InvariantCulture),
                        Convert.ToInt32(archList[1], CultureInfo.InvariantCulture),
                        Convert.ToInt32(archList[2], CultureInfo.InvariantCulture),
                        Convert.ToInt32(archList[3], CultureInfo.InvariantCulture)
                    };
                }
                else
                {
                    error = "Checkpoint missing valid 4-element 'arch' array.";
                    return null;
                }

                if (meta.Arch[0] != INPUT_DIM || meta.Arch[1] != ACTOR_H1_DIM || meta.Arch[2] != ACTOR_H2_DIM || meta.Arch[3] != ACTOR_OUT_DIM)
                {
                    error = $"Unsupported checkpoint arch [{string.Join(",", meta.Arch)}], expected [{INPUT_DIM},{ACTOR_H1_DIM},{ACTOR_H2_DIM},{ACTOR_OUT_DIM}].";
                    return null;
                }

                if (root.TryGetValue("critic_arch", out var cArchObj) && cArchObj is List<object> cArchList && cArchList.Count == 4)
                {
                    meta.CriticArch = new[]
                    {
                        Convert.ToInt32(cArchList[0], CultureInfo.InvariantCulture),
                        Convert.ToInt32(cArchList[1], CultureInfo.InvariantCulture),
                        Convert.ToInt32(cArchList[2], CultureInfo.InvariantCulture),
                        Convert.ToInt32(cArchList[3], CultureInfo.InvariantCulture)
                    };
                    if (meta.CriticArch[0] != INPUT_DIM || meta.CriticArch[1] != CRITIC_H1_DIM || meta.CriticArch[2] != CRITIC_H2_DIM || meta.CriticArch[3] != CRITIC_OUT_DIM)
                    {
                        error = $"Unsupported checkpoint critic_arch [{string.Join(",", meta.CriticArch)}], expected [{INPUT_DIM},{CRITIC_H1_DIM},{CRITIC_H2_DIM},{CRITIC_OUT_DIM}].";
                        return null;
                    }
                }
                else
                {
                    meta.CriticArch = new[] { INPUT_DIM, CRITIC_H1_DIM, CRITIC_H2_DIM, CRITIC_OUT_DIM };
                }

                if (root.TryGetValue("obj_arch", out var oArchObj) && oArchObj is List<object> oArchList && oArchList.Count == 2)
                {
                    meta.ObjArch = new[]
                    {
                        Convert.ToInt32(oArchList[0], CultureInfo.InvariantCulture),
                        Convert.ToInt32(oArchList[1], CultureInfo.InvariantCulture)
                    };
                    if (meta.ObjArch[0] != OBJ_FEAT_DIM || meta.ObjArch[1] != OBJ_EMB_DIM)
                    {
                        error = $"Unsupported checkpoint obj_arch [{string.Join(",", meta.ObjArch)}], expected [{OBJ_FEAT_DIM},{OBJ_EMB_DIM}].";
                        return null;
                    }
                }
                else
                {
                    meta.ObjArch = new[] { OBJ_FEAT_DIM, OBJ_EMB_DIM };
                }

                if (!TryReadFloatArray(root, "obj_weights", OBJ_PARAM_COUNT, out float[] objWeights, out error))
                    return null;

                if (!TryReadFloatArray(root, "actor_weights", ACTOR_PARAM_COUNT, out float[] actorWeights, out error))
                    return null;

                float[] criticWeights;
                if (root.ContainsKey("critic_weights"))
                {
                    if (!TryReadFloatArray(root, "critic_weights", CRITIC_PARAM_COUNT, out criticWeights, out error))
                        return null;
                }
                else
                {
                    criticWeights = new float[CRITIC_PARAM_COUNT];
                }

                ulong rmsCount = (ulong)Math.Max(0L, MiniJson.GetLong(root, "obs_rms_count", 0L));
                float[] rmsMean = new float[OBS_DIM];
                float[] rmsVar = new float[OBS_DIM];
                for (int i = 0; i < OBS_DIM; i++) rmsVar[i] = 1f;

                if (rmsCount > 0 && root.ContainsKey("obs_rms_mean") && root.ContainsKey("obs_rms_var"))
                {
                    if (TryReadFloatArray(root, "obs_rms_mean", OBS_DIM, out float[] parsedMean, out _) &&
                        TryReadFloatArray(root, "obs_rms_var", OBS_DIM, out float[] parsedVar, out _))
                    {
                        bool validVar = true;
                        for (int i = 0; i < OBS_DIM; i++)
                        {
                            if (parsedVar[i] < 0f)
                            {
                                validVar = false;
                                break;
                            }
                        }
                        if (validVar)
                        {
                            rmsMean = parsedMean;
                            rmsVar = parsedVar;
                        }
                        else
                        {
                            rmsCount = 0;
                        }
                    }
                    else
                    {
                        rmsCount = 0;
                    }
                }
                else
                {
                    rmsCount = 0;
                }

                meta.ObjWeights = objWeights;
                meta.ActorWeights = actorWeights;
                meta.CriticWeights = criticWeights;
                meta.ObsRmsMean = rmsMean;
                meta.ObsRmsVar = rmsVar;
                meta.ObsRmsCount = rmsCount;

                return new NeuralNet(meta, objWeights, actorWeights, criticWeights, rmsMean, rmsVar, rmsCount, false);
            }
            catch (Exception ex)
            {
                error = $"Checkpoint parse error: {ex.Message}";
                return null;
            }
        }

        private static bool TryReadFloatArray(
            Dictionary<string, object> root,
            string key,
            int expectedLen,
            out float[] result,
            out string error)
        {
            result = null;
            error = null;
            if (!root.TryGetValue(key, out var rawObj))
            {
                error = $"Checkpoint missing '{key}' array.";
                return false;
            }

            float[] arr;
            if (rawObj is float[] fastArr)
            {
                arr = fastArr;
            }
            else if (rawObj is List<object> list)
            {
                arr = new float[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    arr[i] = Convert.ToSingle(list[i], CultureInfo.InvariantCulture);
                }
            }
            else
            {
                error = $"Checkpoint '{key}' field is not an array.";
                return false;
            }

            if (arr.Length != expectedLen)
            {
                error = $"Invalid '{key}' length: expected {expectedLen}, got {arr.Length}.";
                return false;
            }

            for (int i = 0; i < arr.Length; i++)
            {
                if (float.IsNaN(arr[i]) || float.IsInfinity(arr[i]))
                {
                    error = $"Checkpoint '{key}' contains NaN or Infinity at index {i}.";
                    return false;
                }
            }

            result = arr;
            return true;
        }

        /// <summary>
        /// Zero-allocation deterministic v3 forward pass matching Rust NeuralPolicy::forward:
        /// 1. RunningMeanStd normalize obs136 (if obs_rms_count > 0, else raw obs136)
        /// 2. Shared Object Encoder (8 -> 16 tanh) + attention pooling (16) + max pooling (16)
        /// 3. Concatenate [x_norm(136), att_pool(16), max_pool(16)] -> 168
        /// 4. Actor MLP: 168 -> 128 (tanh) -> 64 (tanh) -> 7 (linear; out[0..4] unbounded means, out[4..7] clamped logits)
        /// 5. Critic MLP: 168 -> 96 (tanh) -> 48 (tanh) -> 1 (linear) -> out[7]
        /// </summary>
        public float[] Forward(float[] obs136, float[] flatObjects, int objCount, float[] outBuf = null)
        {
            if (obs136 == null || obs136.Length < OBS_DIM)
                throw new ArgumentException($"Expected observation of length {OBS_DIM}.", nameof(obs136));

            float[] output = outBuf ?? new float[OUT_DIM];
            float[] inp = _input168;

            // 1. Normalize obs136 into inp[0..136]
            if (_obsRmsCount > 0)
            {
                float[] mean = _obsRmsMean;
                float[] var = _obsRmsVar;
                for (int i = 0; i < OBS_DIM; i++)
                {
                    float v = var[i] > 0f ? var[i] : 0f;
                    float denom = (float)Math.Sqrt(v + 1e-4f);
                    float nVal = (obs136[i] - mean[i]) / denom;
                    if (nVal < -5f) nVal = -5f;
                    else if (nVal > 5f) nVal = 5f;
                    inp[i] = nVal;
                }
            }
            else
            {
                Array.Copy(obs136, 0, inp, 0, OBS_DIM);
            }

            // 2. Shared Object Encoder -> inp[136..168]
            int n = flatObjects != null ? Math.Min(objCount, MAX_OBJECTS) : 0;
            if (n <= 0)
            {
                Array.Clear(inp, OBS_DIM, POOLED_DIM);
            }
            else
            {
                float[] ow = _objWeights;
                float[] embs = _objEmbs;
                float[] logits = _objLogits;
                float[] attW = _objAttWeights;
                float[] attPool = _attPool;
                float[] maxPool = _maxPool;

                float maxLogit = float.NegativeInfinity;
                for (int i = 0; i < n; i++)
                {
                    int xOff = i * OBJ_FEAT_DIM;
                    int eOff = i * OBJ_EMB_DIM;
                    float logit = ow[OBJ_ATT_B_OFF];

                    for (int h = 0; h < OBJ_EMB_DIM; h++)
                    {
                        float acc = ow[OBJ_B_OFF + h];
                        int wRow = OBJ_W_OFF + h * OBJ_FEAT_DIM;
                        for (int k = 0; k < OBJ_FEAT_DIM; k++)
                        {
                            acc += ow[wRow + k] * flatObjects[xOff + k];
                        }
                        float e = (float)Math.Tanh(acc);
                        embs[eOff + h] = e;
                        logit += ow[OBJ_ATT_W_OFF + h] * e;
                        if (i == 0 || e > maxPool[h])
                            maxPool[h] = e;
                    }

                    logits[i] = logit;
                    if (logit > maxLogit)
                        maxLogit = logit;
                }

                float sumW = 0f;
                for (int i = 0; i < n; i++)
                {
                    float w = (float)Math.Exp(logits[i] - maxLogit);
                    attW[i] = w;
                    sumW += w;
                }

                Array.Clear(attPool, 0, OBJ_EMB_DIM);
                float invSum = sumW > 0f ? 1f / sumW : 0f;
                for (int i = 0; i < n; i++)
                {
                    float a = attW[i] * invSum;
                    int eOff = i * OBJ_EMB_DIM;
                    for (int h = 0; h < OBJ_EMB_DIM; h++)
                    {
                        attPool[h] += a * embs[eOff + h];
                    }
                }

                Array.Copy(attPool, 0, inp, OBS_DIM, OBJ_EMB_DIM);
                Array.Copy(maxPool, 0, inp, OBS_DIM + OBJ_EMB_DIM, OBJ_EMB_DIM);
            }

            // 3. Actor MLP: 168 -> 128 (tanh) -> 64 (tanh) -> 7 (linear)
            float[] aw = _actorWeights;
            float[] ah1 = _actorH1;
            float[] ah2 = _actorH2;

            for (int j = 0; j < ACTOR_H1_DIM; j++)
            {
                float acc = aw[B1_OFF + j];
                int row = W1_OFF + j * INPUT_DIM;
                for (int i = 0; i < INPUT_DIM; i++)
                {
                    acc += aw[row + i] * inp[i];
                }
                ah1[j] = (float)Math.Tanh(acc);
            }

            for (int j = 0; j < ACTOR_H2_DIM; j++)
            {
                float acc = aw[B2_OFF + j];
                int row = W2_OFF + j * ACTOR_H1_DIM;
                for (int i = 0; i < ACTOR_H1_DIM; i++)
                {
                    acc += aw[row + i] * ah1[i];
                }
                ah2[j] = (float)Math.Tanh(acc);
            }

            for (int j = 0; j < ACTOR_OUT_DIM; j++)
            {
                float acc = aw[B3_OFF + j];
                int row = W3_OFF + j * ACTOR_H2_DIM;
                for (int i = 0; i < ACTOR_H2_DIM; i++)
                {
                    acc += aw[row + i] * ah2[i];
                }

                if (j < 4)
                {
                    output[j] = acc; // Unbounded linear continuous means
                }
                else
                {
                    if (acc < -LOGIT_CLAMP) acc = -LOGIT_CLAMP;
                    else if (acc > LOGIT_CLAMP) acc = LOGIT_CLAMP;
                    output[j] = acc; // Clamped Bernoulli logits
                }
            }

            // 4. Critic MLP: 168 -> 96 (tanh) -> 48 (tanh) -> 1 (linear)
            float[] cw = _criticWeights;
            float[] ch1 = _criticH1;
            float[] ch2 = _criticH2;

            for (int j = 0; j < CRITIC_H1_DIM; j++)
            {
                float acc = cw[CB1_OFF + j];
                int row = CW1_OFF + j * INPUT_DIM;
                for (int i = 0; i < INPUT_DIM; i++)
                {
                    acc += cw[row + i] * inp[i];
                }
                ch1[j] = (float)Math.Tanh(acc);
            }

            for (int j = 0; j < CRITIC_H2_DIM; j++)
            {
                float acc = cw[CB2_OFF + j];
                int row = CW2_OFF + j * CRITIC_H1_DIM;
                for (int i = 0; i < CRITIC_H1_DIM; i++)
                {
                    acc += cw[row + i] * ch1[i];
                }
                ch2[j] = (float)Math.Tanh(acc);
            }

            float vAcc = cw[CB3_OFF];
            for (int i = 0; i < CRITIC_H2_DIM; i++)
            {
                vAcc += cw[CW3_OFF + i] * ch2[i];
            }
            output[7] = vAcc;

            return output;
        }

        public void ActDeterministic(
            float[] obs136,
            float[] flatObjects,
            int objCount,
            float[] outBuf,
            out float moveX,
            out float aimLeadNorm,
            out float remoteDx,
            out float remoteDy,
            out bool wantJump,
            out bool wantShoot,
            out bool wantBlock,
            out float value)
        {
            float[] o = Forward(obs136, flatObjects, objCount, outBuf);
            moveX = ClampUnit(o[0]);
            aimLeadNorm = ClampUnit(o[1]);
            remoteDx = ClampUnit(o[2]);
            remoteDy = ClampUnit(o[3]);
            wantJump = o[4] > 0f;
            wantShoot = o[5] > 0f;
            wantBlock = o[6] > 0f;
            value = o[7];
        }

        private static float ClampUnit(float v)
        {
            if (v < -1f) return -1f;
            if (v > 1f) return 1f;
            return v;
        }
    }

    /// <summary>
    /// Minimal zero-dependency JSON parser compatible with .NET Standard 2.1 / Unity Mono.
    /// Includes a fast-path float[] parser for weight and RMS arrays.
    /// </summary>
    internal sealed class MiniJson
    {
        private readonly string _src;
        private int _pos;

        private MiniJson(string src)
        {
            _src = src;
            _pos = 0;
        }

        public static Dictionary<string, object> ParseObject(string json)
        {
            var p = new MiniJson(json);
            p.SkipWhitespace();
            return p.ReadValue(null) as Dictionary<string, object>;
        }

        public static string GetString(Dictionary<string, object> obj, string key, string fallback = "")
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
                return v.ToString();
            return fallback;
        }

        public static int GetInt(Dictionary<string, object> obj, string key, int fallback = 0)
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
            {
                try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        public static long GetLong(Dictionary<string, object> obj, string key, long fallback = 0L)
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
            {
                try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        public static double GetDouble(Dictionary<string, object> obj, string key, double fallback = 0.0)
        {
            if (obj != null && obj.TryGetValue(key, out var v) && v != null)
            {
                try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
                catch { return fallback; }
            }
            return fallback;
        }

        private void SkipWhitespace()
        {
            int len = _src.Length;
            while (_pos < len)
            {
                char c = _src[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    _pos++;
                else
                    break;
            }
        }

        private object ReadValue(string parentKey)
        {
            SkipWhitespace();
            if (_pos >= _src.Length) return null;
            char c = _src[_pos];
            switch (c)
            {
                case '{': return ReadObject();
                case '[':
                    if (parentKey == "actor_weights")
                        return ReadFloatArray(NeuralNet.ACTOR_PARAM_COUNT);
                    if (parentKey == "critic_weights")
                        return ReadFloatArray(NeuralNet.CRITIC_PARAM_COUNT);
                    if (parentKey == "obj_weights")
                        return ReadFloatArray(NeuralNet.OBJ_PARAM_COUNT);
                    if (parentKey == "obs_rms_mean" || parentKey == "obs_rms_var")
                        return ReadFloatArray(NeuralNet.OBS_DIM);
                    if (parentKey == "weights")
                        return ReadFloatArray(NeuralNet.ACTOR_PARAM_COUNT);
                    return ReadArray();
                case '"': return ReadString();
                case 't':
                    ExpectLiteral("true");
                    return true;
                case 'f':
                    ExpectLiteral("false");
                    return false;
                case 'n':
                    ExpectLiteral("null");
                    return null;
                default:
                    return ReadNumber();
            }
        }

        private Dictionary<string, object> ReadObject()
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            _pos++; // '{'
            SkipWhitespace();
            if (_pos < _src.Length && _src[_pos] == '}')
            {
                _pos++;
                return dict;
            }

            while (_pos < _src.Length)
            {
                SkipWhitespace();
                string key = ReadString();
                SkipWhitespace();
                if (_pos >= _src.Length || _src[_pos] != ':')
                    throw new FormatException($"Expected ':' after key '{key}' at pos {_pos}");
                _pos++;
                object val = ReadValue(key);
                dict[key] = val;
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _src.Length && _src[_pos] == '}')
                {
                    _pos++;
                    return dict;
                }
                throw new FormatException($"Expected ',' or '}}' at pos {_pos}");
            }

            throw new FormatException("Unterminated JSON object.");
        }

        private List<object> ReadArray()
        {
            var list = new List<object>();
            _pos++; // '['
            SkipWhitespace();
            if (_pos < _src.Length && _src[_pos] == ']')
            {
                _pos++;
                return list;
            }

            while (_pos < _src.Length)
            {
                list.Add(ReadValue(null));
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _src.Length && _src[_pos] == ']')
                {
                    _pos++;
                    return list;
                }
                throw new FormatException($"Expected ',' or ']' at pos {_pos}");
            }

            throw new FormatException("Unterminated JSON array.");
        }

        private float[] ReadFloatArray(int initialCapacity)
        {
            var list = new List<float>(initialCapacity);
            _pos++; // '['
            SkipWhitespace();
            if (_pos < _src.Length && _src[_pos] == ']')
            {
                _pos++;
                return list.ToArray();
            }

            while (_pos < _src.Length)
            {
                SkipWhitespace();
                int start = _pos;
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                        _pos++;
                    else
                        break;
                }
                string token = _src.Substring(start, _pos - start);
                list.Add(float.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture));
                SkipWhitespace();
                if (_pos < _src.Length && _src[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_pos < _src.Length && _src[_pos] == ']')
                {
                    _pos++;
                    return list.ToArray();
                }
                throw new FormatException($"Expected ',' or ']' in float array at pos {_pos}");
            }

            throw new FormatException("Unterminated JSON float array.");
        }

        private string ReadString()
        {
            if (_pos >= _src.Length || _src[_pos] != '"')
                throw new FormatException($"Expected '\"' at pos {_pos}");
            _pos++;
            var sb = new StringBuilder();
            while (_pos < _src.Length)
            {
                char c = _src[_pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\')
                {
                    if (_pos >= _src.Length) break;
                    char esc = _src[_pos++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 <= _src.Length)
                            {
                                string hex = _src.Substring(_pos, 4);
                                sb.Append((char)Convert.ToInt32(hex, 16));
                                _pos += 4;
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            throw new FormatException("Unterminated JSON string.");
        }

        private double ReadNumber()
        {
            int start = _pos;
            while (_pos < _src.Length)
            {
                char c = _src[_pos];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                    _pos++;
                else
                    break;
            }
            string token = _src.Substring(start, _pos - start);
            return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private void ExpectLiteral(string lit)
        {
            if (_pos + lit.Length > _src.Length || string.CompareOrdinal(_src, _pos, lit, 0, lit.Length) != 0)
                throw new FormatException($"Expected '{lit}' at pos {_pos}");
            _pos += lit.Length;
        }
    }
}
