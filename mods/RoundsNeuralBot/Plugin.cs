using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using InControl;
using Photon.Pun;
using UnityEngine;

namespace RoundsNeuralBot
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInIncompatibility("com.rounds.scriptedbot")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.rounds.neuralbot";
        public const string PluginName = "ROUNDS Neural Bot (1v1)";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        internal static Plugin Instance;

        internal static ConfigEntry<bool> BotEnabled;
        internal static ConfigEntry<string> DifficultyConfig;
        internal static ConfigEntry<string> DraftModeConfig;
        internal static ConfigEntry<string> UpdateBaseUrl;
        internal static ConfigEntry<bool> AutoUpdateOnStartup;

        internal CheckpointSync Sync { get; private set; }
        internal HumanMotorController Motor { get; private set; }
        internal BotCardDrafter Drafter { get; private set; }

        private Harmony _harmony;
        private bool _menuVisible;
        private Rect _windowRect = new Rect(24f, 24f, 380f, 325f);
        private string _urlInputBuffer;

        // Cached IMGUI styles
        private GUIStyle _boxStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _badgeStyle;
        private Texture2D _bgTex;
        private Texture2D _badgeTex;

        private void Awake()
        {
            if (Chainloader.PluginInfos.ContainsKey("com.rounds.scriptedbot"))
            {
                Logger.LogWarning($"{PluginName} disabled because conflicting mod com.rounds.scriptedbot is loaded.");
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
                "Enable the PPO v2 Neural Bot as Player 2 in Local 1v1 matches.");

            DifficultyConfig = Config.Bind(
                "Bot",
                "Difficulty",
                "Competitive",
                new ConfigDescription(
                    "Human reaction-time preset: Casual (260ms), Competitive (200ms), or Sweaty (150ms).",
                    new AcceptableValueList<string>("Casual", "Competitive", "Sweaty")));

            DraftModeConfig = Config.Bind(
                "Bot",
                "DraftMode",
                "SmartSynergy",
                new ConfigDescription(
                    "Card drafting strategy during Local 1v1 pick phase: SmartSynergy or Random.",
                    new AcceptableValueList<string>("SmartSynergy", "Random")));

            UpdateBaseUrl = Config.Bind(
                "Sync",
                "UpdateBaseUrl",
                "http://100.107.122.66:8765",
                "Base URL for fetching best.json and card-synergies.json.");

            AutoUpdateOnStartup = Config.Bind(
                "Sync",
                "AutoUpdateOnStartup",
                true,
                "Automatically check UpdateBaseUrl in the background when ROUNDS starts.");

            _urlInputBuffer = UpdateBaseUrl.Value;

            Sync = new CheckpointSync();
            Motor = new HumanMotorController();
            Drafter = new BotCardDrafter();

            Sync.LoadCachedLocal();
            if (AutoUpdateOnStartup.Value)
            {
                Sync.TriggerBackgroundUpdate(UpdateBaseUrl.Value);
            }

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(NeuralBotPatches));

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded. Press F8 in-game to open Neural Bot menu.");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F8))
            {
                _menuVisible = !_menuVisible;
                _urlInputBuffer = UpdateBaseUrl.Value;
            }

            if (!BotEnabled.Value || !IsLocalOneVsOne())
            {
                Drafter.Reset();
                return;
            }

            if (TryGetLocalBotAndOpponent(out Player bot, out _))
            {
                Drafter.Update(bot, GetDraftMode(), Sync.ActiveSynergies, Time.deltaTime);
            }
        }

        internal static bool IsLocalOneVsOne()
        {
            // Never interfere with online Photon rooms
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

            // Player 2 (playerID == 1, or index 1) is the Neural Bot; Player 1 is the human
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

        internal DifficultyPreset GetDifficultyPreset()
        {
            switch (DifficultyConfig.Value)
            {
                case "Casual": return DifficultyPreset.Casual;
                case "Sweaty": return DifficultyPreset.Sweaty;
                default: return DifficultyPreset.Competitive;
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
                _labelStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 12
                };
                _labelStyle.normal.textColor = new Color(0.86f, 0.85f, 0.82f);
            }
            if (_mutedStyle == null)
            {
                _mutedStyle = new GUIStyle(GUI.skin.label)
                {
                    fontSize = 11,
                    wordWrap = true
                };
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

        private void OnGUI()
        {
            if (!_menuVisible) return;
            EnsureStyles();
            _windowRect = GUI.Window(948271, _windowRect, DrawMenuWindow, "ROUNDS Neural Bot (1v1)  [F8]");
        }

        private void DrawMenuWindow(int id)
        {
            GUILayout.BeginVertical();

            // Bot On/Off toggle
            bool enabled = BotEnabled.Value;
            bool nextEnabled = GUILayout.Toggle(enabled, enabled ? "  Bot Active (Player 2 in Local 1v1)" : "  Bot Disabled", _headerStyle);
            if (nextEnabled != enabled)
            {
                BotEnabled.Value = nextEnabled;
                Config.Save();
            }

            GUILayout.Space(8);

            // Difficulty / Reaction-time preset
            GUILayout.Label($"Difficulty / Reaction Time (Active: {Motor.EffectiveReactionMs}ms)", _labelStyle);
            GUILayout.BeginHorizontal();
            DrawPresetButton("Casual\n260ms", "Casual");
            DrawPresetButton("Competitive\n200ms", "Competitive");
            DrawPresetButton("Sweaty\n150ms", "Sweaty");
            GUILayout.EndHorizontal();

            GUILayout.Space(8);

            // Draft mode
            GUILayout.Label("Card Draft Mode", _labelStyle);
            GUILayout.BeginHorizontal();
            DrawDraftButton("Smart Synergy", "SmartSynergy");
            DrawDraftButton("Random", "Random");
            GUILayout.EndHorizontal();

            GUILayout.Space(8);

            // Status badge
            NeuralNet net = Sync.ActiveNet;
            CardSynergyDb syn = Sync.ActiveSynergies;
            string synSummary = syn != null ? $"{syn.CardCount} cards / {syn.RelationCount} pairs" : "not loaded";
            string badge = $"Model: {net.Metadata.CheckpointId}  |  Elo: {net.Metadata.Elo:0}  |  Gen: {net.Metadata.Generation}\n" +
                           $"Status: {Sync.StatusText}\n" +
                           $"Synergies: {synSummary}  |  Last Draft: {Drafter.LastDraftNote}";
            GUILayout.Box(badge, _badgeStyle, GUILayout.ExpandWidth(true));

            GUILayout.Space(8);

            // Update Base URL + Update Now button
            GUILayout.Label("Update Server URL", _labelStyle);
            _urlInputBuffer = GUILayout.TextField(_urlInputBuffer ?? "");

            GUILayout.BeginHorizontal();
            GUI.enabled = !Sync.IsSyncing;
            if (GUILayout.Button(Sync.IsSyncing ? "Updating..." : "Update Bot Now", GUILayout.Height(28)))
            {
                if (!string.Equals(_urlInputBuffer, UpdateBaseUrl.Value, StringComparison.Ordinal))
                {
                    UpdateBaseUrl.Value = _urlInputBuffer.Trim();
                    Config.Save();
                }
                Sync.TriggerBackgroundUpdate(UpdateBaseUrl.Value);
            }
            GUI.enabled = true;

            if (GUILayout.Button("Close", GUILayout.Width(72), GUILayout.Height(28)))
            {
                _menuVisible = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4);
            GUILayout.Label("Local 1v1 only (disabled automatically in online rooms).", _mutedStyle);

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0, 0, 10000, 24));
        }

        private void DrawPresetButton(string label, string presetKey)
        {
            bool active = string.Equals(DifficultyConfig.Value, presetKey, StringComparison.OrdinalIgnoreCase);
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.93f, 0.67f, 0.30f);
            if (GUILayout.Button(label, GUILayout.Height(36)))
            {
                DifficultyConfig.Value = presetKey;
                Config.Save();
            }
            GUI.backgroundColor = prev;
        }

        private void DrawDraftButton(string label, string modeKey)
        {
            bool active = string.Equals(DraftModeConfig.Value, modeKey, StringComparison.OrdinalIgnoreCase);
            Color prev = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.93f, 0.67f, 0.30f);
            if (GUILayout.Button(label, GUILayout.Height(26)))
            {
                DraftModeConfig.Value = modeKey;
                Config.Save();
            }
            GUI.backgroundColor = prev;
        }
    }

    internal static class NeuralBotPatches
    {
        private static readonly System.Reflection.FieldInfo FiInputData =
            typeof(GeneralInput).GetField("data", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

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

            // Bot owns Player 2's GeneralInput in Local 1v1
            try
            {
                plugin.Motor.StepAndInject(
                    __instance,
                    bot,
                    opp,
                    plugin.Sync.ActiveNet,
                    plugin.GetDifficultyPreset(),
                    Time.deltaTime);
            }
            catch (Exception ex)
            {
                if (!_loggedStepError)
                {
                    _loggedStepError = true;
                    Plugin.Log?.LogError($"[Bot] StepAndInject exception: {ex}");
                }
            }

            return false;
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "PointOver")]
        [HarmonyPostfix]
        private static void GM_ArmsRace_PointOver_Postfix()
        {
            Plugin.Instance?.Motor.ResetRound();
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "StartGame")]
        [HarmonyPostfix]
        private static void GM_ArmsRace_StartGame_Postfix()
        {
            Plugin.Instance?.Motor.ResetRound();
            Plugin.Instance?.Drafter.Reset();
        }

        private static bool _loggedStepError;
        private static float _p1JoinedAt = -1f;
        private static float _nextAutoJoinAt = 0f;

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
                Plugin.Log?.LogInfo("[AutoJoin] Spawning Neural Bot as Player 2 in Local Versus.");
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

            // Bot owns Player 2's character-select slot: never let keyboard Spacebar toggle P2 ready
            if (GameManager.instance != null && GameManager.instance.isPlaying)
                return false;

            bool isReady = FiCharSelIsReady != null && FiCharSelIsReady.GetValue(__instance) is bool r && r;
            if (isReady)
                return false;

            float counter = 0f;
            if (FiCharSelCounter != null && FiCharSelCounter.GetValue(__instance) is float f)
                counter = f;
            counter += Time.deltaTime;
            FiCharSelCounter?.SetValue(__instance, counter);

            if (counter >= 0.45f)
            {
                Plugin.Log?.LogInfo("[AutoJoin] Neural Bot readying up in Character Selection.");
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
