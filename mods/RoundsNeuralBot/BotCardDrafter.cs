using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace RoundsNeuralBot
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
    /// pauses 1.2–1.8s like a human reading cards, highlights the chosen card, and picks it.
    /// </summary>
    internal sealed class BotCardDrafter
    {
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
        private readonly List<HoverStep> _plan = new List<HoverStep>(12);

        private bool _waitingToPick;
        private int _lastSpawnCount;
        private float _stableTimer;
        private int _stepCursor;
        private float _stepElapsed;
        private int _chosenIndex = -1;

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
        }

        private float RandRange(float min, float max)
        {
            return min + (float)_rng.NextDouble() * (max - min);
        }

        private void AddAdjacentPath(int fromIdx, int toIdx, int top1, int top2, bool fast)
        {
            if (fromIdx == toIdx) return;
            int dir = toIdx > fromIdx ? 1 : -1;
            int cur = fromIdx;
            while (cur != toIdx)
            {
                cur += dir;
                bool isFinal = cur == toIdx;
                bool interesting = cur == top1 || cur == top2;
                float dwell;
                if (isFinal)
                    dwell = interesting ? RandRange(0.30f, 0.44f) : RandRange(0.20f, 0.30f);
                else if (interesting)
                    dwell = fast ? RandRange(0.20f, 0.30f) : RandRange(0.28f, 0.42f);
                else
                    dwell = fast ? RandRange(0.11f, 0.17f) : RandRange(0.14f, 0.22f);

                _plan.Add(new HoverStep { Index = cur, Dwell = dwell });
            }
        }

        private void BuildHumanHoverPlan(int count, int top1, int top2, float scoreGap)
        {
            _plan.Clear();
            if (count <= 1)
            {
                _plan.Add(new HoverStep { Index = 0, Dwell = RandRange(0.35f, 0.55f) });
                return;
            }

            // Natural starting gaze: weighted toward left/center (0, 1, 2), occasionally right (count-1)
            int startIdx;
            double r = _rng.NextDouble();
            if (r < 0.35) startIdx = 0;
            else if (r < 0.65) startIdx = Math.Min(1, count - 1);
            else if (r < 0.88) startIdx = Math.Min(2, count - 1);
            else startIdx = count - 1;

            bool slamDunk = scoreGap > 0.14f;
            bool closeCall = top2 >= 0 && top2 != top1 && scoreGap <= 0.08f;

            // Initial glance on start card
            float firstDwell = (startIdx == top1 || startIdx == top2)
                ? RandRange(0.26f, 0.40f)
                : RandRange(0.16f, 0.26f);
            _plan.Add(new HoverStep { Index = startIdx, Dwell = firstDwell });
            int cur = startIdx;

            if (slamDunk)
            {
                // Snap-pick obvious winners quickly (~1.3-1.7s total)
                AddAdjacentPath(cur, top1, top1, top2, fast: true);
                cur = top1;
                // Optional brief peek at neighbor before locking in (30% chance)
                if (_rng.NextDouble() < 0.30 && count > 2)
                {
                    int peek = (top1 + 1 < count) ? top1 + 1 : top1 - 1;
                    _plan.Add(new HoverStep { Index = peek, Dwell = RandRange(0.14f, 0.21f) });
                    _plan.Add(new HoverStep { Index = top1, Dwell = RandRange(0.22f, 0.34f) });
                }
            }
            else if (closeCall)
            {
                // Close call: inspect both top candidates with a human double-take (~2.1-2.8s)
                int firstTarget = Math.Abs(top2 - cur) < Math.Abs(top1 - cur) ? top2 : top1;
                int secondTarget = firstTarget == top1 ? top2 : top1;

                AddAdjacentPath(cur, firstTarget, top1, top2, fast: false);
                cur = firstTarget;
                AddAdjacentPath(cur, secondTarget, top1, top2, fast: false);
                cur = secondTarget;

                if (cur != top1)
                {
                    // Return to top1 after comparing with top2
                    AddAdjacentPath(cur, top1, top1, top2, fast: true);
                    cur = top1;
                }
                else if (_rng.NextDouble() < 0.40)
                {
                    // Quick second glance back at top2, then back to top1
                    AddAdjacentPath(cur, top2, top1, top2, fast: true);
                    AddAdjacentPath(top2, top1, top1, top2, fast: true);
                    cur = top1;
                }
            }
            else
            {
                // Normal spread: skim toward the runner-up or far side, then settle on top1 (~1.8-2.3s)
                int midTarget = (top2 >= 0 && top2 != top1) ? top2 : (cur <= count / 2 ? count - 1 : 0);
                if (midTarget != cur && _rng.NextDouble() < 0.70)
                {
                    AddAdjacentPath(cur, midTarget, top1, top2, fast: false);
                    cur = midTarget;
                }
                AddAdjacentPath(cur, top1, top1, top2, fast: false);
                cur = top1;
            }

            // Final natural confirm pause on chosen card
            _plan.Add(new HoverStep { Index = top1, Dwell = RandRange(0.25f, 0.42f) });

            // Cap total time at ~2.85s so drafting always feels snappy
            float total = 0f;
            for (int i = 0; i < _plan.Count; i++) total += _plan[i].Dwell;
            if (total > 2.85f)
            {
                float scale = 2.85f / total;
                for (int i = 0; i < _plan.Count; i++)
                {
                    var s = _plan[i];
                    s.Dwell = Math.Max(0.10f, s.Dwell * scale);
                    _plan[i] = s;
                }
            }
        }

        public void Update(Player bot, DraftMode mode, CardSynergyDb synergyDb, float dt)
        {
            CardChoice cc = CardChoice.instance;
            if (cc == null || bot == null || !cc.IsPicking || cc.pickrID != bot.PlayerID)
            {
                Reset();
                return;
            }

            var spawned = FiSpawnedCards?.GetValue(cc) as List<GameObject>;
            if (spawned == null || spawned.Count == 0)
            {
                _lastSpawnCount = 0;
                _stableTimer = 0f;
                return;
            }

            // Wait until all 5 draft cards finish their stagger spawn before evaluating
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
                _chosenIndex = ChooseCardIndex(spawned, bot, mode, synergyDb, out int runnerUpIdx, out float scoreGap);
                BuildHumanHoverPlan(spawned.Count, _chosenIndex, runnerUpIdx, scoreGap);

                if (_plan.Count > 0)
                {
                    try { FiCurrentlySelectedCard?.SetValue(cc, _plan[0].Index); } catch { }
                }
                return;
            }

            _stepElapsed += dt;
            if (_stepCursor < _plan.Count && _stepElapsed >= _plan[_stepCursor].Dwell)
            {
                _stepElapsed -= _plan[_stepCursor].Dwell;
                _stepCursor++;
                if (_stepCursor < _plan.Count)
                {
                    int nextIdx = Mathf.Clamp(_plan[_stepCursor].Index, 0, spawned.Count - 1);
                    try { FiCurrentlySelectedCard?.SetValue(cc, nextIdx); } catch { }
                }
            }

            if (_stepCursor >= _plan.Count)
            {
                if (_chosenIndex >= 0 && _chosenIndex < spawned.Count && spawned[_chosenIndex] != null)
                {
                    GameObject cardObj = spawned[_chosenIndex];
                    CardInfo info = cardObj.GetComponent<CardInfo>();
                    string cardName = info != null ? (info.CardName ?? cardObj.name) : cardObj.name;
                    Plugin.Log?.LogInfo($"[Draft] Bot picking '{cardName}' (index {_chosenIndex}/{spawned.Count}, hops={_plan.Count}, mode={mode})");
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
                float score = synergyDb.ScoreCandidate(ci, owned) + noise;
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
    }
}
