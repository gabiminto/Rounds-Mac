using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using PhotonHashtable = ExitGames.Client.Photon.Hashtable;

namespace RoundsUnlimitedContinue
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.roundsmac.rounds.unlimitedcontinue";
        public const string PluginName = "ROUNDS Unlimited Continue";
        public const string PluginVersion = "1.2.0";

        internal static ManualLogSource Log;
        private Harmony _harmony;

        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> InitialRoundsToWin;
        internal static ConfigEntry<int> ExtraRoundsPerContinue;
        internal static ConfigEntry<bool> OfferRematchOnDecline;
        internal static ConfigEntry<float> OnlineSyncTimeoutSeconds;
        internal static ConfigEntry<int> MaxVisibleRoundPips;
        internal static ConfigEntry<int> CompactCardBarThreshold;
        internal static ConfigEntry<bool> FixClientLevelPhaseThrough;
        internal static ConfigEntry<bool> FixMovingPlatformHitboxes;
        internal static ConfigEntry<bool> FixFirstSlotCardFilter;

        /// <summary>
        /// Public dependency hook for external mods (e.g., Card Rebalance) that require the Slot-1 card filter fix.
        /// Effective local state is FixFirstSlotCardFilter.Value || RequireFirstSlotCardFilter.
        /// </summary>
        public static bool RequireFirstSlotCardFilter { get; set; }

        public static bool IsFirstSlotCardFilterLocallyEnabled =>
            (FixFirstSlotCardFilter != null && FixFirstSlotCardFilter.Value) || RequireFirstSlotCardFilter;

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
                new ConfigDescription("Host setting: number of rounds required before the first Continue prompt.", new AcceptableValueRange<int>(1, 50)));

            ExtraRoundsPerContinue = Config.Bind(
                "Continue",
                "ExtraRoundsPerContinue",
                5,
                new ConfigDescription("Host setting: how many additional rounds to add each time Continue is chosen.", new AcceptableValueRange<int>(1, 50)));

            OfferRematchOnDecline = Config.Bind(
                "Continue",
                "OfferRematchOnDecline",
                true,
                "Choosing No on Continue falls through cleanly to the Rematch prompt (fresh cards) in both Online and Local play.");

            OnlineSyncTimeoutSeconds = Config.Bind(
                "Continue",
                "OnlineSyncTimeoutSeconds",
                20f,
                new ConfigDescription("Seconds to wait for the remote player to vote on Continue before returning to menu.", new AcceptableValueRange<float>(5f, 60f)));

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

            FixClientLevelPhaseThrough = Config.Bind(
                "Stability",
                "FixClientLevelPhaseThrough",
                true,
                "Hold players until all MapTransition floor/wall colliders finish entering and sync Physics2D transforms, preventing connecting clients from phasing through newly loaded levels.");

            FixMovingPlatformHitboxes = Config.Bind(
                "Stability",
                "FixMovingPlatformHitboxes",
                true,
                "Keep Physics2D.autoSyncTransforms enabled for Update-driven platforms, activate late/stalled PhotonMapObject hitboxes, and resolve deep-overlap moving platform collisions.");

            FixFirstSlotCardFilter = Config.Bind(
                "Stability",
                "FixFirstSlotCardFilter",
                false,
                "Fixes vanilla CardChoice.SpawnUniqueCard skipping allowMultiple, blacklistedCategories, and lockGunToDefault checks on the 1st card slot of every hand, and adds a retry cap to prevent stack overflow.");

            if (FixMovingPlatformHitboxes.Value)
            {
                Physics2D.autoSyncTransforms = true;
            }

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll(typeof(GmArmsRacePatches));
            _harmony.PatchAll(typeof(RoundCounterPatches));
            _harmony.PatchAll(typeof(CardBarPatches));
            _harmony.PatchAll(typeof(UiVersionBadgePatches));
            _harmony.PatchAll(typeof(LevelSpawnCollisionFixPatches));
            _harmony.PatchAll(typeof(MovingPlatformHitboxPatches));
            _harmony.PatchAll(typeof(CardChoiceSlot1FilterPatches));
            SceneManager.sceneLoaded += UiVersionBadgePatches.OnSceneLoaded;
            SceneManager.sceneLoaded += MovingPlatformHitboxPatches.OnSceneLoaded;
            PhotonSync.EnsureSubscribed();

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded (Host defaults: Initial={InitialRoundsToWin.Value}, +{ExtraRoundsPerContinue.Value}/continue).");
        }

        private void Start()
        {
            UiVersionBadgePatches.ApplyToAllExisting();
            PhotonSync.EnsureSubscribed();
        }
    }

    /// <summary>
    /// Host-authoritative round rules and Continue/Rematch vote sync via Photon Room CustomProperties + RaiseEvent.
    /// Requires zero new PunRPC entries in PhotonServerSettings.
    /// </summary>
    internal static class PhotonSync
    {
        internal const string PropInitRounds = "RUC_InitRounds";
        internal const string PropExtraRounds = "RUC_ExtraRounds";
        internal const string PropRoundsToWin = "RUC_RoundsToWin";
        internal const string PropFixSlot1Filter = "RUC_FixSlot1Filter";

        internal const byte EventSyncRules = 187;
        internal const byte EventContinueVote = 188;

        internal const int VoteNone = 0;
        internal const int VoteContinue = 1;
        internal const int VoteDecline = 2;

        private static bool _subscribed;

        internal static int ActiveInitRounds = 5;
        internal static int ActiveExtraRounds = 5;
        internal static int CachedHostRoundsToWin = -1;
        internal static bool ActiveFixFirstSlotCardFilter;

        internal static bool IsEffectiveFirstSlotCardFilterEnabled()
        {
            if (PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom == null)
            {
                ActiveFixFirstSlotCardFilter = Plugin.IsFirstSlotCardFilterLocallyEnabled;
                return ActiveFixFirstSlotCardFilter;
            }

            if (PhotonNetwork.CurrentRoom.CustomProperties != null &&
                PhotonNetwork.CurrentRoom.CustomProperties.TryGetValue(PropFixSlot1Filter, out object fixObj) &&
                fixObj is bool b)
            {
                ActiveFixFirstSlotCardFilter = b;
            }
            return ActiveFixFirstSlotCardFilter;
        }

        internal static int CurrentVoteEpoch;
        internal static int RemoteVoteEpoch = -1;
        internal static int RemoteVote = VoteNone;

        internal static void EnsureSubscribed()
        {
            if (_subscribed) return;
            try
            {
                if (PhotonNetwork.NetworkingClient != null)
                {
                    PhotonNetwork.NetworkingClient.EventReceived += OnEventReceived;
                    _subscribed = true;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"Could not subscribe to Photon EventReceived yet: {ex.Message}");
            }
        }

        internal static void ResetMatchVoteState()
        {
            CurrentVoteEpoch = 0;
            RemoteVoteEpoch = -1;
            RemoteVote = VoteNone;
            CachedHostRoundsToWin = -1;
        }

        internal static void PublishHostRules(GM_ArmsRace gm)
        {
            EnsureSubscribed();
            ActiveInitRounds = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
            ActiveExtraRounds = Mathf.Clamp(Plugin.ExtraRoundsPerContinue.Value, 1, 50);
            ActiveFixFirstSlotCardFilter = Plugin.IsFirstSlotCardFilterLocallyEnabled;
            int targetRounds = gm != null ? Mathf.Max(1, gm.roundsToWinGame) : ActiveInitRounds;
            CachedHostRoundsToWin = targetRounds;

            if (PhotonNetwork.OfflineMode || !PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom == null)
            {
                return;
            }

            try
            {
                var props = new PhotonHashtable
                {
                    { PropInitRounds, ActiveInitRounds },
                    { PropExtraRounds, ActiveExtraRounds },
                    { PropRoundsToWin, targetRounds },
                    { PropFixSlot1Filter, ActiveFixFirstSlotCardFilter }
                };
                PhotonNetwork.CurrentRoom.SetCustomProperties(props);

                var opts = new RaiseEventOptions { Receivers = ReceiverGroup.Others };
                PhotonNetwork.RaiseEvent(
                    EventSyncRules,
                    new int[] { ActiveInitRounds, ActiveExtraRounds, targetRounds, ActiveFixFirstSlotCardFilter ? 1 : 0 },
                    opts,
                    SendOptions.SendReliable);

                Plugin.Log?.LogInfo($"[HostSync] Published host rules: Initial={ActiveInitRounds}, +{ActiveExtraRounds}/continue, Target={targetRounds}, FixSlot1Filter={ActiveFixFirstSlotCardFilter}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[HostSync] Failed publishing host rules: {ex.Message}");
            }
        }

        internal static void SyncRulesFromHost(GM_ArmsRace gm)
        {
            EnsureSubscribed();
            if (PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient)
            {
                ActiveInitRounds = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
                ActiveExtraRounds = Mathf.Clamp(Plugin.ExtraRoundsPerContinue.Value, 1, 50);
                ActiveFixFirstSlotCardFilter = Plugin.IsFirstSlotCardFilterLocallyEnabled;
                return;
            }

            int hostInit = ActiveInitRounds;
            int hostExtra = ActiveExtraRounds;
            int hostTarget = CachedHostRoundsToWin;
            bool foundRoomProps = false;

            if (PhotonNetwork.CurrentRoom != null && PhotonNetwork.CurrentRoom.CustomProperties != null)
            {
                PhotonHashtable props = PhotonNetwork.CurrentRoom.CustomProperties;
                if (props.TryGetValue(PropInitRounds, out object initObj) && initObj is int i)
                {
                    hostInit = Mathf.Clamp(i, 1, 50);
                    foundRoomProps = true;
                }
                if (props.TryGetValue(PropExtraRounds, out object extraObj) && extraObj is int e)
                {
                    hostExtra = Mathf.Clamp(e, 1, 50);
                    foundRoomProps = true;
                }
                if (props.TryGetValue(PropRoundsToWin, out object targetObj) && targetObj is int t)
                {
                    hostTarget = Mathf.Max(1, t);
                    foundRoomProps = true;
                }
                if (props.TryGetValue(PropFixSlot1Filter, out object fixObj) && fixObj is bool f)
                {
                    ActiveFixFirstSlotCardFilter = f;
                    foundRoomProps = true;
                }
            }

            ActiveInitRounds = hostInit;
            ActiveExtraRounds = hostExtra;

            if (gm != null && hostTarget > 0 && gm.roundsToWinGame != hostTarget)
            {
                Plugin.Log?.LogInfo($"[HostSync] Synced client roundsToWinGame {gm.roundsToWinGame} -> {hostTarget} (Host Initial={ActiveInitRounds}, +{ActiveExtraRounds}/continue, fromProps={foundRoomProps}).");
                gm.roundsToWinGame = hostTarget;
                if (UIHandler.instance != null)
                {
                    GmArmsRacePatches.InvokeSetNumberOfRounds(gm.roundsToWinGame);
                }
            }
        }

        internal static void SendContinueVote(int epoch, int vote)
        {
            EnsureSubscribed();
            if (PhotonNetwork.OfflineMode) return;
            try
            {
                var opts = new RaiseEventOptions { Receivers = ReceiverGroup.Others };
                PhotonNetwork.RaiseEvent(EventContinueVote, new int[] { epoch, vote }, opts, SendOptions.SendReliable);
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[VoteSync] Failed sending vote: {ex.Message}");
            }
        }

        private static void OnEventReceived(EventData eventData)
        {
            if (eventData == null) return;

            if (eventData.Code == EventSyncRules && eventData.CustomData is int[] rules && rules.Length >= 3)
            {
                if (!PhotonNetwork.IsMasterClient)
                {
                    ActiveInitRounds = Mathf.Clamp(rules[0], 1, 50);
                    ActiveExtraRounds = Mathf.Clamp(rules[1], 1, 50);
                    CachedHostRoundsToWin = Mathf.Max(1, rules[2]);
                    if (rules.Length >= 4)
                    {
                        ActiveFixFirstSlotCardFilter = rules[3] != 0;
                    }

                    if (GM_ArmsRace.instance != null && GM_ArmsRace.instance.roundsToWinGame != CachedHostRoundsToWin)
                    {
                        GM_ArmsRace.instance.roundsToWinGame = CachedHostRoundsToWin;
                        if (UIHandler.instance != null)
                        {
                            GmArmsRacePatches.InvokeSetNumberOfRounds(GM_ArmsRace.instance.roundsToWinGame);
                        }
                    }

                    Plugin.Log?.LogInfo($"[HostSync] Received host rules event: Initial={ActiveInitRounds}, +{ActiveExtraRounds}/continue, Target={CachedHostRoundsToWin}");
                }
            }
            else if (eventData.Code == EventContinueVote && eventData.CustomData is int[] voteData && voteData.Length >= 2)
            {
                int epoch = voteData[0];
                int vote = voteData[1];
                if (epoch >= RemoteVoteEpoch)
                {
                    RemoteVoteEpoch = epoch;
                    RemoteVote = vote;
                    Plugin.Log?.LogInfo($"[VoteSync] Received remote Continue vote: epoch={epoch}, vote={(vote == VoteContinue ? "YES" : "NO")}");
                }
            }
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
        private static bool _awaitingContinueVote;

        internal static void InvokeSetNumberOfRounds(int rounds)
        {
            if (UIHandler.instance != null)
            {
                SetNumberOfRoundsMethod?.Invoke(UIHandler.instance, new object[] { rounds });
            }
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "OnEnable")]
        [HarmonyPrefix]
        private static void OnEnablePrefix(GM_ArmsRace __instance)
        {
            if (!Plugin.Enabled.Value) return;
            PhotonSync.EnsureSubscribed();
            PhotonSync.ResetMatchVoteState();
            ContinueCount = 0;
            _awaitingContinueVote = false;

            if (PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient)
            {
                __instance.roundsToWinGame = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
                PhotonSync.PublishHostRules(__instance);
            }
            else
            {
                __instance.roundsToWinGame = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
                PhotonSync.SyncRulesFromHost(__instance);
            }

            WaitingForOtherPlayerField?.SetValue(__instance, true);
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "StartGame")]
        [HarmonyPrefix]
        private static void StartGamePrefix(GM_ArmsRace __instance)
        {
            if (!Plugin.Enabled.Value) return;
            if (PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient)
            {
                PhotonSync.PublishHostRules(__instance);
            }
            else
            {
                PhotonSync.SyncRulesFromHost(__instance);
            }
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "RPCA_NextRound")]
        [HarmonyPrefix]
        private static void RpcaNextRoundPrefix(GM_ArmsRace __instance)
        {
            if (!Plugin.Enabled.Value) return;
            // Always ensure the connecting client evaluates round-win vs game-over using the Host's roundsToWinGame!
            if (!PhotonNetwork.OfflineMode && !PhotonNetwork.IsMasterClient)
            {
                PhotonSync.SyncRulesFromHost(__instance);
            }
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "ResetMatch")]
        [HarmonyPostfix]
        private static void ResetMatchPostfix(GM_ArmsRace __instance)
        {
            if (!Plugin.Enabled.Value) return;
            PhotonSync.ResetMatchVoteState();
            ContinueCount = 0;
            _awaitingContinueVote = false;

            if (PhotonNetwork.OfflineMode || PhotonNetwork.IsMasterClient)
            {
                __instance.roundsToWinGame = Mathf.Clamp(Plugin.InitialRoundsToWin.Value, 1, 50);
                PhotonSync.PublishHostRules(__instance);
            }
            else
            {
                PhotonSync.SyncRulesFromHost(__instance);
                __instance.roundsToWinGame = PhotonSync.ActiveInitRounds;
            }

            InvokeSetNumberOfRounds(__instance.roundsToWinGame);
        }

        [HarmonyPatch(typeof(GM_ArmsRace), "RPCA_PlayAgain")]
        [HarmonyPostfix]
        private static void RpcaPlayAgainPostfix()
        {
            // Fallback compatibility if a remote peer is running v1.0.0 (which only sent RPCA_PlayAgain for Continue YES).
            if (_awaitingContinueVote && PhotonSync.RemoteVoteEpoch < PhotonSync.CurrentVoteEpoch)
            {
                PhotonSync.RemoteVoteEpoch = PhotonSync.CurrentVoteEpoch;
                PhotonSync.RemoteVote = PhotonSync.VoteContinue;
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
            PhotonSync.CurrentVoteEpoch++;
            int epoch = PhotonSync.CurrentVoteEpoch;
            _awaitingContinueVote = true;

            if (!PhotonNetwork.OfflineMode && PhotonNetwork.IsMasterClient)
            {
                PhotonSync.PublishHostRules(gm);
            }
            else if (!PhotonNetwork.OfflineMode)
            {
                PhotonSync.SyncRulesFromHost(gm);
            }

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
            ShowSyncedContinuePrompt(gm, winningTeamID, epoch);
        }

        private static void ShowSyncedContinuePrompt(GM_ArmsRace gm, int winningTeamID, int epoch)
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

            if (UIHandler.instance != null && UIHandler.instance.popUpHandler != null)
            {
                PopUpCurrentYesNoField?.SetValue(UIHandler.instance.popUpHandler, PopUpHandler.YesNo.Yes);
            }

            Player pickingPlayer = GetFirstPlayerInTeamMethod?.Invoke(PlayerManager.instance, new object[] { winningTeamID }) as Player;
            Action<PopUpHandler.YesNo> callback = yesNo => OnContinueDecision(gm, winningTeamID, epoch, yesNo);
            DisplayYesNoLoopMethod?.Invoke(UIHandler.instance, new object[] { pickingPlayer, callback });

            // Intentionally do NOT call MapManager.instance.LoadNextLevel() here;
            // RoundOver -> RoundTransition already calls LoadNextLevel() once.
        }

        private static void OnContinueDecision(GM_ArmsRace gm, int winningTeamID, int epoch, PopUpHandler.YesNo yesNo)
        {
            int localVote = yesNo == PopUpHandler.YesNo.Yes ? PhotonSync.VoteContinue : PhotonSync.VoteDecline;
            gm.StartCoroutine(IDoSyncedContinueOrRematch(gm, winningTeamID, epoch, localVote));
        }

        private static IEnumerator IDoSyncedContinueOrRematch(GM_ArmsRace gm, int winningTeamID, int epoch, int localVote)
        {
            // Yield 1 frame FIRST so PopUpHandler.DonePicking() finishes clearing isPicking/playerInputs cleanly.
            yield return null;

            bool bothAgreedContinue = (localVote == PhotonSync.VoteContinue);

            if (!PhotonNetwork.OfflineMode)
            {
                // Broadcast our Continue vote (YES=1, NO=2) reliably via Photon RaiseEvent.
                PhotonSync.SendContinueVote(epoch, localVote);
                if (localVote == PhotonSync.VoteContinue)
                {
                    // Also send legacy RPCA_PlayAgain only on YES for compatibility with v1.0.0 peers.
                    PhotonView pv = gm.GetComponent<PhotonView>();
                    if (pv != null)
                    {
                        pv.RPC("RPCA_PlayAgain", RpcTarget.Others);
                    }
                }

                var waitingLoc = LocalizedWaitingField?.GetValue(gm) as LocalizedString;
                if (waitingLoc != null)
                {
                    UIHandler.instance.DisplayScreenTextLoop(waitingLoc);
                }

                float elapsed = 0f;
                float timeout = Mathf.Max(5f, Plugin.OnlineSyncTimeoutSeconds.Value);
                while (PhotonSync.RemoteVoteEpoch < epoch || PhotonSync.RemoteVote == PhotonSync.VoteNone)
                {
                    elapsed += Time.unscaledDeltaTime;
                    if (elapsed > timeout)
                    {
                        _awaitingContinueVote = false;
                        Plugin.Log.LogWarning($"Continue vote sync timed out after {timeout:0}s; returning to menu.");
                        UIHandler.instance.StopScreenTextLoop();
                        DoRestartMethod?.Invoke(gm, null);
                        yield break;
                    }
                    yield return null;
                }

                int remoteVote = PhotonSync.RemoteVote;
                bothAgreedContinue = (localVote == PhotonSync.VoteContinue && remoteVote == PhotonSync.VoteContinue);
            }

            _awaitingContinueVote = false;
            UIHandler.instance.StopScreenTextLoop();

            if (!bothAgreedContinue)
            {
                // Either player declined Continue -> transition BOTH players cleanly into the Rematch? prompt!
                if (Plugin.OfferRematchOnDecline.Value && GameOverRematchMethod != null)
                {
                    // Re-arm waitingForOtherPlayer cleanly for vanilla IDoRematch()'s RPCA_PlayAgain handshake!
                    WaitingForOtherPlayerField?.SetValue(gm, true);
                    if (UIHandler.instance != null && UIHandler.instance.popUpHandler != null)
                    {
                        PopUpCurrentYesNoField?.SetValue(UIHandler.instance.popUpHandler, PopUpHandler.YesNo.Yes);
                    }
                    yield return null;
                    Plugin.Log.LogInfo("Continue declined -> transitioning to synced Rematch prompt.");
                    GameOverRematchMethod.Invoke(gm, new object[] { winningTeamID });
                }
                else
                {
                    DoRestartMethod?.Invoke(gm, null);
                }
                yield break;
            }

            // BOTH players chose Continue! Use the HOST's ExtraRoundsPerContinue!
            if (!PhotonNetwork.OfflineMode && !PhotonNetwork.IsMasterClient)
            {
                PhotonSync.SyncRulesFromHost(gm);
            }
            int addRounds = Mathf.Clamp(PhotonSync.ActiveExtraRounds, 1, 50);

            ContinueCount++;
            gm.roundsToWinGame += addRounds;
            WaitingForOtherPlayerField?.SetValue(gm, true);

            if (!PhotonNetwork.OfflineMode && PhotonNetwork.IsMasterClient)
            {
                PhotonSync.PublishHostRules(gm);
            }

            Plugin.Log.LogInfo(
                $"Continue #{ContinueCount} accepted! roundsToWinGame -> {gm.roundsToWinGame} (+{addRounds} host step, score {gm.p1Rounds}-{gm.p2Rounds}, cards preserved).");

            InvokeSetNumberOfRounds(gm.roundsToWinGame);
            UIHandler.instance.ShowRoundCounterSmall(gm.p1Rounds, gm.p2Rounds, 0, 0);

            // Disable player simulation before RoundOver -> RoundTransition hides/teleports players during card pick.
            if (PlayerManager.instance != null)
            {
                PlayerManager.instance.SetPlayersSimulated(false);
            }

            int winTeam = CurrentWinningTeamField != null ? (int)CurrentWinningTeamField.GetValue(gm) : winningTeamID;
            int loseTeam = PlayerManager.instance.GetOtherTeam(winTeam);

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
                    pip.localScale = displayedRounds > i
                        ? Vector3.one * baseScale
                        : Vector3.one * (baseScale * 0.55f);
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

    /// <summary>
    /// Fixes connecting-client level phase-through on newly loaded maps:
    /// 1. Tracks ALL entering MapTransition pieces (vanilla sets MapTransition.isTransitioning = false when the FIRST piece finishes).
    /// 2. Re-enables all Collider2D components (including child colliders) when pieces finish entering.
    /// 3. Holds players at spawn (kinematic, zero velocity, stale SyncPlayerMovement cleared) until every piece has finished
    ///    entering and Physics2D.SyncTransforms() has run, then releases simulation cleanly.
    /// 4. Fixes vanilla MapManager.OnLevelFinishedLoading assigning map.levelID before updating currentLevelID.
    /// </summary>
    internal static class LevelSpawnCollisionFixPatches
    {
        private static readonly MethodInfo ToggleMethod = AccessTools.Method(typeof(MapTransition), "Toggle");
        private static readonly MethodInfo IgnoreWallMethod = AccessTools.Method(typeof(PlayerCollision), "IgnoreWallForFrames");
        private static readonly FieldInfo PvSimulatedField = AccessTools.Field(typeof(PlayerVelocity), "simulated");
        private static readonly FieldInfo PvKinematicField = AccessTools.Field(typeof(PlayerVelocity), "isKinematic");
        private static readonly FieldInfo PvVelocityField = AccessTools.Field(typeof(PlayerVelocity), "velocity");
        private static readonly FieldInfo SyncPackagesField = AccessTools.Field(typeof(SyncPlayerMovement), "syncPackages");

        private static int _activeEnterPieces;
        private static float _enterTransitionStartTime;
        private static bool _inEnterCall;

        internal static bool IsMapStillEntering =>
            _activeEnterPieces > 0 && (Time.unscaledTime - _enterTransitionStartTime) < 2.5f;

        [HarmonyPatch(typeof(MapTransition), "Enter")]
        [HarmonyPrefix]
        private static void MapTransitionEnterPrefix()
        {
            if (!Plugin.FixClientLevelPhaseThrough.Value) return;
            _activeEnterPieces = 0;
            _enterTransitionStartTime = Time.unscaledTime;
            _inEnterCall = true;
        }

        [HarmonyPatch(typeof(MapTransition), "Enter")]
        [HarmonyFinalizer]
        private static void MapTransitionEnterFinalizer()
        {
            _inEnterCall = false;
        }

        [HarmonyPatch(typeof(MapTransition), "Move")]
        [HarmonyPrefix]
        private static bool MapTransitionMovePrefix(
            MapTransition __instance,
            GameObject target,
            Vector3 distance,
            Map targetMap,
            ref IEnumerator __result)
        {
            if (!Plugin.FixClientLevelPhaseThrough.Value || !_inEnterCall) return true;

            _activeEnterPieces++;
            __result = TrackedEnterMove(__instance, target, distance, targetMap);
            return false;
        }

        private static IEnumerator TrackedEnterMove(MapTransition mt, GameObject target, Vector3 distance, Map targetMap)
        {
            MapTransition.isTransitioning = true;
            if (mt.borderObject != null) mt.borderObject.SetActive(false);

            try
            {
                const float maxRandomDelay = 0.25f;
                float randomDelay = UnityEngine.Random.Range(0f, maxRandomDelay);
                yield return new WaitForSecondsRealtime(randomDelay);

                if (target != null)
                {
                    Vector3 startPos = target.transform.position;
                    float duration = mt.curve != null && mt.curve.keys.Length > 0
                        ? mt.curve.keys[mt.curve.keys.Length - 1].time
                        : 0.4f;
                    float elapsed = 0f;
                    while (elapsed < duration && target != null)
                    {
                        elapsed += Time.unscaledDeltaTime;
                        target.transform.position = startPos + distance * mt.curve.Evaluate(elapsed);
                        yield return null;
                    }

                    if (target != null)
                    {
                        target.transform.position = startPos + distance;
                        ToggleMethod?.Invoke(mt, new object[] { target, true });
                    }
                }

                yield return new WaitForSecondsRealtime(maxRandomDelay - randomDelay);
                if (targetMap != null)
                {
                    targetMap.hasEntered = true;
                }
            }
            finally
            {
                _activeEnterPieces = Mathf.Max(0, _activeEnterPieces - 1);
                if (_activeEnterPieces == 0)
                {
                    Physics2D.SyncTransforms();
                    MapTransition.isTransitioning = false;
                    if (mt.borderObject != null) mt.borderObject.SetActive(true);
                }
            }
        }

        [HarmonyPatch(typeof(PlayerManager), "Move")]
        [HarmonyPrefix]
        private static bool PlayerManagerMovePrefix(
            PlayerManager __instance,
            PlayerVelocity player,
            Vector3 targetPos,
            ref IEnumerator __result)
        {
            if (!Plugin.FixClientLevelPhaseThrough.Value) return true;
            __result = SafePlayerMove(__instance, player, targetPos);
            return false;
        }

        private static IEnumerator SafePlayerMove(PlayerManager pm, PlayerVelocity player, Vector3 targetPos)
        {
            if (player == null) yield break;

            Player pComp = player.GetComponent<Player>();
            if (pComp != null) pComp.data.isPlaying = false;
            PvSimulatedField?.SetValue(player, false);
            PvKinematicField?.SetValue(player, true);
            PvVelocityField?.SetValue(player, Vector2.zero);

            ClearStaleSyncPackages(player);

            Vector3 distance = targetPos - player.transform.position;
            Vector3 startPos = player.transform.position;
            PlayerCollision col = player.GetComponent<PlayerCollision>();
            float duration = pm.playerMoveCurve != null && pm.playerMoveCurve.keys.Length > 0
                ? pm.playerMoveCurve.keys[pm.playerMoveCurve.keys.Length - 1].time
                : 0.4f;

            float elapsed = 0f;
            while (elapsed < duration && player != null)
            {
                if (col != null) IgnoreWallMethod?.Invoke(col, new object[] { 2 });
                elapsed += Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.02f);
                player.transform.position = startPos + distance * pm.playerMoveCurve.Evaluate(elapsed);
                yield return null;
            }

            if (player == null) yield break;

            // Vanilla 10-frame settle hold PLUS wait until ALL entering map colliders have finished sliding in!
            int frames = 0;
            float waitGuard = 0f;
            while (player != null && (frames < 10 || ((IsMapStillEntering || MapTransition.isTransitioning) && waitGuard < 2.5f)))
            {
                player.transform.position = targetPos;
                PvVelocityField?.SetValue(player, Vector2.zero);
                frames++;
                waitGuard += Time.unscaledDeltaTime;
                yield return null;
            }

            if (player == null) yield break;

            // Force Physics2D to register every floor/wall collider at its settled position before releasing simulation.
            Physics2D.SyncTransforms();
            player.transform.position = targetPos;
            PvVelocityField?.SetValue(player, Vector2.zero);
            ClearStaleSyncPackages(player);

            PvSimulatedField?.SetValue(player, true);
            PvKinematicField?.SetValue(player, false);

            if (pComp != null)
            {
                pComp.data.isPlaying = true;
                pComp.data.healthHandler.Revive();
            }
            if (CardChoiceVisuals.instance != null)
            {
                CardChoiceVisuals.instance.Hide();
            }
        }

        private static void ClearStaleSyncPackages(PlayerVelocity player)
        {
            if (player == null || SyncPackagesField == null) return;
            SyncPlayerMovement sync = player.GetComponent<SyncPlayerMovement>();
            if (sync != null && SyncPackagesField.GetValue(sync) is IList list)
            {
                list.Clear();
            }
        }
    }

    /// <summary>
    /// Fixes interactive & moving platform hitboxes (`PhotonMapObject`, `MoveSequence`, `CodeAnimation`, `NetworkPhysicsObject`):
    /// 1. Keeps `Physics2D.autoSyncTransforms = true` (Unity 2019 behavior) so platforms moving `transform.position` in `Update()`
    ///    always move their `Collider2D` hitboxes in Physics2D before `PlayerCollision.FixedUpdate()` runs.
    /// 2. Ensures `Map.LoadedForAll()` recovers if `RPCA_ReportMapLoaded` raced, so `PhotonMapObject` platforms never stay stuck
    ///    as un-simulated (`Rigidbody2D.simulated = false`) ghost placeholders.
    /// 3. Activates any network-spawned `PhotonMapObject` that arrives after `Map.hasCalledReady` already fired.
    /// 4. Resolves deep-overlap collisions when a moving platform sweeps across a player's center (where vanilla `CircleCastAll`
    ///    returns `hit.point == playerPos`, producing `(0, 0)` normal and zero push-out).
    /// </summary>
    internal static class MovingPlatformHitboxPatches
    {
        private static readonly FieldInfo MapLevelIdField = AccessTools.Field(typeof(Map), "levelID");
        private static readonly FieldInfo MapHasCalledReadyField = AccessTools.Field(typeof(Map), "hasCalledReady");
        private static readonly FieldInfo OtherLoadedLevelField = AccessTools.Field(typeof(MapManager), "otherPlayersMostRecentlyLoadedLevel");

        private static readonly FieldInfo PmoMapField = AccessTools.Field(typeof(PhotonMapObject), "map");
        private static readonly FieldInfo PmoPhotonSpawnedField = AccessTools.Field(typeof(PhotonMapObject), "photonSpawned");
        private static readonly MethodInfo PmoGoMethod = AccessTools.Method(typeof(PhotonMapObject), "Go");

        private static readonly FieldInfo PcCirColField = AccessTools.Field(typeof(PlayerCollision), "cirCol");
        private static readonly FieldInfo PcVelField = AccessTools.Field(typeof(PlayerCollision), "vel");
        private static readonly FieldInfo PcDataField = AccessTools.Field(typeof(PlayerCollision), "data");
        private static readonly FieldInfo PvSimulatedField = AccessTools.Field(typeof(PlayerVelocity), "simulated");
        private static readonly FieldInfo PvKinematicField = AccessTools.Field(typeof(PlayerVelocity), "isKinematic");
        private static readonly FieldInfo PvVelocityField = AccessTools.Field(typeof(PlayerVelocity), "velocity");

        private static readonly Dictionary<int, float> EnteredTimestamps = new Dictionary<int, float>();
        private static readonly Collider2D[] OverlapBuffer = new Collider2D[16];

        internal static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (Plugin.FixMovingPlatformHitboxes.Value)
            {
                Physics2D.autoSyncTransforms = true;
            }
        }

        [HarmonyPatch(typeof(Map), "Update")]
        [HarmonyPrefix]
        private static void MapUpdatePrefix(Map __instance)
        {
            if (!Plugin.FixMovingPlatformHitboxes.Value || PhotonNetwork.OfflineMode || MapManager.instance == null)
            {
                return;
            }

            if (!__instance.hasEntered) return;

            bool alreadyReady = MapHasCalledReadyField != null && (bool)MapHasCalledReadyField.GetValue(__instance);
            if (alreadyReady)
            {
                EnteredTimestamps.Remove(__instance.GetInstanceID());
                return;
            }

            int mapLevelId = MapLevelIdField != null ? (int)MapLevelIdField.GetValue(__instance) : -1;
            int otherLoaded = OtherLoadedLevelField != null ? (int)OtherLoadedLevelField.GetValue(MapManager.instance) : -1;
            if (otherLoaded == mapLevelId)
            {
                EnteredTimestamps.Remove(__instance.GetInstanceID());
                return;
            }

            int id = __instance.GetInstanceID();
            if (!EnteredTimestamps.TryGetValue(id, out float enteredAt))
            {
                EnteredTimestamps[id] = Time.unscaledTime;
                return;
            }

            // If RPCA_ReportMapLoaded raced or mismatched for >1.25s after map entry, unblock LoadedForAll()
            // so PhotonMapObject platforms spawn and turn on Rigidbody2D.simulated = true!
            if (Time.unscaledTime - enteredAt > 1.25f)
            {
                OtherLoadedLevelField?.SetValue(MapManager.instance, mapLevelId);
                EnteredTimestamps.Remove(id);
                Plugin.Log?.LogInfo($"[PlatformFix] Reconciled Map.LoadedForAll() for levelID={mapLevelId} so interactive platforms activate.");
            }
        }

        [HarmonyPatch(typeof(PhotonMapObject), "Start")]
        [HarmonyPostfix]
        private static void PhotonMapObjectStartPostfix(PhotonMapObject __instance)
        {
            if (!Plugin.FixMovingPlatformHitboxes.Value || __instance == null) return;

            bool isPhotonSpawned = PmoPhotonSpawnedField != null && (bool)PmoPhotonSpawnedField.GetValue(__instance);
            if (!isPhotonSpawned) return;

            Map map = PmoMapField?.GetValue(__instance) as Map;
            if (map == null) return;

            bool mapAlreadyReady = MapHasCalledReadyField != null && (bool)MapHasCalledReadyField.GetValue(map);
            if (mapAlreadyReady)
            {
                // Map.StartMatch() already fired before this network platform arrived; invoke Go() immediately so rig.simulated = true!
                PmoGoMethod?.Invoke(__instance, null);
                Plugin.Log?.LogInfo($"[PlatformFix] Activated late-arriving PhotonMapObject '{__instance.name}'.");
            }
        }

        [HarmonyPatch(typeof(PlayerCollision), "FixedUpdate")]
        [HarmonyPostfix]
        private static void PlayerCollisionFixedUpdatePostfix(PlayerCollision __instance)
        {
            if (!Plugin.FixMovingPlatformHitboxes.Value || __instance == null) return;

            var cirCol = PcCirColField?.GetValue(__instance) as CircleCollider2D;
            var vel = PcVelField?.GetValue(__instance) as PlayerVelocity;
            if (cirCol == null || vel == null) return;

            bool simulated = PvSimulatedField == null || (bool)PvSimulatedField.GetValue(vel);
            bool isKinematic = PvKinematicField != null && (bool)PvKinematicField.GetValue(vel);
            if (!simulated && isKinematic) return;

            Vector2 pos = __instance.transform.position;
            float radius = cirCol.radius * Mathf.Abs(__instance.transform.localScale.x);
            int count = Physics2D.OverlapCircleNonAlloc(pos, radius, OverlapBuffer, __instance.mask);

            for (int i = 0; i < count; i++)
            {
                Collider2D hitCol = OverlapBuffer[i];
                if (hitCol == null || hitCol.isTrigger || hitCol.transform.root == __instance.transform.root)
                {
                    continue;
                }

                // Vanilla CircleCastAll(pos, r, 0, 0) fails ONLY when pos is already inside hitCol (yielding point == pos -> zero normal).
                if (!hitCol.OverlapPoint(pos))
                {
                    continue;
                }

                ColliderDistance2D dist = Physics2D.Distance(cirCol, hitCol);
                if (!dist.isValid || !dist.isOverlapped)
                {
                    continue;
                }

                // pointB - pointA is the exact minimum translation vector separating cirCol out of hitCol.
                Vector2 separation = dist.pointB - dist.pointA;
                float sepMag = separation.magnitude;
                if (sepMag <= 0.0001f)
                {
                    continue;
                }

                Vector2 pushDir = separation / sepMag;
                float clampedDepth = Mathf.Clamp(sepMag, 0f, 4f);
                vel.transform.position += (Vector3)(pushDir * clampedDepth);

                if (PcDataField?.GetValue(__instance) is CharacterData data)
                {
                    NetworkPhysicsObject netObj = hitCol.GetComponent<NetworkPhysicsObject>();
                    if (netObj != null)
                    {
                        netObj.Push(data);
                    }
                }

                if (PvVelocityField != null)
                {
                    Vector2 curVel = (Vector2)PvVelocityField.GetValue(vel);
                    float intoSurface = Vector2.Dot(curVel, -pushDir);
                    if (intoSurface > 0f)
                    {
                        curVel += pushDir * intoSurface;
                    }
                    curVel += pushDir * clampedDepth * 8f * TimeHandler.timeScale;
                    PvVelocityField.SetValue(vel, curVel);
                }

                pos = __instance.transform.position;
            }
        }
    }

    /// <summary>
    /// Fixes vanilla CardChoice.SpawnUniqueCard skipping allowMultiple, blacklistedCategories, and lockGunToDefault
    /// checks on slot 0 (when spawnedCards.Count == 0), eliminates redundant per-slot owned-card re-checks,
    /// and replaces unbounded recursion with a safe retry cap so long infinite-continue games never stack-overflow.
    /// </summary>
    internal static class CardChoiceSlot1FilterPatches
    {
        private const int MaxSpawnAttempts = 64;

        private static readonly FieldInfo SpawnedCardsField = AccessTools.Field(typeof(CardChoice), "spawnedCards");
        private static readonly FieldInfo PickerTypeField = AccessTools.Field(typeof(CardChoice), "pickerType");
        private static readonly MethodInfo GetRandomCardMethod = AccessTools.Method(typeof(CardChoice), "GetRandomCard");
        private static readonly MethodInfo SpawnMethod = AccessTools.Method(
            typeof(CardChoice),
            "Spawn",
            new[] { typeof(GameObject), typeof(Vector3), typeof(Quaternion) });

        [HarmonyPatch(typeof(CardChoice), "SpawnUniqueCard")]
        [HarmonyPrefix]
        private static bool SpawnUniqueCardPrefix(CardChoice __instance, Vector3 pos, Quaternion rot, ref GameObject __result)
        {
            if (!PhotonSync.IsEffectiveFirstSlotCardFilterEnabled() || __instance == null)
            {
                return true;
            }

            if (SpawnedCardsField == null || GetRandomCardMethod == null || SpawnMethod == null)
            {
                return true;
            }

            var spawnedCards = SpawnedCardsField.GetValue(__instance) as List<GameObject>;
            PickerType pickerType = PickerTypeField != null ? (PickerType)PickerTypeField.GetValue(__instance) : PickerType.Team;

            Player player = null;
            if (__instance.pickrID != -1 && PlayerManager.instance != null)
            {
                if (pickerType == PickerType.Team)
                {
                    Player[] teamPlayers = PlayerManager.instance.GetPlayersInTeam(__instance.pickrID);
                    if (teamPlayers != null && teamPlayers.Length > 0)
                    {
                        player = teamPlayers[0];
                    }
                }
                else if (__instance.pickrID >= 0 && __instance.pickrID < PlayerManager.instance.players.Count)
                {
                    player = PlayerManager.instance.players[__instance.pickrID];
                }
            }

            Gun playerGun = null;
            List<CardInfo> ownedCards = null;
            if (player != null && player.data != null)
            {
                Holding holding = player.data.GetComponent<Holding>();
                if (holding != null && holding.holdable != null)
                {
                    playerGun = holding.holdable.GetComponent<Gun>();
                }
                ownedCards = player.data.currentCards;
            }

            GameObject chosenCard = null;
            GameObject fallbackCard = null;

            for (int attempt = 0; attempt < MaxSpawnAttempts; attempt++)
            {
                GameObject randomCard = GetRandomCardMethod.Invoke(__instance, null) as GameObject;
                if (randomCard == null)
                {
                    continue;
                }
                fallbackCard = randomCard;

                CardInfo candidate = randomCard.GetComponent<CardInfo>();
                if (candidate == null)
                {
                    chosenCard = randomCard;
                    break;
                }

                bool rejected = false;

                // 1. Check against already-spawned cards in this hand
                if (spawnedCards != null)
                {
                    for (int i = 0; i < spawnedCards.Count; i++)
                    {
                        if (spawnedCards[i] == null) continue;
                        CardInfo existing = spawnedCards[i].GetComponent<CardInfo>();
                        if (existing != null && existing.sourceCard == candidate)
                        {
                            rejected = true;
                            break;
                        }
                    }
                }

                // 2. Check player-owned constraints ONCE per attempt (including slot 0!)
                if (!rejected && __instance.pickrID != -1)
                {
                    if (playerGun != null && playerGun.lockGunToDefault)
                    {
                        Gun candidateGun = randomCard.GetComponent<Gun>();
                        if (candidateGun != null && candidateGun.lockGunToDefault)
                        {
                            rejected = true;
                        }
                    }

                    if (!rejected && ownedCards != null)
                    {
                        for (int j = 0; j < ownedCards.Count; j++)
                        {
                            CardInfo owned = ownedCards[j];
                            if (owned == null) continue;

                            if (!owned.allowMultiple && candidate.name == owned.name)
                            {
                                rejected = true;
                                break;
                            }

                            if (owned.blacklistedCategories != null && candidate.categories != null)
                            {
                                for (int k = 0; k < owned.blacklistedCategories.Length; k++)
                                {
                                    for (int l = 0; l < candidate.categories.Length; l++)
                                    {
                                        if (candidate.categories[l] == owned.blacklistedCategories[k])
                                        {
                                            rejected = true;
                                            break;
                                        }
                                    }
                                    if (rejected) break;
                                }
                            }

                            if (rejected) break;
                        }
                    }
                }

                if (!rejected)
                {
                    chosenCard = randomCard;
                    break;
                }
            }

            if (chosenCard == null)
            {
                chosenCard = fallbackCard;
                if (chosenCard == null)
                {
                    return true;
                }
                Plugin.Log?.LogWarning($"[Slot1FilterFix] Reached {MaxSpawnAttempts} retries drawing unique card for player {__instance.pickrID}; using fallback '{chosenCard.name}'.");
            }

            GameObject obj = SpawnMethod.Invoke(__instance, new object[] { chosenCard, pos, rot }) as GameObject;
            if (obj != null)
            {
                CardInfo spawnedInfo = obj.GetComponent<CardInfo>();
                if (spawnedInfo != null)
                {
                    spawnedInfo.sourceCard = chosenCard.GetComponent<CardInfo>();
                }
                DamagableEvent dmgEvent = obj.GetComponentInChildren<DamagableEvent>();
                if (dmgEvent != null)
                {
                    Collider2D col = dmgEvent.GetComponent<Collider2D>();
                    if (col != null)
                    {
                        col.enabled = false;
                    }
                }
            }

            __result = obj;
            return false;
        }
    }
}
