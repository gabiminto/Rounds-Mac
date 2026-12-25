using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using InControl;
using Photon.Pun;
using UnityEngine;

namespace RoundsScriptedBot
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInIncompatibility("com.rounds.neuralbot")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.rounds.scriptedbot";
        public const string PluginName = "ROUNDS Scripted Bot (1v1)";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        internal static ConfigEntry<bool> BotEnabled;
        internal static ConfigEntry<string> DifficultyConfig;
        internal static ConfigEntry<string> ArchetypeConfig;
        internal static ConfigEntry<string> DraftModeConfig;

        internal ScriptedBotBrain Brain { get; private set; }
        internal BotCardDrafter Drafter { get; private set; }
        internal CardSynergyDb ActiveSynergies { get; private set; }
        internal string SynergyStatus { get; private set; } = "not loaded";

        private Harmony _harmony;
        private bool _menuVisible;
        private Rect _windowRect = new Rect(24f, 24f, 410f, 360f);

        private GUIStyle _boxStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _badgeStyle;
        private GUIStyle _pillStyle;
        private Texture2D _bgTex;
        private Texture2D _badgeTex;
        private Texture2D _pillTex;

        private void Awake()
        {
            if (Chainloader.PluginInfos.ContainsKey("com.rounds.neuralbot"))
            {
                Logger.LogWarning($"{PluginName} disabled because conflicting mod com.rounds.neuralbot is loaded.");
                enabled = false;
                return;
            }

            Instance = this;
            Log = Logger;

            gameObject.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);

            BotEnabled = Config.Bind(
                "Bot",
                "Enabled",
                true,
                "Enable the human-like card-aware Scripted Bot as Player 2 in Local 1v1 matches.");

            DifficultyConfig = Config.Bind(
                "Bot",
                "Difficulty",
                "T2Skilled",
                new ConfigDescription(
                    "Cheat-free human difficulty tier: T0Novice, T1Casual, T2Skilled, or T3Ace.",
                    new AcceptableValueList<string>("T0Novice", "T1Casual", "T2Skilled", "T3Ace")));

            ArchetypeConfig = Config.Bind(
                "Bot",
                "Archetype",
                "Auto",
                new ConfigDescription(
                    "Behavioral FSM archetype: Auto (rotate per match), Rusher, CoverPeeker, AerialKiter, BaitPunisher, or CautiousReloader.",
                    new AcceptableValueList<string>("Auto", "Rusher", "CoverPeeker", "AerialKiter", "BaitPunisher", "CautiousReloader")));

            DraftModeConfig = Config.Bind(
                "Bot",
                "DraftMode",
                "SmartSynergy",
                new ConfigDescription(
                    "Card drafting strategy during Local 1v1 pick phase: SmartSynergy or Random.",
                    new AcceptableValueList<string>("SmartSynergy", "Random")));

            Brain = new ScriptedBotBrain();
            Brain.SelectArchetypeForMatch(GetForcedArchetype());
            Drafter = new BotCardDrafter();
            LoadSynergiesLocal();

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(ScriptedBotPatches));

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. Press ~ or F8 (or click the bottom-left pill) to open Scripted Bot menu.");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        private void LoadSynergiesLocal()
        {
            string[] candidates =
            {
                Path.Combine(Paths.ConfigPath, "RoundsScriptedBot", "card-synergies.json"),
                Path.Combine(Paths.ConfigPath, "RoundsNeuralBot", "card-synergies.json")
            };
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    string json = File.ReadAllText(path);
                    CardSynergyDb db = CardSynergyDb.LoadFromJson(json, out string err);
                    if (db != null)
                    {
                        ActiveSynergies = db;
                        SynergyStatus = $"{db.CardCount} cards / {db.RelationCount} pairs";
                        return;
                    }
                    SynergyStatus = err ?? "parse error";
                }
                catch (Exception ex)
                {
                    SynergyStatus = ex.Message;
                }
            }
            SynergyStatus = "default (no synergies file)";
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F8) || Input.GetKeyDown(KeyCode.BackQuote))
            {
                _menuVisible = !_menuVisible;
            }

            if (!BotEnabled.Value || !IsLocalOneVsOne())
            {
                Drafter.Reset();
                return;
            }

            if (Time.timeScale <= 0.001f || Time.deltaTime <= 0.0001f)
                return;

            if (TryGetLocalBotAndOpponent(out Player bot, out _))
            {
                Drafter.Update(bot, GetDraftMode(), ActiveSynergies, Time.deltaTime);
            }
        }

        internal static bool IsLocalOneVsOne()
        {
            if (PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode)
                return false;

            PlayerManager pm = PlayerManager.instance;
            if (pm == null || pm.players == null || pm.players.Count != 2)
                return false;

            return true;
        }

        internal static bool TryGetLocalBotAndOpponent(out Player bot, out Player opp)
        {
            bot = null;
            opp = null;
            PlayerManager pm = PlayerManager.instance;
            if (pm == null || pm.players == null || pm.players.Count != 2)
                return false;

            Player p0 = pm.players[0];
            Player p1 = pm.players[1];
            if (p0 == null || p1 == null) return false;

            if (p1.PlayerID == 1)
            {
                opp = p0;
                bot = p1;
            }
            else if (p0.PlayerID == 1)
            {
                bot = p0;
                opp = p1;
            }
            else
            {
                opp = p0;
                bot = p1;
            }
            return true;
        }

        internal BotDifficulty GetDifficulty()
        {
            switch (DifficultyConfig.Value)
            {
                case "T0Novice": return BotDifficulty.T0Novice;
                case "T1Casual": return BotDifficulty.T1Casual;
                case "T3Ace": return BotDifficulty.T3Ace;
                default: return BotDifficulty.T2Skilled;
            }
        }

        internal BotArchetype? GetForcedArchetype()
        {
            switch (ArchetypeConfig.Value)
            {
                case "Rusher": return BotArchetype.Rusher;
                case "CoverPeeker": return BotArchetype.CoverPeeker;
                case "AerialKiter": return BotArchetype.AerialKiter;
                case "BaitPunisher": return BotArchetype.BaitPunisher;
                case "CautiousReloader": return BotArchetype.CautiousReloader;
                default: return null;
            }
        }

        internal DraftMode GetDraftMode()
        {
            return string.Equals(DraftModeConfig.Value, "Random", StringComparison.OrdinalIgnoreCase)
                ? DraftMode.Random
                : DraftMode.SmartSynergy;
        }

        private void EnsureStyles()
        {
            if (_bgTex == null)
            {
                _bgTex = MakeSolidTex(new Color(0.08f, 0.09f, 0.11f, 0.94f));
                _badgeTex = MakeSolidTex(new Color(0.14f, 0.16f, 0.20f, 0.96f));
                _pillTex = MakeSolidTex(new Color(0.10f, 0.11f, 0.14f, 0.86f));
            }
            if (_pillStyle == null)
            {
                _pillStyle = new GUIStyle(GUI.skin.button)
                {
                    fontSize = 12,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(10, 10, 4, 4)
                };
                _pillStyle.normal.background = _pillTex;
                _pillStyle.hover.background = _badgeTex;
                _pillStyle.active.background = _badgeTex;
                _pillStyle.normal.textColor = new Color(0.95f, 0.74f, 0.36f);
                _pillStyle.hover.textColor = new Color(1.0f, 0.86f, 0.52f);
            }
            if (_boxStyle == null)
            {
                _boxStyle = new GUIStyle(GUI.skin.window)
                {
                    padding = new RectOffset(14, 14, 24, 14)
                };
                _boxStyle.normal.background = _bgTex;
                _boxStyle.onNormal.background = _bgTex;
                _boxStyle.normal.textColor = new Color(0.93f, 0.91f, 0.86f);
            }
            if (_headerStyle == null)
            {
                _headerStyle = new GUIStyle(GUI.skin.label)
                {
                    fontStyle = FontStyle.Bold,
                    fontSize = 13
                };
                _headerStyle.normal.textColor = new Color(0.93f, 0.91f, 0.86f);
            }
            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label) { fontSize = 12 };
                _labelStyle.normal.textColor = new Color(0.86f, 0.85f, 0.82f);
            }
            if (_mutedStyle == null)
            {
                _mutedStyle = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true };
                _mutedStyle.normal.textColor = new Color(0.62f, 0.61f, 0.58f);
            }
            if (_badgeStyle == null)
            {
                _badgeStyle = new GUIStyle(GUI.skin.box)
                {
                    alignment = TextAnchor.MiddleLeft,
                    padding = new RectOffset(8, 8, 6, 6),
                    fontSize = 11,
                    wordWrap = true
                };
                _badgeStyle.normal.background = _badgeTex;
                _badgeStyle.normal.textColor = new Color(0.93f, 0.67f, 0.30f);
            }
        }

        private static Texture2D MakeSolidTex(Color c)
        {
            var tex = new Texture2D(1, 1);
            tex.SetPixel(0, 0, c);
            tex.Apply();
            return tex;
        }

        private static bool IsActiveCombat()
        {
            if (!IsLocalOneVsOne()) return false;
            if (GameManager.instance == null || !GameManager.instance.isPlaying) return false;
            if (GameManager.lockInput) return false;
            if (CardChoice.instance != null && CardChoice.instance.IsPicking) return false;
            return true;
        }

        private void OnGUI()
        {
            EnsureStyles();

            // Show an unobtrusive clickable selector pill whenever not in active combat so users can pick tier/archetype without hunting for Fn+F8.
            if (!_menuVisible && !IsActiveCombat())
            {
                string stateLabel = BotEnabled.Value
                    ? $"Bot: {DifficultyConfig.Value} · {ArchetypeConfig.Value}   [Click / ~]"
                    : "Bot: OFF   [Click / ~]";
                Rect pillRect = new Rect(14f, Screen.height - 38f, 290f, 26f);
                if (GUI.Button(pillRect, stateLabel, _pillStyle))
                {
                    _menuVisible = true;
                }
            }

            if (!_menuVisible) return;
            _windowRect = GUI.Window(948272, _windowRect, DrawMenuWindow, "ROUNDS Scripted Bot (1v1)  [~ / F8]");
        }

        private void DrawMenuWindow(int id)
        {
            GUILayout.BeginVertical();

            bool enabled = BotEnabled.Value;
            bool nextEnabled = GUILayout.Toggle(enabled, enabled ? "  Scripted Bot Active (Player 2 in Local 1v1)" : "  Scripted Bot Disabled", _headerStyle);
            if (nextEnabled != enabled)
            {
                BotEnabled.Value = nextEnabled;
                Config.Save();
            }

            GUILayout.Space(8);

            GUILayout.Label($"Difficulty Tier (Active Reaction: {Brain.EffectiveReactionMs}ms, Zero Cheats)", _labelStyle);
            GUILayout.BeginHorizontal();
            DrawTierButton("Novice\nT0", "T0Novice");
            DrawTierButton("Casual\nT1", "T1Casual");
            DrawTierButton("Skilled\nT2", "T2Skilled");
            DrawTierButton("Ace\nT3", "T3Ace");
            GUILayout.EndHorizontal();

            GUILayout.Space(8);

            GUILayout.Label("Behavioral Archetype", _labelStyle);
            GUILayout.BeginHorizontal();
            DrawArchButton("Auto", "Auto");
            DrawArchButton("Rusher", "Rusher");
            DrawArchButton("Peeker", "CoverPeeker");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            DrawArchButton("Aerial", "AerialKiter");
            DrawArchButton("Baiter", "BaitPunisher");
            DrawArchButton("Cautious", "CautiousReloader");
            GUILayout.EndHorizontal();

            GUILayout.Space(8);

            GUILayout.Label("Card Draft Mode", _labelStyle);
            GUILayout.BeginHorizontal();
            DrawDraftButton("Smart Synergy", "SmartSynergy");
            DrawDraftButton("Random", "Random");
            GUILayout.EndHorizontal();

            GUILayout.Space(8);

            string badge = $"Active: {Brain.ActiveArchetype}  |  FSM: {Brain.ActiveFsmState}\n" +
                           $"Card Tactics: {Brain.ActiveTacticsSummary}\n" +
                           $"Synergies: {SynergyStatus}  |  Last Draft: {Drafter.LastDraftNote}";
            GUILayout.Box(badge, _badgeStyle, GUILayout.ExpandWidth(true));

            GUILayout.Space(8);

            GUILayout.BeginHorizontal();
            GUILayout.Label("Local 1v1 only (conflicts with Neural Bot).", _mutedStyle);
            if (GUILayout.Button("Close", GUILayout.Width(72), GUILayout.Height(26)))
            {
                _menuVisible = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }

        private void DrawTierButton(string label, string key)
        {
            bool active = string.Equals(DifficultyConfig.Value, key, StringComparison.OrdinalIgnoreCase);
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.93f, 0.67f, 0.30f);
            if (GUILayout.Button(label, GUILayout.Height(34)))
            {
                DifficultyConfig.Value = key;
                Config.Save();
            }
            GUI.backgroundColor = prev;
        }

        private void DrawArchButton(string label, string key)
        {
            bool active = string.Equals(ArchetypeConfig.Value, key, StringComparison.OrdinalIgnoreCase);
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.93f, 0.67f, 0.30f);
            if (GUILayout.Button(label, GUILayout.Height(24)))
            {
                ArchetypeConfig.Value = key;
                Config.Save();
                Brain.SelectArchetypeForMatch(GetForcedArchetype());
            }
            GUI.backgroundColor = prev;
        }

        private void DrawDraftButton(string label, string modeKey)
        {
            bool active = string.Equals(DraftModeConfig.Value, modeKey, StringComparison.OrdinalIgnoreCase);
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.93f, 0.67f, 0.30f);
            if (GUILayout.Button(label, GUILayout.Height(24)))
            {
                DraftModeConfig.Value = modeKey;
                Config.Save();
            }
            GUI.backgroundColor = prev;
        }
    }

    internal static class ScriptedBotPatches
    {
        private static readonly System.Reflection.FieldInfo FiInputData =
            typeof(GeneralInput).GetField("data", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static bool _loggedStepError;
        private static float _p1JoinedAt = -1f;
        private static float _nextAutoJoinAt = 0f;

        [HarmonyPatch(typeof(GeneralInput), "Update")]
        [HarmonyPrefix]
        private static bool GeneralInput_Update_Prefix(GeneralInput __instance)
        {
            Plugin plugin = Plugin.Instance;
            if (plugin == null || !Plugin.BotEnabled.Value || !Plugin.IsLocalOneVsOne())
                return true;

            if (!Plugin.TryGetLocalBotAndOpponent(out Player bot, out Player opp))
                return true;

            CharacterData data = FiInputData?.GetValue(__instance) as CharacterData;
            if (data == null || data.player != bot)
                return true;

            try
            {
                plugin.Brain.StepAndInject(
                    __instance,
                    bot,
                    opp,
                    plugin.GetDifficulty(),
                    plugin.GetForcedArchetype(),
                    Time.deltaTime);
            }
            catch (Exception ex)
            {
                if (!_loggedStepError)
                {
                    _loggedStepError = true;
                    Plugin.Log?.LogError($"[ScriptedBot] StepAndInject exception: {ex}");
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "PointOver")]
        [HarmonyPostfix]
        private static void GM_ArmsRace_PointOver_Postfix()
        {
            Plugin.Instance?.Brain.ResetRound();
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "StartGame")]
        [HarmonyPostfix]
        private static void GM_ArmsRace_StartGame_Postfix()
        {
            Plugin plugin = Plugin.Instance;
            if (plugin == null) return;
            plugin.Brain.SelectArchetypeForMatch(plugin.GetForcedArchetype());
            plugin.Brain.ResetRound();
            plugin.Drafter.Reset();
        }

        private static readonly System.Reflection.FieldInfo FiPlayersCanJoin =
            typeof(PlayerAssigner).GetField("playersCanJoin", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private static readonly System.Reflection.MethodInfo MiCreatePlayer =
            typeof(PlayerAssigner).GetMethod("CreatePlayer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FiCharSelCounter =
            typeof(CharacterSelectionInstance).GetField("counter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private static readonly System.Reflection.FieldInfo FiCharSelIsReady =
            typeof(CharacterSelectionInstance).GetField("isReady", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private static readonly System.Reflection.MethodInfo MiCharSelReadyUp =
            typeof(CharacterSelectionInstance).GetMethod("ReadyUp", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

        [HarmonyPatch(typeof(PlayerAssigner), "LateUpdate")]
        [HarmonyPostfix]
        private static void PlayerAssigner_LateUpdate_Postfix(PlayerAssigner __instance)
        {
            if (Plugin.Instance == null || !Plugin.BotEnabled.Value || !PhotonNetwork.OfflineMode)
            {
                _p1JoinedAt = -1f;
                return;
            }
            bool canJoin = FiPlayersCanJoin != null && FiPlayersCanJoin.GetValue(__instance) is bool b && b;
            if (!canJoin || __instance.players == null || __instance.players.Count != 1)
            {
                _p1JoinedAt = -1f;
                return;
            }
            float now = Time.unscaledTime;
            if (_p1JoinedAt < 0f)
                _p1JoinedAt = now;
            if (now - _p1JoinedAt >= 0.35f && now >= _nextAutoJoinAt)
            {
                _nextAutoJoinAt = now + 1.5f;
                _p1JoinedAt = -1f;
                Plugin.Log?.LogInfo("[AutoJoin] Spawning Scripted Bot as Player 2 in Local Versus.");
                MiCreatePlayer?.Invoke(__instance, new object[] { null, false });
            }
        }

        [HarmonyPatch(typeof(CharacterSelectionInstance), "Update")]
        [HarmonyPrefix]
        private static bool CharacterSelectionInstance_Update_Prefix(CharacterSelectionInstance __instance)
        {
            if (Plugin.Instance == null || !Plugin.BotEnabled.Value || !PhotonNetwork.OfflineMode)
                return true;
            var pm = PlayerManager.instance;
            if (pm == null || pm.players == null || pm.players.Count < 2)
                return true;
            if (__instance.currentPlayer == null || __instance.currentPlayer != pm.players[1])
                return true;

            if (GameManager.instance != null && GameManager.instance.isPlaying)
                return false;

            bool isReady = FiCharSelIsReady != null && FiCharSelIsReady.GetValue(__instance) is bool r && r;
            if (isReady || Time.timeScale <= 0.001f)
                return false;

            float counter = 0f;
            if (FiCharSelCounter != null && FiCharSelCounter.GetValue(__instance) is float f)
                counter = f;
            counter += Time.deltaTime;
            FiCharSelCounter?.SetValue(__instance, counter);

            if (counter >= 0.45f)
            {
                Plugin.Log?.LogInfo("[AutoJoin] Scripted Bot readying up in Character Selection.");
                MiCharSelReadyUp?.Invoke(__instance, null);
            }
            return false;
        }

        private struct ActionStateBackup
        {
            public PlayerAction Action;
            public object PrevThisState;
            public object PrevLastState;
        }

        private static readonly System.Reflection.FieldInfo FiThisState =
            typeof(OneAxisInputControl).GetField("thisState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo FiLastState =
            typeof(OneAxisInputControl).GetField("lastState", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static readonly List<ActionStateBackup> _cardChoiceBackups = new List<ActionStateBackup>(3);

        private static void PulsePlayerAction(PlayerAction action)
        {
            if (action == null || FiThisState == null || FiLastState == null)
                return;

            object prevThis = FiThisState.GetValue(action);
            object prevLast = FiLastState.GetValue(action);
            _cardChoiceBackups.Add(new ActionStateBackup
            {
                Action = action,
                PrevThisState = prevThis,
                PrevLastState = prevLast
            });

            var released = new InputControlState { State = false, Value = 0f, RawValue = 0f };
            var pressed = new InputControlState { State = true, Value = 1f, RawValue = 1f };
            FiLastState.SetValue(action, released);
            FiThisState.SetValue(action, pressed);
        }

        [HarmonyPatch(typeof(CardChoice), "Update")]
        [HarmonyPrefix]
        private static void CardChoice_Update_Prefix(CardChoice __instance)
        {
            _cardChoiceBackups.Clear();
            if (Time.timeScale <= 0.001f)
                return;
            Plugin plugin = Plugin.Instance;
            if (plugin == null || !Plugin.BotEnabled.Value || !Plugin.IsLocalOneVsOne())
                return;
            if (__instance == null || __instance != CardChoice.instance || !__instance.IsPicking)
                return;
            if (!plugin.Drafter.TryConsumePendingInput(out int dir, out bool confirm, out Player bot))
                return;
            if (bot == null || __instance.pickrID != bot.PlayerID || bot.data == null || bot.data.playerActions == null)
                return;

            PlayerActions actions = bot.data.playerActions;
            if (dir < 0) PulsePlayerAction(actions.Left);
            else if (dir > 0) PulsePlayerAction(actions.Right);

            if (confirm)
            {
                PulsePlayerAction(actions.Fire);
                PulsePlayerAction(actions.Jump);
            }
        }

        [HarmonyPatch(typeof(CardChoice), "Update")]
        [HarmonyPostfix]
        private static void CardChoice_Update_Postfix()
        {
            for (int i = 0; i < _cardChoiceBackups.Count; i++)
            {
                ActionStateBackup b = _cardChoiceBackups[i];
                if (b.Action != null)
                {
                    FiThisState?.SetValue(b.Action, b.PrevThisState);
                    FiLastState?.SetValue(b.Action, b.PrevLastState);
                }
            }
            _cardChoiceBackups.Clear();
        }
    }
}
