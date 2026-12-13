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

        private readonly System.Random _rng = new System.Random();

        private bool _waitingToPick;
        private int _lastSpawnCount;
        private float _stableTimer;
        private float _pickTimer;
        private float _pickDelay;
        private float _scanTimer;
        private int _scanIdx;
        private int _chosenIndex = -1;
        private bool _highlighted;

        public string LastDraftNote { get; private set; } = "—";

        public void Reset()
        {
            _waitingToPick = false;
            _lastSpawnCount = 0;
            _stableTimer = 0f;
            _pickTimer = 0f;
            _scanTimer = 0f;
            _scanIdx = 0;
            _chosenIndex = -1;
            _highlighted = false;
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

            // ROUNDS spawns the 5 draft cards one by one (~0.1s stagger).
            // Wait until all 5 cards are spawned (or count stays stable for 0.55s) before scoring!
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
                _pickTimer = 0f;
                _scanTimer = 0f;
                _scanIdx = 0;
                _pickDelay = 1.25f + (float)_rng.NextDouble() * 0.55f; // 1.25 - 1.80s human reading time
                _highlighted = false;
                _chosenIndex = ChooseCardIndex(spawned, bot, mode, synergyDb);
                return;
            }

            _pickTimer += dt;
            _scanTimer += dt;

            // Visually browse across cards while "reading" before settling on _chosenIndex
            if (!_highlighted && _pickTimer < _pickDelay - 0.40f && _scanTimer >= 0.24f && spawned.Count > 1)
            {
                _scanTimer = 0f;
                _scanIdx = (_scanIdx + 1) % spawned.Count;
                try { FiCurrentlySelectedCard?.SetValue(cc, _scanIdx); } catch { }
            }

            // Land on chosen card ~0.40s before confirming so the player sees the bot hover it
            if (!_highlighted && _pickTimer >= _pickDelay - 0.40f && _chosenIndex >= 0 && _chosenIndex < spawned.Count)
            {
                _highlighted = true;
                try { FiCurrentlySelectedCard?.SetValue(cc, _chosenIndex); } catch { }
            }

            if (_pickTimer >= _pickDelay)
            {
                if (_chosenIndex >= 0 && _chosenIndex < spawned.Count && spawned[_chosenIndex] != null)
                {
                    GameObject cardObj = spawned[_chosenIndex];
                    CardInfo info = cardObj.GetComponent<CardInfo>();
                    string cardName = info != null ? (info.CardName ?? cardObj.name) : cardObj.name;
                    Plugin.Log?.LogInfo($"[Draft] Bot picking '{cardName}' (index {_chosenIndex}/{spawned.Count}, mode={mode})");
                    cc.Pick(cardObj, true);
                }
                Reset();
            }
        }

        private int ChooseCardIndex(List<GameObject> spawned, Player bot, DraftMode mode, CardSynergyDb synergyDb)
        {
            if (mode == DraftMode.Random || synergyDb == null || synergyDb.CardCount == 0)
            {
                int idx = _rng.Next(0, spawned.Count);
                CardInfo ci = spawned[idx] != null ? spawned[idx].GetComponent<CardInfo>() : null;
                LastDraftNote = $"Random: {(ci != null ? ci.CardName : "#" + idx)}";
                return idx;
            }

            List<CardInfo> owned = bot.data != null ? bot.data.currentCards : null;
            int bestIdx = 0;
            float bestScore = float.NegativeInfinity;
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
                    bestScore = score;
                    bestIdx = i;
                    bestName = ci.CardName ?? go.name;
                }
            }

            LastDraftNote = $"Synergy: {bestName} ({bestScore:0.00})";
            return bestIdx;
        }
    }
}
