using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RoundsScriptedBot
{
    public enum DraftMode
    {
        SmartSynergy,
        Random
    }

    /// <summary>
    /// Parsed solo win rates + pairwise synergies from card-synergies.json.
    /// </summary>
    internal sealed class CardSynergyDb
    {
        // Normalized card key -> canonical id
        private readonly Dictionary<string, string> _aliasToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Canonical id -> solo win rate [0..1]
        private readonly Dictionary<string, float> _soloWinRate = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        // "idA|idB" (sorted) -> pairwise synergy score bonus
        private readonly Dictionary<string, float> _pairBonus = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

        public int CardCount => _soloWinRate.Count;
        public int RelationCount => _pairBonus.Count;

        public static CardSynergyDb LoadFromJson(string json, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Empty card-synergies.json.";
                return null;
            }

            try
            {
                var root = MiniJson.ParseObject(json);
                if (root == null)
                {
                    error = "Invalid card-synergies.json root.";
                    return null;
                }

                var db = new CardSynergyDb();

                if (root.TryGetValue("cards", out var cardsObj) && cardsObj is List<object> cardsList)
                {
                    foreach (object item in cardsList)
                    {
                        if (!(item is Dictionary<string, object> card)) continue;
                        string id = MiniJson.GetString(card, "id", "");
                        string name = MiniJson.GetString(card, "name", "");
                        string goName = MiniJson.GetString(card, "gameObjectName", "");
                        if (string.IsNullOrEmpty(id)) continue;

                        db.RegisterAlias(id, id);
                        if (!string.IsNullOrEmpty(name)) db.RegisterAlias(name, id);
                        if (!string.IsNullOrEmpty(goName)) db.RegisterAlias(goName, id);

                        float wr = 0.50f;
                        if (card.TryGetValue("sim", out var simObj) && simObj is Dictionary<string, object> sim)
                        {
                            wr = (float)MiniJson.GetDouble(sim, "winRate", 0.50);
                        }
                        db._soloWinRate[id] = wr;
                    }
                }

                if (root.TryGetValue("relations", out var relsObj) && relsObj is List<object> relsList)
                {
                    foreach (object item in relsList)
                    {
                        if (!(item is Dictionary<string, object> rel)) continue;
                        string src = MiniJson.GetString(rel, "source", "");
                        string tgt = MiniJson.GetString(rel, "target", "");
                        if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(tgt)) continue;

                        string relType = MiniJson.GetString(rel, "type", "neutral").ToLowerInvariant();
                        int strength = MiniJson.GetInt(rel, "strength", 1);

                        float bonus = 0f;
                        if (rel.TryGetValue("sim", out var simObj) && simObj is Dictionary<string, object> sim &&
                            sim.ContainsKey("synergyLogit"))
                        {
                            // Scale synergyLogit (~ -1.0 .. +1.5) into a clean draft bonus
                            bonus = (float)MiniJson.GetDouble(sim, "synergyLogit", 0.0) * 0.22f;
                        }
                        else if (relType.Contains("anti"))
                        {
                            bonus = -0.08f * strength;
                        }
                        else if (relType.Contains("synergy"))
                        {
                            bonus = 0.08f * strength;
                        }

                        string pairKey = MakePairKey(src, tgt);
                        if (!db._pairBonus.TryGetValue(pairKey, out float existing) || Math.Abs(bonus) > Math.Abs(existing))
                        {
                            db._pairBonus[pairKey] = bonus;
                        }
                    }
                }

                return db;
            }
            catch (Exception ex)
            {
                error = $"Failed to parse card-synergies.json: {ex.Message}";
                return null;
            }
        }

        private void RegisterAlias(string raw, string canonicalId)
        {
            string norm = NormalizeKey(raw);
            if (!string.IsNullOrEmpty(norm))
                _aliasToId[norm] = canonicalId;
        }

        public string ResolveCardId(CardInfo card)
        {
            if (card == null) return null;
            string[] candidates = { card.CardName, card.name };
            for (int i = 0; i < candidates.Length; i++)
            {
                string norm = NormalizeKey(candidates[i]);
                if (!string.IsNullOrEmpty(norm) && _aliasToId.TryGetValue(norm, out string id))
                    return id;
            }
            return null;
        }

        public float ScoreCandidate(CardInfo candidate, List<CardInfo> currentCards)
        {
            string candId = ResolveCardId(candidate);
            float score = 0.50f;
            if (candId != null && _soloWinRate.TryGetValue(candId, out float wr))
            {
                score = wr;
            }

            if (candId != null && currentCards != null)
            {
                for (int i = 0; i < currentCards.Count; i++)
                {
                    string ownedId = ResolveCardId(currentCards[i]);
                    if (ownedId == null) continue;
                    string key = MakePairKey(candId, ownedId);
                    if (_pairBonus.TryGetValue(key, out float bonus))
                    {
                        score += bonus;
                    }
                }
            }

            return score;
        }

        private static string MakePairKey(string a, string b)
        {
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase) <= 0
                ? a + "|" + b
                : b + "|" + a;
        }

        private static string NormalizeKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Replace("(Clone)", "").Trim();
            var chars = new char[s.Length];
            int n = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsLetterOrDigit(c))
                    chars[n++] = char.ToLowerInvariant(c);
            }
            return new string(chars, 0, n);
        }
    }

    /// <summary>
    /// Automates Player 2's card selection during the ROUNDS pick phase in Local 1v1:
    /// sweeps left-to-right via real navigation inputs so every card is flipped/revealed,
    /// compares contenders with natural timing, and confirms the pick.
    /// </summary>
    internal sealed class BotCardDrafter
    {
        private enum ScanStyle
        {
            QuickSweep,      // Fast key-spamming reveal left-to-right, pause to read, then pick/compare
            MeasuredScan,    // Steady card-by-card left-to-right scan & reveal, then pick/compare
            HesitationSweep  // Left-to-right reveal that pauses briefly on top1/top2 mid-sweep before finishing
        }

        private static readonly FieldInfo FiSpawnedCards =
            typeof(CardChoice).GetField("spawnedCards", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FiCurrentlySelectedCard =
            typeof(CardChoice).GetField("currentlySelectedCard", BindingFlags.Instance | BindingFlags.NonPublic);

        private struct HoverStep
        {
            public int Index;
            public float Dwell;
        }

        private readonly System.Random _rng = new System.Random();
        private readonly List<HoverStep> _plan = new List<HoverStep>(16);

        private bool _waitingToPick;
        private int _lastSpawnCount;
        private float _stableTimer;
        private int _stepCursor;
        private float _stepElapsed;
        private int _chosenIndex = -1;
        private ScanStyle _scanStyle;

        // Real input pulse state consumed by CardChoice.Update Harmony patch
        private Player _activeBot;
        private int _pendingDir;
        private bool _pendingConfirm;
        private bool _confirmSent;
        private float _confirmWaitElapsed;
        private float _pulseCooldown;

        public string LastDraftNote { get; private set; } = "—";

        public void Reset()
        {
            _waitingToPick = false;
            _lastSpawnCount = 0;
            _stableTimer = 0f;
            _plan.Clear();
            _stepCursor = 0;
            _stepElapsed = 0f;
            _chosenIndex = -1;
            _activeBot = null;
            _pendingDir = 0;
            _pendingConfirm = false;
            _confirmSent = false;
            _confirmWaitElapsed = 0f;
            _pulseCooldown = 0f;
        }

        public bool TryConsumePendingInput(out int dir, out bool confirm, out Player bot)
        {
            dir = _pendingDir;
            confirm = _pendingConfirm;
            bot = _activeBot;
            _pendingDir = 0;
            _pendingConfirm = false;
            return bot != null && (dir != 0 || confirm);
        }

        private float RandRange(float min, float max)
        {
            return min + (float)_rng.NextDouble() * (max - min);
        }

        private static int GetSelectedIndex(CardChoice cc, int count)
        {
            if (FiCurrentlySelectedCard != null && FiCurrentlySelectedCard.GetValue(cc) is int idx)
                return Mathf.Clamp(idx, 0, Math.Max(0, count - 1));
            return 0;
        }

        private static bool IsCardSelectedVisual(GameObject cardObj)
        {
            if (cardObj == null) return true;
            CardVisuals visuals = cardObj.GetComponentInChildren<CardVisuals>();
            return visuals == null || visuals.isSelected;
        }

        private void AddAdjacentPath(int fromIdx, int toIdx, int top1, int top2, bool fast, float finalDwell = -1f)
        {
            if (fromIdx == toIdx)
            {
                if (finalDwell > 0f)
                    _plan.Add(new HoverStep { Index = toIdx, Dwell = finalDwell });
                return;
            }

            int dir = toIdx > fromIdx ? 1 : -1;
            int cur = fromIdx;
            while (cur != toIdx)
            {
                cur += dir;
                bool isFinal = cur == toIdx;
                bool interesting = cur == top1 || cur == top2;
                float dwell;
                if (isFinal && finalDwell > 0f)
                    dwell = finalDwell;
                else if (isFinal)
                    dwell = interesting ? RandRange(0.30f, 0.46f) : RandRange(0.24f, 0.34f);
                else if (interesting)
                    dwell = fast ? RandRange(0.23f, 0.29f) : RandRange(0.26f, 0.40f);
                else
                    dwell = fast ? RandRange(0.22f, 0.26f) : RandRange(0.23f, 0.30f);

                _plan.Add(new HoverStep { Index = cur, Dwell = dwell });
            }
        }

        private ScanStyle PickScanStyle(int count)
        {
            double r = _rng.NextDouble();
            if (r < 0.30) return ScanStyle.QuickSweep;
            if (r < 0.70 || count < 3) return ScanStyle.MeasuredScan;
            return ScanStyle.HesitationSweep;
        }

        private void BuildHumanHoverPlan(int startIdx, int count, int top1, int top2, float scoreGap, ScanStyle style)
        {
            _plan.Clear();
            if (count <= 1)
            {
                _plan.Add(new HoverStep { Index = 0, Dwell = RandRange(0.35f, 0.55f) });
                return;
            }

            // If CardChoice didn't start at slot 0, walk left to 0 first so the reveal sweep is always left-to-right.
            int cur = Mathf.Clamp(startIdx, 0, count - 1);
            int sweepStart = 0;
            if (cur != 0)
            {
                AddAdjacentPath(cur, 0, top1, top2, fast: true);
                cur = 0;
                sweepStart = 1;
            }

            // Phase 1: Left-to-right scan & reveal across every card 0..count-1.
            bool hesitated = false;
            for (int idx = sweepStart; idx < count; idx++)
            {
                bool isLast = idx == count - 1;
                bool isContender = idx == top1 || (top2 >= 0 && idx == top2);
                float dwell;

                switch (style)
                {
                    case ScanStyle.QuickSweep:
                        if (isLast)
                        {
                            // Pause at the right edge after sweeping to read the revealed hand
                            dwell = RandRange(0.40f, 0.65f);
                        }
                        else
                        {
                            // Stay just above CardChoice's 0.20s counter gate so every card flips cleanly
                            dwell = RandRange(0.22f, 0.28f);
                        }
                        break;

                    case ScanStyle.HesitationSweep:
                        if (!isLast && isContender && !hesitated)
                        {
                            hesitated = true;
                            dwell = RandRange(0.40f, 0.65f);
                        }
                        else if (!isLast && isContender)
                        {
                            dwell = RandRange(0.26f, 0.40f);
                        }
                        else
                        {
                            dwell = RandRange(0.22f, 0.32f);
                        }
                        break;

                    default: // MeasuredScan
                        if (isContender)
                            dwell = RandRange(0.30f, 0.46f);
                        else
                            dwell = RandRange(0.24f, 0.36f);
                        break;
                }

                _plan.Add(new HoverStep { Index = idx, Dwell = dwell });
                cur = idx;
            }

            // Phase 2: Post-reveal comparison and return to top1 (no duplicate confirm dwell).
            bool slamDunk = scoreGap > 0.14f;
            bool closeCall = top2 >= 0 && top2 != top1 && scoreGap <= 0.08f;

            if (slamDunk)
            {
                if (cur == top1)
                {
                    // Already sitting on top1 at count-1; extend that final settle slightly instead of duplicating a step
                    var last = _plan[_plan.Count - 1];
                    last.Dwell = Math.Max(last.Dwell, RandRange(0.30f, 0.48f));
                    _plan[_plan.Count - 1] = last;
                }
                else
                {
                    AddAdjacentPath(cur, top1, top1, top2, fast: true, finalDwell: RandRange(0.26f, 0.42f));
                }
            }
            else if (closeCall)
            {
                // Compare top2 and top1 with deliberate read pauses, then settle on top1
                int firstTarget = Math.Abs(top2 - cur) <= Math.Abs(top1 - cur) ? top2 : top1;
                int secondTarget = firstTarget == top1 ? top2 : top1;

                if (cur != firstTarget)
                {
                    AddAdjacentPath(cur, firstTarget, top1, top2, fast: false, finalDwell: RandRange(0.45f, 0.80f));
                    cur = firstTarget;
                }
                else
                {
                    var last = _plan[_plan.Count - 1];
                    last.Dwell = Math.Max(last.Dwell, RandRange(0.45f, 0.75f));
                    _plan[_plan.Count - 1] = last;
                }

                AddAdjacentPath(cur, secondTarget, top1, top2, fast: false, finalDwell: RandRange(0.45f, 0.85f));
                cur = secondTarget;

                if (cur != top1)
                {
                    AddAdjacentPath(cur, top1, top1, top2, fast: true, finalDwell: RandRange(0.35f, 0.55f));
                }
            }
            else
            {
                // Normal spread: optional glance at runner-up if not too far, then settle on top1
                if (top2 >= 0 && top2 != top1 && top2 != cur && _rng.NextDouble() < 0.45)
                {
                    AddAdjacentPath(cur, top2, top1, top2, fast: false, finalDwell: RandRange(0.30f, 0.48f));
                    cur = top2;
                }

                if (cur == top1)
                {
                    var last = _plan[_plan.Count - 1];
                    last.Dwell = Math.Max(last.Dwell, RandRange(0.32f, 0.50f));
                    _plan[_plan.Count - 1] = last;
                }
                else
                {
                    AddAdjacentPath(cur, top1, top1, top2, fast: false, finalDwell: RandRange(0.30f, 0.48f));
                }
            }
        }

        public void Update(Player bot, DraftMode mode, CardSynergyDb synergyDb, float dt, BotStyle style = BotStyle.TacticalDuelist)
        {
            if (Time.timeScale <= 0.001f || dt <= 0.0001f)
                return;

            CardChoice cc = CardChoice.instance;
            if (cc == null || bot == null || !cc.IsPicking || cc.pickrID != bot.PlayerID)
            {
                Reset();
                return;
            }

            _activeBot = bot;

            var spawned = FiSpawnedCards?.GetValue(cc) as List<GameObject>;
            if (spawned == null || spawned.Count == 0)
            {
                _lastSpawnCount = 0;
                _stableTimer = 0f;
                return;
            }

            // Wait until all draft cards finish their stagger spawn before evaluating
            if (!_waitingToPick)
            {
                if (spawned.Count != _lastSpawnCount)
                {
                    _lastSpawnCount = spawned.Count;
                    _stableTimer = 0f;
                    return;
                }
                _stableTimer += dt;
                bool ready = spawned.Count >= 5 ? _stableTimer >= 0.25f : _stableTimer >= 0.65f;
                if (!ready)
                    return;

                _waitingToPick = true;
                _stepCursor = 0;
                _stepElapsed = 0f;
                _confirmSent = false;
                _confirmWaitElapsed = 0f;
                _pulseCooldown = 0f;
                _scanStyle = PickScanStyle(spawned.Count);

                int startIdx = GetSelectedIndex(cc, spawned.Count);
                _chosenIndex = ChooseCardIndex(spawned, bot, mode, synergyDb, style, out int runnerUpIdx, out float scoreGap);
                BuildHumanHoverPlan(startIdx, spawned.Count, _chosenIndex, runnerUpIdx, scoreGap, _scanStyle);
                return;
            }

            if (_pulseCooldown > 0f)
                _pulseCooldown = Math.Max(0f, _pulseCooldown - dt);

            if (_stepCursor < _plan.Count)
            {
                int targetIdx = Mathf.Clamp(_plan[_stepCursor].Index, 0, spawned.Count - 1);
                int actualIdx = GetSelectedIndex(cc, spawned.Count);

                if (actualIdx != targetIdx)
                {
                    if (_pulseCooldown <= 0f)
                    {
                        _pendingDir = targetIdx > actualIdx ? 1 : -1;
                        _pulseCooldown = 0.045f;
                    }
                    return;
                }

                _stepElapsed += dt;
                float requiredDwell = _plan[_stepCursor].Dwell;
                bool visualReady = IsCardSelectedVisual(spawned[targetIdx]) || _stepElapsed >= requiredDwell + 0.35f;
                if (_stepElapsed >= requiredDwell && visualReady)
                {
                    _stepElapsed = 0f;
                    _stepCursor++;
                }
                return;
            }

            // Plan finished: confirm via real Fire/Jump key pulse, with cc.Pick fallback if needed
            if (!_confirmSent)
            {
                int actualIdx = GetSelectedIndex(cc, spawned.Count);
                if (actualIdx != _chosenIndex)
                {
                    if (_pulseCooldown <= 0f)
                    {
                        _pendingDir = _chosenIndex > actualIdx ? 1 : -1;
                        _pulseCooldown = 0.045f;
                    }
                    return;
                }

                _pendingConfirm = true;
                _confirmSent = true;
                _confirmWaitElapsed = 0f;
                return;
            }

            _confirmWaitElapsed += dt;
            if (_confirmWaitElapsed >= 0.40f && cc.IsPicking)
            {
                if (_chosenIndex >= 0 && _chosenIndex < spawned.Count && spawned[_chosenIndex] != null)
                {
                    GameObject cardObj = spawned[_chosenIndex];
                    CardInfo info = cardObj.GetComponent<CardInfo>();
                    string cardName = info != null ? (info.CardName ?? cardObj.name) : cardObj.name;
                    Plugin.Log?.LogInfo($"[Draft] Bot picking '{cardName}' (index {_chosenIndex}/{spawned.Count}, style={_scanStyle}, steps={_plan.Count}, mode={mode})");
                    cc.Pick(cardObj, true);
                }
                Reset();
            }
        }

        private int ChooseCardIndex(
            List<GameObject> spawned,
            Player bot,
            DraftMode mode,
            CardSynergyDb synergyDb,
            BotStyle style,
            out int runnerUpIdx,
            out float scoreGap)
        {
            runnerUpIdx = spawned.Count > 1 ? 1 : 0;
            scoreGap = 0.05f;

            if (mode == DraftMode.Random || synergyDb == null || synergyDb.CardCount == 0)
            {
                int idx = _rng.Next(0, spawned.Count);
                runnerUpIdx = spawned.Count > 1 ? (idx + 1) % spawned.Count : idx;
                CardInfo ci = spawned[idx] != null ? spawned[idx].GetComponent<CardInfo>() : null;
                LastDraftNote = $"Random: {(ci != null ? ci.CardName : "#" + idx)}";
                return idx;
            }

            List<CardInfo> owned = bot.data != null ? bot.data.currentCards : null;
            int bestIdx = 0;
            int secondIdx = spawned.Count > 1 ? 1 : 0;
            float bestScore = float.NegativeInfinity;
            float secondScore = float.NegativeInfinity;
            string bestName = "?";

            for (int i = 0; i < spawned.Count; i++)
            {
                GameObject go = spawned[i];
                if (go == null) continue;
                CardInfo ci = go.GetComponent<CardInfo>();
                if (ci == null) continue;

                float noise = ((float)_rng.NextDouble() - 0.5f) * 0.03f;
                float styleBias = ScoreStyleAffinity(ci, style);
                float score = synergyDb.ScoreCandidate(ci, owned) + styleBias + noise;
                if (score > bestScore)
                {
                    secondScore = bestScore;
                    secondIdx = bestIdx;
                    bestScore = score;
                    bestIdx = i;
                    bestName = ci.CardName ?? go.name;
                }
                else if (score > secondScore)
                {
                    secondScore = score;
                    secondIdx = i;
                }
            }

            runnerUpIdx = secondIdx;
            scoreGap = secondScore > float.NegativeInfinity ? Math.Max(0f, bestScore - secondScore) : 0.20f;
            LastDraftNote = $"Synergy: {bestName} ({bestScore:0.00})";
            return bestIdx;
        }

        private static float ScoreStyleAffinity(CardInfo card, BotStyle style)
        {
            if (card == null || string.IsNullOrEmpty(card.CardName))
                return 0f;

            string n = card.CardName;
            if (style == BotStyle.MobilityStriker)
            {
                if (ContainsAny(n, "Thruster", "Mayhem", "Buckshot", "Chase", "Refresh", "Overpower", "Saw", "Scavenger", "Taste"))
                    return 0.032f;
                return 0f;
            }

            if (ContainsAny(n, "Bouncy", "Ricochet", "Target Bounce", "Fastball", "Steady", "Empower", "Shields Up", "Defender", "Wind Up"))
                return 0.032f;
            return 0f;
        }

        private static bool ContainsAny(string text, params string[] needles)
        {
            for (int i = 0; i < needles.Length; i++)
            {
                if (text.IndexOf(needles[i], StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }
    }
}
