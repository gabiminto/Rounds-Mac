using System;
using UnityEngine;

namespace RoundsScriptedBot
{
    public enum BotStyle
    {
        TacticalDuelist,
        MobilityStriker
    }

    public enum TacticalIntent
    {
        Recover,
        TakeCoverReload,
        PeekBait,
        Engage,
        FlankHighGround,
        KiteSpace,
        DivePunish
    }

    public static class BotStyleHelper
    {
        public static BotStyle Parse(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return BotStyle.TacticalDuelist;

            string trimmed = raw.Trim();
            if (string.Equals(trimmed, "MobilityStriker", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Mobility Striker", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "Rusher", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "AerialKiter", StringComparison.OrdinalIgnoreCase))
            {
                return BotStyle.MobilityStriker;
            }

            return BotStyle.TacticalDuelist;
        }

        public static string ToConfigKey(BotStyle style)
        {
            return style == BotStyle.MobilityStriker ? "MobilityStriker" : "TacticalDuelist";
        }

        public static string ToDisplayName(BotStyle style)
        {
            return style == BotStyle.MobilityStriker ? "Mobility Striker" : "Tactical Duelist";
        }

        public static string Describe(BotStyle style)
        {
            return style == BotStyle.MobilityStriker
                ? "Fast vertical acrobat: chains wall-jumps, boundary shield-bounces, and aggressive reload dives."
                : "Disciplined corner-fighter: holds high ground, jiggle-peeks cover, baits blocks, and banks shots.";
        }
    }

    internal struct LocomotionGoal
    {
        public Vector2 TargetPosSim;
        public float ArrivalDeadband;
        public bool AllowGapJump;
        public bool WantClimb;
        public bool WantFastFall;
        public bool ActiveReloadEvasion;
        public bool AllowMobilityBounce;
        public int UrgentDodgeDirX;
        public int UrgentDodgeVertical;
    }

    internal struct LocomotionOutput
    {
        public float MoveX;
        public float MoveY;
        public bool JumpWasPressed;
        public bool JumpIsPressed;
        public bool Tier1OverrideActive;
        public bool WantShieldBounce;
        public string SurvivalReason;
    }

    internal struct CombatOutput
    {
        public Vector2 AimDirUnity;
        public bool ShootWasPressed;
        public bool ShootIsPressed;
        public bool ShootWasReleased;
        public bool ShieldWasPressed;
        public int UrgentDodgeDirX;
        public int UrgentDodgeVertical;
        public bool HasCleanShot;
        public bool UsingBankShot;
        public bool WaitingOnProbeBait;
    }

    internal static class GeneralInputWriter
    {
        public static bool CanRunActiveCombat(Player bot, Player opp, GeneralInput input)
        {
            if (bot == null || opp == null || input == null)
                return false;

            if (GameManager.lockInput || input.stunnedInput)
                return false;

            CharacterData bd = bot.data;
            CharacterData od = opp.data;
            if (bd == null || od == null)
                return false;

            return bd.isPlaying && !bd.dead && !bd.isStunned && !od.dead;
        }

        public static void SuppressEdgePulsesOnPause(GeneralInput input)
        {
            if (input == null)
                return;

            input.jumpWasPressed = false;
            input.shootWasPressed = false;
            input.shootWasReleased = false;
            input.shieldWasPressed = false;
            input.acceptWasPressed = false;
        }

        public static void WriteNeutral(GeneralInput input)
        {
            if (input == null)
                return;

            bool wasShooting = input.shootIsPressed;
            input.direction = Vector3.zero;
            input.jumpWasPressed = false;
            input.jumpIsPressed = false;
            input.shootWasPressed = false;
            input.shootIsPressed = false;
            input.shootWasReleased = wasShooting;
            input.shieldWasPressed = false;
            input.acceptWasPressed = false;
        }

        public static void WriteFrame(GeneralInput input, in LocomotionOutput loco, in CombatOutput combat)
        {
            float mx = Mathf.Abs(loco.MoveX) < 0.12f ? 0f : Mathf.Clamp(loco.MoveX, -1f, 1f);
            float my = Mathf.Abs(loco.MoveY) < 0.12f ? 0f : Mathf.Clamp(loco.MoveY, -1f, 1f);

            Vector3 dir = new Vector3(mx, -my, 0f);
            input.direction = dir;
            if (dir.sqrMagnitude > 0.02f)
                input.latestPressedDirection = dir.normalized;

            Vector2 aim = combat.AimDirUnity;
            if (aim.sqrMagnitude > 1e-5f)
            {
                Vector3 aim3 = new Vector3(aim.x, aim.y, 0f).normalized;
                input.lastAimDirection = input.aimDirection.sqrMagnitude > 1e-5f ? input.aimDirection : aim3;
                input.aimDirection = aim3;
            }

            input.jumpWasPressed = loco.JumpWasPressed;
            input.jumpIsPressed = loco.JumpIsPressed;

            if (input.silencedInput)
            {
                bool prevShoot = input.shootIsPressed;
                input.shootWasPressed = false;
                input.shootIsPressed = false;
                input.shootWasReleased = prevShoot;
                input.shieldWasPressed = false;
            }
            else
            {
                input.shootWasPressed = combat.ShootWasPressed;
                input.shootIsPressed = combat.ShootIsPressed;
                input.shootWasReleased = combat.ShootWasReleased;
                input.shieldWasPressed = combat.ShieldWasPressed;
            }

            input.acceptWasPressed = false;
        }
    }

    internal interface IBotBrain
    {
        BotStyle Style { get; }
        string DisplayName { get; }
        int ReactionDelayMs { get; }
        TacticalIntent ActiveIntent { get; }
        string StatusSummary { get; }

        void ResetRound();
        void StepAndInject(Player bot, Player opp, GeneralInput input, BotWorldSensor sensor, float dt);
    }
}
