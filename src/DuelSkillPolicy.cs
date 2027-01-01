namespace DuelLinksAccess
{
    /// <summary>
    /// Chosen path for triggering the local duelist's main skill.
    /// UI paths are preferred because they work uniformly in solo and PvP;
    /// direct engine dispatch is only safe when the local engine is not hollow.
    /// </summary>
    public enum SkillTriggerSource
    {
        None,
        HudSkillActivation,
        EmotionalCommandButton,
        EmotionalCommandMethod,
        EngineDirect,
    }

    /// <summary>
    /// Pure decision logic for selecting how to trigger the local player's
    /// main skill during a duel.
    /// </summary>
    public static class DuelSkillPolicy
    {
        // Engine.RunCommandType values that initiate a skill activation cutin
        // (matching RunEffectWorkerLog.LogRunCommand and RunEffectWorker2D.RunCommand).
        public const int RunCommandCutin = 0;
        public const int RunCommandCutin2 = 10;
        public const int RunCommandShiningDraw = 14;
        public const int RunCommandCutin3 = 22;

        /// <summary>
        /// Decodes a ViewType.RunCommand event into a skill activation.
        /// Skill cutin commands pack the skill ID in the lower 16 bits of
        /// param3 (param3 &amp; 0xFFFF), while bits 16..31 carry player seat and
        /// cutin/voice flags (for example, player 1 arrives as 0x10000 | skillId).
        /// </summary>
        public static bool TryDecodeRunCommandSkill(
            int param1,
            int param2,
            int param3,
            out int player,
            out int skillId)
        {
            player = -1;
            skillId = 0;

            if (param1 != 0 && param1 != 1)
                return false;

            if (param2 != RunCommandCutin
                && param2 != RunCommandCutin2
                && param2 != RunCommandShiningDraw
                && param2 != RunCommandCutin3)
            {
                return false;
            }

            int decodedSkillId = param3 & 0xFFFF;
            if (decodedSkillId <= 0)
                return false;

            player = param1;
            skillId = decodedSkillId;
            return true;
        }

        /// <summary>
        /// Whether any reliable signal indicates the local player's skill can
        /// currently be activated.
        /// </summary>
        public static bool IsLocallyActivatable(
            bool hudCanClick,
            bool emButtonReady,
            bool availableSignal,
            bool engineActivatable,
            bool isEngineHollow)
        {
            return hudCanClick
                || emButtonReady
                || availableSignal
                || (!isEngineHollow && engineActivatable);
        }

        /// <summary>
        /// Chooses the safest trigger path for the local player's main skill.
        /// Returns <see cref="SkillTriggerSource.None"/> while a skill cutscene
        /// or draw animation is already playing, or when no availability signal
        /// is active. While DrawOperationMultiDraw owns the Draw Phase, only
        /// <see cref="SkillTriggerSource.HudSkillActivation"/> is permitted so
        /// DrawOperationMultiDraw's callbacks stay synchronized.
        /// </summary>
        public static SkillTriggerSource ChooseTrigger(
            bool isSkillNow,
            bool hudCanClick,
            bool emButtonReady,
            bool emMethodAvailable,
            bool availableSignal,
            bool engineActivatable,
            bool isEngineHollow,
            bool inDrawOperation = false,
            bool drawInProgress = false)
        {
            if (isSkillNow || drawInProgress)
                return SkillTriggerSource.None;

            if (hudCanClick)
                return SkillTriggerSource.HudSkillActivation;

            if (inDrawOperation)
                return SkillTriggerSource.None;

            if (emButtonReady)
                return SkillTriggerSource.EmotionalCommandButton;

            bool engineReady = !isEngineHollow && engineActivatable;
            if (emMethodAvailable && (availableSignal || engineReady))
                return SkillTriggerSource.EmotionalCommandMethod;

            if (engineReady)
                return SkillTriggerSource.EngineDirect;

            return SkillTriggerSource.None;
        }
    }

    /// <summary>
    /// Tracks per-duel skill identity, local availability signals, and
    /// opponent skill privacy. Opponent skills are never exposed until the
    /// game actually activates/reveals them.
    /// </summary>
    public sealed class DuelSkillStateTracker
    {
        public int LocalSkillId { get; private set; }
        public bool LocalSkillAvailable { get; private set; }
        public int OpponentSkillId { get; private set; }
        public bool OpponentSkillRevealed { get; private set; }

        /// <summary>
        /// True only after the opponent has revealed a valid skill in this duel.
        /// </summary>
        public bool CanReadOpponentSkill =>
            OpponentSkillRevealed && OpponentSkillId > 0;

        public void SetLocalSkillId(int skillId)
        {
            if (skillId > 0)
                LocalSkillId = skillId;
        }

        /// <summary>
        /// Records a DuelClient.InvokeSetAvailableSkill signal. Never leaks
        /// opponent skill identity.
        /// </summary>
        public void OnAvailableSkill(int player, int skillId, int localPlayer)
        {
            if (player != localPlayer)
                return;

            LocalSkillAvailable = skillId > 0;
            if (skillId > 0)
                LocalSkillId = skillId;
        }

        public void ClearLocalAvailability()
        {
            LocalSkillAvailable = false;
        }

        /// <summary>
        /// Records a DuelClient.InvokeActivateSkill event. Returns true when
        /// the local player activated the skill, false for the opponent.
        /// </summary>
        public bool OnSkillActivated(int player, int skillId, int localPlayer)
        {
            if (player == localPlayer)
            {
                LocalSkillAvailable = false;
                if (skillId > 0)
                    LocalSkillId = skillId;
                return true;
            }

            if (skillId > 0)
            {
                OpponentSkillId = skillId;
                OpponentSkillRevealed = true;
            }
            return false;
        }

        public void Reset()
        {
            LocalSkillId = 0;
            LocalSkillAvailable = false;
            OpponentSkillId = 0;
            OpponentSkillRevealed = false;
        }
    }

    /// <summary>
    /// Tracks announcement and cooldown state for the two-step
    /// SkillDialogViewController confirmation flow.
    /// </summary>
    public sealed class SkillDialogActionPolicy
    {
        public const float CooldownSeconds = 0.5f;

        private float _cooldownUntil = float.NegativeInfinity;

        public bool IsAnnounced { get; private set; }

        public bool IsOnCooldown(float now) => now < _cooldownUntil;

        /// <summary>
        /// Returns true on the first eligible frame a visible skill dialog
        /// should be announced. Clears announced state when the dialog closes.
        /// </summary>
        public bool TryBeginAnnounce(bool dialogVisible, float now)
        {
            if (!dialogVisible)
            {
                IsAnnounced = false;
                return false;
            }

            if (IsOnCooldown(now) || IsAnnounced)
                return false;

            IsAnnounced = true;
            return true;
        }

        public bool ShouldHandle(bool dialogVisible, float now)
        {
            return dialogVisible && !IsOnCooldown(now);
        }

        /// <summary>
        /// Whether the confirm key (Enter/Space) may invoke Activate().
        /// </summary>
        public static bool CanConfirmActivation(
            bool hasActivateButton,
            bool activateButtonInteractable,
            bool alreadyActivated)
        {
            if (alreadyActivated)
                return false;

            return !hasActivateButton || activateButtonInteractable;
        }

        public void MarkCompleted(float now)
        {
            IsAnnounced = false;
            _cooldownUntil = now + CooldownSeconds;
        }

        public void Reset()
        {
            IsAnnounced = false;
            _cooldownUntil = float.NegativeInfinity;
        }
    }
}
