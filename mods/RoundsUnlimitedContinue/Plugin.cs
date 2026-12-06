using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace RoundsUnlimitedContinue
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.keatonlyons.rounds.unlimitedcontinue";
        public const string PluginName = "ROUNDS Unlimited Continue";
        public const string PluginVersion = "1.0.0";

        internal static ManualLogSource Log;
        private Harmony _harmony;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> InitialRoundsToWin;
        internal static ConfigEntry<int> ExtraRoundsPerContinue;
        internal static ConfigEntry<bool> OfferRematchOnOfflineDecline;
        internal static ConfigEntry<float> OnlineSyncTimeoutSeconds;
        internal static ConfigEntry<int> MaxVisibleRoundPips;
        internal static ConfigEntry<int> CompactCardBarThreshold;

        private void Awake()
        {
            Log = Logger;
            // Prevent Unity 2022 scene loads from destroying the BepInEx manager when HideManagerGameObject is false.
            gameObject.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);

            Enabled = Config.Bind(
                "Continue",
                "Enabled",
                true,
                "Enable infinite Continue after winning a match so all stacked cards carry forward indefinitely.");

            InitialRoundsToWin = Config.Bind(
                "Continue",
                "InitialRoundsToWin",
                5,
                new ConfigDescription("Number of rounds required before the first Continue prompt.", new AcceptableValueRange<int>(1, 50)));

            ExtraRoundsPerContinue = Config.Bind(
                "Continue",
                "ExtraRoundsPerContinue",
                5,
                new ConfigDescription("How many additional rounds to add to roundsToWinGame each time Continue is chosen.", new AcceptableValueRange<int>(1, 50)));

            OfferRematchOnOfflineDecline = Config.Bind(
                "Continue",
                "OfferRematchOnOfflineDecline",
                true,
                "In local/offline play, choosing No on Continue falls through to Rematch (fresh cards) instead of returning straight to menu.");

            OnlineSyncTimeoutSeconds = Config.Bind(
                "Continue",
                "OnlineSyncTimeoutSeconds",
                20f,
                new ConfigDescription("Seconds to wait for the remote player to confirm Continue online before returning to menu.", new AcceptableValueRange<float>(5f, 60f)));

            MaxVisibleRoundPips = Config.Bind(
                "UI",
                "MaxVisibleRoundPips",
                15,
                new ConfigDescription("Maximum round pip dots rendered per side on RoundCounter before wrapping cleanly into blocks.", new AcceptableValueRange<int>(5, 25)));

            CompactCardBarThreshold = Config.Bind(
                "UI",
                "CompactCardBarThreshold",
                8,
                new ConfigDescription("Start smoothly compacting CardBar badges once a player stacks more than this many cards.", new AcceptableValueRange<int>(4, 30)));

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(GmArmsRacePatches));
            _harmony.PatchAll(typeof(RoundCounterPatches));
            _harmony.PatchAll(typeof(CardBarPatches));
            _harmony.PatchAll(typeof(UiVersionBadgePatches));
            SceneManager.sceneLoaded += UiVersionBadgePatches.OnSceneLoaded;

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded (Initial={InitialRoundsToWin.Value}, +{ExtraRoundsPerContinue.Value}/continue).");
        }

        private void Start()
        {
            UiVersionBadgePatches.ApplyToAllExisting();
        }
    }

    internal static class GmArmsRacePatches
    {
        private static readonly FieldInfo LocalizedVictoryField = AccessTools.Field(typeof(GM_ArmsRace), "m_localizedVictory");
        private static readonly FieldInfo LocalizedContinueField = AccessTools.Field(typeof(GM_ArmsRace), "m_localizedContinue");
        private static readonly FieldInfo LocalizedWaitingField = AccessTools.Field(typeof(GM_ArmsRace), "m_localizedWaiting");
        private static readonly FieldInfo WaitingForOtherPlayerField = AccessTools.Field(typeof(GM_ArmsRace), "waitingForOtherPlayer");
        private static readonly FieldInfo CurrentWinningTeamField = AccessTools.Field(typeof(GM_ArmsRace), "currentWinningTeamID");

        private static readonly MethodInfo RoundOverMethod = AccessTools.Method(typeof(GM_ArmsRace), "RoundOver");
        private static readonly MethodInfo GameOverRematchMethod = AccessTools.Method(typeof(GM_ArmsRace), "GameOverRematch");
        private static readonly MethodInfo DoRestartMethod = AccessTools.Method(typeof(GM_ArmsRace), "DoRestart");
        private static readonly MethodInfo SetNumberOfRoundsMethod = AccessTools.Method(typeof(UIHandler), "SetNumberOfRounds");
        private static readonly MethodInfo DisplayYesNoLoopMethod = AccessTools.Method(typeof(UIHandler), "DisplayYesNoLoop");
        private static readonly MethodInfo GetFirstPlayerInTeamMethod = AccessTools.Method(typeof(PlayerManager), "GetFirstPlayerInTeam");
        private static readonly FieldInfo PopUpCurrentYesNoField = AccessTools.Field(typeof(PopUpHandler), "currentYesNo");

        internal static int ContinueCount;

        [HarmonyPatch(typeof(GM_ArmsRace), "OnEnable")]
        [HarmonyPrefix]
        private static void OnEnablePrefix(GM_ArmsRace __instance)
        {
            if (!Plugin.Enabled.Value) return;
            ContinueCount = 0;
            __instance.roundsToWinGame = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
            WaitingForOtherPlayerField?.SetValue(__instance, true);
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "ResetMatch")]
        [HarmonyPostfix]
        private static void ResetMatchPostfix(GM_ArmsRace __instance)
        {
            if (!Plugin.Enabled.Value) return;
            ContinueCount = 0;
            __instance.roundsToWinGame = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
            if (UIHandler.instance != null)
            {
                SetNumberOfRoundsMethod?.Invoke(UIHandler.instance, new object[] { __instance.roundsToWinGame });
            }
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "GameOverTransition")]
        [HarmonyPrefix]
        private static bool GameOverTransitionPrefix(GM_ArmsRace __instance, int winningTeamID, ref IEnumerator __result)
        {
            if (!Plugin.Enabled.Value) return true;
            __result = UnlimitedGameOverTransition(__instance, winningTeamID);
            return false;
        }

        private static IEnumerator UnlimitedGameOverTransition(GM_ArmsRace gm, int winningTeamID)
        {
            UIHandler.instance.ShowRoundCounterSmall(gm.p1Rounds, gm.p2Rounds, gm.p1Points, gm.p2Points);

            var victoryLoc = LocalizedVictoryField?.GetValue(gm) as LocalizedString;
            if (victoryLoc != null)
            {
                UIHandler.instance.DisplayScreenText(
                    PlayerManager.instance.GetColorFromTeam(winningTeamID).winText,
                    victoryLoc,
                    1f);
            }

            yield return new WaitForSecondsRealtime(2f);
            ShowSyncedContinuePrompt(gm, winningTeamID);
        }

        private static void ShowSyncedContinuePrompt(GM_ArmsRace gm, int winningTeamID)
        {
            var continueLoc = LocalizedContinueField?.GetValue(gm) as LocalizedString;
            Color promptColor;
            if (!PhotonNetwork.OfflineMode)
            {
                promptColor = PhotonNetwork.IsMasterClient
                    ? PlayerManager.instance.GetColorFromTeam(0).winText
                    : PlayerManager.instance.GetColorFromTeam(1).winText;
            }
            else
            {
                promptColor = PlayerManager.instance.GetColorFromTeam(winningTeamID).winText;
            }

            if (continueLoc != null)
            {
                UIHandler.instance.DisplayScreenTextLoop(promptColor, continueLoc);
            }

            Player pickingPlayer = GetFirstPlayerInTeamMethod?.Invoke(PlayerManager.instance, new object[] { winningTeamID }) as Player;
            Action<PopUpHandler.YesNo> callback = yesNo => OnContinueDecision(gm, winningTeamID, yesNo);
            DisplayYesNoLoopMethod?.Invoke(UIHandler.instance, new object[] { pickingPlayer, callback });

            // Intentionally do NOT call MapManager.instance.LoadNextLevel() here;
            // RoundOver -> RoundTransition already calls LoadNextLevel() once.
        }

        private static void OnContinueDecision(GM_ArmsRace gm, int winningTeamID, PopUpHandler.YesNo yesNo)
        {
            if (yesNo == PopUpHandler.YesNo.Yes)
            {
                gm.StartCoroutine(IDoSyncedContinue(gm, winningTeamID));
                return;
            }

            UIHandler.instance.StopScreenTextLoop();
            if (PhotonNetwork.OfflineMode && Plugin.OfferRematchOnOfflineDecline.Value && GameOverRematchMethod != null)
            {
                // Defer by 1 frame so PopUpHandler.DonePicking() finishes clearing isPicking/playerInputs before StartPicking runs.
                gm.StartCoroutine(IDeferredGameOverRematch(gm, winningTeamID));
            }
            else
            {
                DoRestartMethod?.Invoke(gm, null);
            }
        }

        private static IEnumerator IDeferredGameOverRematch(GM_ArmsRace gm, int winningTeamID)
        {
            yield return null;
            if (UIHandler.instance != null && UIHandler.instance.popUpHandler != null)
            {
                PopUpCurrentYesNoField?.SetValue(UIHandler.instance.popUpHandler, PopUpHandler.YesNo.Yes);
            }
            GameOverRematchMethod?.Invoke(gm, new object[] { winningTeamID });
        }

        private static IEnumerator IDoSyncedContinue(GM_ArmsRace gm, int winningTeamID)
        {
            if (!PhotonNetwork.OfflineMode)
            {
                PhotonView pv = gm.GetComponent<PhotonView>();
                if (pv != null)
                {
                    pv.RPC("RPCA_PlayAgain", RpcTarget.Others);
                }

                var waitingLoc = LocalizedWaitingField?.GetValue(gm) as LocalizedString;
                if (waitingLoc != null)
                {
                    UIHandler.instance.DisplayScreenTextLoop(waitingLoc);
                }

                float elapsed = 0f;
                float timeout = Mathf.Max(5f, Plugin.OnlineSyncTimeoutSeconds.Value);
                while (WaitingForOtherPlayerField != null && (bool)WaitingForOtherPlayerField.GetValue(gm))
                {
                    elapsed += Time.unscaledDeltaTime;
                    if (elapsed > timeout)
                    {
                        Plugin.Log.LogWarning($"Continue sync timed out after {timeout:0}s; returning to menu.");
                        UIHandler.instance.StopScreenTextLoop();
                        DoRestartMethod?.Invoke(gm, null);
                        yield break;
                    }
                    yield return null;
                }
            }

            yield return null;
            UIHandler.instance.StopScreenTextLoop();

            int addRounds = Mathf.Clamp(Plugin.ExtraRoundsPerContinue.Value, 1, 50);
            ContinueCount++;
            gm.roundsToWinGame += addRounds;
            WaitingForOtherPlayerField?.SetValue(gm, true);

            Plugin.Log.LogInfo(
                $"Continue #{ContinueCount} accepted! roundsToWinGame -> {gm.roundsToWinGame} (score {gm.p1Rounds}-{gm.p2Rounds}, cards preserved).");

            SetNumberOfRoundsMethod?.Invoke(UIHandler.instance, new object[] { gm.roundsToWinGame });
            UIHandler.instance.ShowRoundCounterSmall(gm.p1Rounds, gm.p2Rounds, 0, 0);

            // Disable player simulation before RoundOver -> RoundTransition hides/teleports players during card pick.
            if (PlayerManager.instance != null)
            {
                PlayerManager.instance.SetPlayersSimulated(false);
            }

            int winTeam = CurrentWinningTeamField != null ? (int)CurrentWinningTeamField.GetValue(gm) : winningTeamID;
            int loseTeam = PlayerManager.instance.GetOtherTeam(winTeam);

            // Triggers RoundTransition: resets points to 0, plays PointVisualizer, loads next map once,
            // runs card pick for the losing player, and keeps every stacked card intact.
            RoundOverMethod?.Invoke(gm, new object[] { winTeam, loseTeam });
        }
    }

    internal static class RoundCounterPatches
    {
        private static readonly FieldInfo RoundsNeededField = AccessTools.Field(typeof(RoundCounter), "roundsNeeded");
        private static readonly Dictionary<int, float> OriginalLayoutSpacing = new Dictionary<int, float>();

        private static List<Transform> GetActivePips(Transform parent)
        {
            var active = new List<Transform>();
            if (parent == null) return active;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child != null && child.gameObject.activeSelf)
                {
                    active.Add(child);
                }
            }
            return active;
        }

        [HarmonyPatch(typeof(RoundCounter), "Clear")]
        [HarmonyPrefix]
        private static bool ClearPrefix(RoundCounter __instance)
        {
            // Detach active children before Destroy so childCount is immediately clean on the same frame.
            DetachAndDestroyActive(__instance.p1Populate != null ? __instance.p1Populate.transform : __instance.p1Parent);
            DetachAndDestroyActive(__instance.p2Populate != null ? __instance.p2Populate.transform : __instance.p2Parent);
            return false;
        }

        private static void DetachAndDestroyActive(Transform parent)
        {
            if (parent == null) return;
            var toDestroy = new List<GameObject>();
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                Transform child = parent.GetChild(i);
                if (child != null && child.gameObject.activeSelf)
                {
                    child.SetParent(null, false);
                    toDestroy.Add(child.gameObject);
                }
            }
            foreach (GameObject go in toDestroy)
            {
                UnityEngine.Object.Destroy(go);
            }
        }

        [HarmonyPatch(typeof(RoundCounter), "Populate")]
        [HarmonyPrefix]
        private static bool PopulatePrefix(RoundCounter __instance)
        {
            int roundsNeeded = RoundsNeededField != null ? (int)RoundsNeededField.GetValue(__instance) : 5;
            int maxPips = Mathf.Clamp(Plugin.MaxVisibleRoundPips.Value, 5, 25);
            int visibleCount = Mathf.Clamp(roundsNeeded, 1, maxPips);

            if (__instance.p1Populate != null)
            {
                __instance.p1Populate.times = visibleCount;
                __instance.p1Populate.DoPopulate();
            }
            if (__instance.p2Populate != null)
            {
                __instance.p2Populate.times = visibleCount;
                __instance.p2Populate.DoPopulate();
            }

            AdjustLayoutSpacing(__instance.p1Parent, visibleCount);
            AdjustLayoutSpacing(__instance.p2Parent, visibleCount);
            return false;
        }

        private static void AdjustLayoutSpacing(Transform parent, int visibleCount)
        {
            if (parent == null) return;
            HorizontalLayoutGroup layout = parent.GetComponent<HorizontalLayoutGroup>();
            if (layout == null) return;

            int id = layout.GetInstanceID();
            if (!OriginalLayoutSpacing.TryGetValue(id, out float origSpacing))
            {
                origSpacing = layout.spacing;
                OriginalLayoutSpacing[id] = origSpacing;
            }

            layout.spacing = visibleCount > 5
                ? Mathf.Clamp(origSpacing * (5f / visibleCount), 2f, origSpacing)
                : origSpacing;
        }

        [HarmonyPatch(typeof(RoundCounter), "ReDraw")]
        [HarmonyPrefix]
        private static bool ReDrawPrefix(RoundCounter __instance)
        {
            int maxPips = Mathf.Clamp(Plugin.MaxVisibleRoundPips.Value, 5, 25);
            int maxScore = Mathf.Max(__instance.p1Rounds, __instance.p2Rounds);
            int blockOffset = maxScore > maxPips ? ((maxScore - 1) / maxPips) * maxPips : 0;

            RedrawSide(__instance.p1Parent, __instance.p1Rounds - blockOffset, __instance.p1Points, 0, __instance.offColor);
            RedrawSide(__instance.p2Parent, __instance.p2Rounds - blockOffset, __instance.p2Points, 1, __instance.offColor);
            return false;
        }

        private static void RedrawSide(Transform parent, int displayedRounds, int points, int teamId, Color offColor)
        {
            List<Transform> pips = GetActivePips(parent);
            if (pips.Count == 0) return;

            float baseScale = pips.Count > 5 ? Mathf.Clamp(6f / pips.Count, 0.45f, 1f) : 1f;
            Color winColor = PlayerSkinBank.GetPlayerSkinColors(teamId).winText;

            for (int i = 0; i < pips.Count; i++)
            {
                Transform pip = pips[i];
                Image img = pip.GetComponentInChildren<Image>();
                if (displayedRounds + points > i)
                {
                    if (img != null) img.color = winColor;
                    if (displayedRounds > i)
                    {
                        pip.localScale = Vector3.one * baseScale;
                    }
                    else
                    {
                        pip.localScale = Vector3.one * (baseScale * 0.55f);
                    }
                }
                else
                {
                    if (img != null) img.color = offColor;
                    pip.localScale = Vector3.one * (baseScale * 0.3f);
                }
            }
        }

        [HarmonyPatch(typeof(RoundCounter), "GetPointPos")]
        [HarmonyPrefix]
        private static bool GetPointPosPrefix(RoundCounter __instance, int teamID, ref Vector3 __result)
        {
            Transform parent = teamID == 0 ? __instance.p1Parent : __instance.p2Parent;
            int rawRounds = teamID == 0 ? __instance.p1Rounds : __instance.p2Rounds;
            List<Transform> pips = GetActivePips(parent);
            if (pips.Count == 0)
            {
                __result = parent != null ? parent.position : Vector3.zero;
                return false;
            }

            int maxPips = Mathf.Clamp(Plugin.MaxVisibleRoundPips.Value, 5, 25);
            // PointVisualizer calls GetPointPos BEFORE roundCounterSmall.UpdateRounds on normal rounds
            // (so rawRounds is 0-indexed: 0 for round 1, 1 for round 2, etc., matching vanilla RoundCounter.cs:139).
            int idx = Mathf.Clamp(rawRounds % maxPips, 0, pips.Count - 1);
            __result = pips[idx].position;
            return false;
        }
    }

    internal static class CardBarPatches
    {
        private static readonly FieldInfo CardsField = AccessTools.Field(typeof(CardBar), "m_cards");
        private static readonly Dictionary<int, float> OriginalCardSpacing = new Dictionary<int, float>();

        [HarmonyPatch(typeof(CardBar), "ClearBar")]
        [HarmonyPostfix]
        private static void ClearBarPostfix(CardBar __instance)
        {
            HorizontalLayoutGroup layout = __instance.GetComponentInChildren<HorizontalLayoutGroup>();
            if (layout != null && OriginalCardSpacing.TryGetValue(layout.GetInstanceID(), out float orig))
            {
                layout.spacing = orig;
            }
        }

        [HarmonyPatch(typeof(CardBar), "AddCard")]
        [HarmonyPostfix]
        private static void AddCardPostfix(CardBar __instance)
        {
            if (CardsField == null) return;
            var cards = CardsField.GetValue(__instance) as List<CardBarButton>;
            if (cards == null || cards.Count == 0) return;

            int threshold = Mathf.Clamp(Plugin.CompactCardBarThreshold.Value, 4, 30);
            float scale = cards.Count > threshold
                ? Mathf.Clamp((float)threshold / cards.Count, 0.45f, 1f)
                : 1f;

            for (int i = 0; i < cards.Count; i++)
            {
                if (cards[i] != null)
                {
                    cards[i].transform.localScale = Vector3.one * scale;
                }
            }

            HorizontalLayoutGroup layout = __instance.GetComponentInChildren<HorizontalLayoutGroup>();
            if (layout != null)
            {
                int id = layout.GetInstanceID();
                if (!OriginalCardSpacing.TryGetValue(id, out float orig))
                {
                    orig = layout.spacing;
                    OriginalCardSpacing[id] = orig;
                }
                layout.spacing = cards.Count > threshold ? Mathf.Clamp(orig * scale, 1f, orig) : orig;
            }
        }
    }

    internal static class UiVersionBadgePatches
    {
        private static readonly FieldInfo TextField = AccessTools.Field(typeof(UIVersion), "m_text");
        private const string TagMarker = "Unlimited Continue";

        internal static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyToAllExisting();
        }

        internal static void ApplyToAllExisting()
        {
            if (!Plugin.Enabled.Value) return;
            UIVersion[] versions = UnityEngine.Object.FindObjectsOfType<UIVersion>(true);
            for (int i = 0; i < versions.Length; i++)
            {
                Apply(versions[i]);
            }
        }

        [HarmonyPatch(typeof(UIVersion), "Awake")]
        [HarmonyPostfix]
        private static void AwakePostfix(UIVersion __instance)
        {
            if (!Plugin.Enabled.Value) return;
            Apply(__instance);
        }

        private static void Apply(UIVersion version)
        {
            if (version == null) return;
            var tmp = (TextField?.GetValue(version) as TextMeshProUGUI) ?? version.GetComponent<TextMeshProUGUI>();
            if (tmp == null || string.IsNullOrEmpty(tmp.text) || tmp.text.Contains(TagMarker)) return;

            tmp.richText = true;
            tmp.alignment = TextAlignmentOptions.BottomRight;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.text = $"<color=#F5A623>{TagMarker} (+{Plugin.ExtraRoundsPerContinue.Value})</color>  •  " + tmp.text;
            Plugin.Log?.LogInfo($"Applied main-menu badge: {tmp.text}");
        }
    }
}
