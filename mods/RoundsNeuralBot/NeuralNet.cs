using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoundsNeuralBot
{
    /// <summary>
    /// Serializable metadata + weights matching layer2-arena's NeuralCheckpoint JSON schema.
    /// </summary>
    public sealed class NeuralCheckpointData
    {
        public int Generation;
        public string CheckpointId = "unknown";
        public ulong Seed;
        public int[] Arch = new int[4];
        public float[] Weights;
        public double Elo;
        public double HoldoutWinRate;
        public long MatchesPlayed;
    }

    /// <summary>
    /// Pure C# zero-dependency decoupled actor-critic MLP:
    /// - Actor:  160 -> 128 (tanh) -> 64 (tanh) -> 7 + 4 log_std = 29,323 params
    /// - Critic: 160 ->  96 (tanh) -> 48 (tanh) -> 1 (linear)     = 20,161 params
    /// - Total: 49,484 params
    /// Numerically identical to Rust's NeuralPolicy::forward in layer2-arena/src/nn_policy.rs.
    /// </summary>
    public sealed class NeuralNet
    {
        public const int BASE_OBS_DIM = 80;
        public const int OBS_DIM = 160;
        public const int OUT_DIM = 8;

        // Actor dimensions
        public const int ACTOR_H1_DIM = 128;
        public const int ACTOR_H2_DIM = 64;
        public const int ACTOR_OUT_DIM = 7;
        public const int LOG_STD_DIM = 4;

        // Critic dimensions
        public const int CRITIC_H1_DIM = 96;
        public const int CRITIC_H2_DIM = 48;
        public const int CRITIC_OUT_DIM = 1;

        // Actor parameter layout
        private const int W1_LEN = OBS_DIM * ACTOR_H1_DIM;          // 20,480
        private const int B1_LEN = ACTOR_H1_DIM;                    // 128
        private const int W2_LEN = ACTOR_H1_DIM * ACTOR_H2_DIM;     // 8,192
        private const int B2_LEN = ACTOR_H2_DIM;                    // 64
        private const int W3_LEN = ACTOR_H2_DIM * ACTOR_OUT_DIM;    // 448
        private const int B3_LEN = ACTOR_OUT_DIM;                   // 7
        private const int LOG_STD_LEN = LOG_STD_DIM;                // 4

        public const int ACTOR_PARAM_COUNT = W1_LEN + B1_LEN + W2_LEN + B2_LEN + W3_LEN + B3_LEN + LOG_STD_LEN; // 29,323

        private const int W1_OFF = 0;
        private const int B1_OFF = W1_OFF + W1_LEN;
        private const int W2_OFF = B1_OFF + B1_LEN;
        private const int B2_OFF = W2_OFF + W2_LEN;
        private const int W3_OFF = B2_OFF + B2_LEN;
        private const int B3_OFF = W3_OFF + W3_LEN;
        private const int LOG_STD_OFF = B3_OFF + B3_LEN;

        // Critic parameter layout (immediately follows Actor)
        private const int CW1_LEN = OBS_DIM * CRITIC_H1_DIM;        // 15,360
        private const int CB1_LEN = CRITIC_H1_DIM;                  // 96
        private const int CW2_LEN = CRITIC_H1_DIM * CRITIC_H2_DIM;  // 4,608
        private const int CB2_LEN = CRITIC_H2_DIM;                  // 48
        private const int CW3_LEN = CRITIC_H2_DIM * CRITIC_OUT_DIM; // 48
        private const int CB3_LEN = CRITIC_OUT_DIM;                 // 1

        public const int CRITIC_PARAM_COUNT = CW1_LEN + CB1_LEN + CW2_LEN + CB2_LEN + CW3_LEN + CB3_LEN; // 20,161
        public const int PARAM_COUNT = ACTOR_PARAM_COUNT + CRITIC_PARAM_COUNT; // 49,484

        private const int CW1_OFF = ACTOR_PARAM_COUNT;
        private const int CB1_OFF = CW1_OFF + CW1_LEN;
        private const int CW2_OFF = CB1_OFF + CB1_LEN;
        private const int CB2_OFF = CW2_OFF + CW2_LEN;
        private const int CW3_OFF = CB2_OFF + CB2_LEN;
        private const int CB3_OFF = CW3_OFF + CW3_LEN;

        private const float LOGIT_CLAMP = 12.0f;

        public NeuralCheckpointData Metadata { get; }
        public bool IsFallback { get; }

        private readonly float[] _weights;
        private readonly float[] _actorH1 = new float[ACTOR_H1_DIM];
        private readonly float[] _actorH2 = new float[ACTOR_H2_DIM];
        private readonly float[] _criticH1 = new float[CRITIC_H1_DIM];
        private readonly float[] _criticH2 = new float[CRITIC_H2_DIM];

        private NeuralNet(NeuralCheckpointData meta, float[] weights, bool isFallback)
        {
            Metadata = meta;
            _weights = weights;
            IsFallback = isFallback;
        }

        public static NeuralNet CreateFallback()
        {
            var meta = new NeuralCheckpointData
            {
                Generation = 0,
                CheckpointId = "fallback-untrained",
                Arch = new[] { OBS_DIM, ACTOR_H1_DIM, ACTOR_H2_DIM, ACTOR_OUT_DIM },
                Elo = 1000.0,
                HoldoutWinRate = 0.0,
                MatchesPlayed = 0
            };
            var w = new float[PARAM_COUNT];
            // Bias shoot slightly positive when untrained so fallback bot at least fires
            w[B3_OFF + 5] = 0.15f;
            return new NeuralNet(meta, w, true);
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

                var meta = new NeuralCheckpointData
                {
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

                if (meta.Arch[0] != OBS_DIM || meta.Arch[1] != ACTOR_H1_DIM || meta.Arch[2] != ACTOR_H2_DIM || meta.Arch[3] != ACTOR_OUT_DIM)
                {
                    error = $"Unsupported checkpoint arch [{string.Join(",", meta.Arch)}], expected [{OBS_DIM},{ACTOR_H1_DIM},{ACTOR_H2_DIM},{ACTOR_OUT_DIM}].";
                    return null;
                }

                if (!root.TryGetValue("weights", out var weightsObj))
                {
                    error = "Checkpoint missing 'weights' array.";
                    return null;
                }

                float[] weights;
                if (weightsObj is float[] fastArr)
                {
                    weights = fastArr;
                }
                else if (weightsObj is List<object> wList)
                {
                    weights = new float[wList.Count];
                    for (int i = 0; i < wList.Count; i++)
                    {
                        weights[i] = Convert.ToSingle(wList[i], CultureInfo.InvariantCulture);
                    }
                }
                else
                {
                    error = "Checkpoint 'weights' field is not an array.";
                    return null;
                }

                if (weights.Length != PARAM_COUNT)
                {
                    error = $"Invalid neural weight length: expected {PARAM_COUNT}, got {weights.Length}.";
                    return null;
                }

                for (int i = 0; i < weights.Length; i++)
                {
                    if (float.IsNaN(weights[i]) || float.IsInfinity(weights[i]))
                    {
                        error = $"Neural weight at index {i} is NaN or Infinity.";
                        return null;
                    }
                }

                meta.Weights = weights;
                return new NeuralNet(meta, weights, false);
            }
            catch (Exception ex)
            {
                error = $"Checkpoint parse error: {ex.Message}";
                return null;
            }
        }

        /// <summary>
        /// Zero-allocation deterministic forward pass matching Rust NeuralPolicy::forward:
        /// - out[0..4]: continuous Gaussian means (tanh in [-1, 1]) -> [move_x, aim_lead_norm, remote_dx, remote_dy]
        /// - out[4..7]: discrete Bernoulli probabilities (sigmoid(clamped logit) in (0, 1)) -> [jump, shoot, block]
        /// - out[7]: scalar value head (linear critic output)
        /// </summary>
        public float[] Forward(float[] obs, float[] outBuf = null)
        {
            if (obs == null || obs.Length < OBS_DIM)
                throw new ArgumentException($"Expected observation of length {OBS_DIM}.", nameof(obs));

            float[] output = outBuf ?? new float[OUT_DIM];
            float[] w = _weights;

            // Actor MLP: 160 -> 128 (tanh) -> 64 (tanh) -> 7
            float[] ah1 = _actorH1;
            float[] ah2 = _actorH2;

            for (int j = 0; j < ACTOR_H1_DIM; j++)
            {
                float acc = w[B1_OFF + j];
                int row = W1_OFF + j * OBS_DIM;
                for (int i = 0; i < OBS_DIM; i++)
                {
                    acc += w[row + i] * obs[i];
                }
                ah1[j] = (float)Math.Tanh(acc);
            }

            for (int j = 0; j < ACTOR_H2_DIM; j++)
            {
                float acc = w[B2_OFF + j];
                int row = W2_OFF + j * ACTOR_H1_DIM;
                for (int i = 0; i < ACTOR_H1_DIM; i++)
                {
                    acc += w[row + i] * ah1[i];
                }
                ah2[j] = (float)Math.Tanh(acc);
            }

            for (int j = 0; j < ACTOR_OUT_DIM; j++)
            {
                float acc = w[B3_OFF + j];
                int row = W3_OFF + j * ACTOR_H2_DIM;
                for (int i = 0; i < ACTOR_H2_DIM; i++)
                {
                    acc += w[row + i] * ah2[i];
                }

                if (j < 4)
                {
                    output[j] = (float)Math.Tanh(acc);
                }
                else
                {
                    if (acc < -LOGIT_CLAMP) acc = -LOGIT_CLAMP;
                    else if (acc > LOGIT_CLAMP) acc = LOGIT_CLAMP;
                    output[j] = 1f / (1f + (float)Math.Exp(-acc));
                }
            }

            // Critic MLP: 160 -> 96 (tanh) -> 48 (tanh) -> 1 (linear)
            float[] ch1 = _criticH1;
            float[] ch2 = _criticH2;

            for (int j = 0; j < CRITIC_H1_DIM; j++)
            {
                float acc = w[CB1_OFF + j];
                int row = CW1_OFF + j * OBS_DIM;
                for (int i = 0; i < OBS_DIM; i++)
                {
                    acc += w[row + i] * obs[i];
                }
                ch1[j] = (float)Math.Tanh(acc);
            }

            for (int j = 0; j < CRITIC_H2_DIM; j++)
            {
                float acc = w[CB2_OFF + j];
                int row = CW2_OFF + j * CRITIC_H1_DIM;
                for (int i = 0; i < CRITIC_H1_DIM; i++)
                {
                    acc += w[row + i] * ch1[i];
                }
                ch2[j] = (float)Math.Tanh(acc);
            }

            float vAcc = w[CB3_OFF];
            for (int i = 0; i < CRITIC_H2_DIM; i++)
            {
                vAcc += w[CW3_OFF + i] * ch2[i];
            }
            output[7] = vAcc;

            return output;
        }

        public void ActDeterministic(float[] obs, float[] outBuf, out float moveX, out float aimLeadNorm,
            out float remoteDx, out float remoteDy, out bool wantJump, out bool wantShoot, out bool wantBlock,
            out float value)
        {
            float[] o = Forward(obs, outBuf);
            moveX = o[0];
            aimLeadNorm = o[1];
            remoteDx = o[2];
            remoteDy = o[3];
            wantJump = o[4] > 0.5f;
            wantShoot = o[5] > 0.5f;
            wantBlock = o[6] > 0.5f;
            value = o[7];
        }
    }

    /// <summary>
    /// Minimal zero-dependency JSON parser compatible with .NET Standard 2.1 / Unity Mono.
    /// Includes a fast-path float[] parser for "weights" arrays.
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
                    if (parentKey == "weights")
                        return ReadFloatArray();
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
                    throw new FormatException($"Expected ':' at pos {_pos}");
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

        private float[] ReadFloatArray()
        {
            var list = new List<float>(NeuralNet.PARAM_COUNT);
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
