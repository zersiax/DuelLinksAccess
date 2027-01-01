using System;
using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>
    /// Prompts and turn cues: RunDialog texts, "Your move", "Opponent is
    /// thinking" and requested phase changes.
    ///
    /// These come in quantity and are mostly shown and skipped by the game
    /// itself, so each one waits briefly and is spoken only if it still
    /// matters then.
    /// </summary>
    public static partial class DuelEventAnnouncer
    {
        #region State

        // Prompt texts wait briefly: if the game opens a dialog for the same
        // text, DuelHandler reads that one and this copy is dropped.
        private readonly record struct PendingPrompt(
            string Text, float Deadline, bool OnlyWhileWaiting);

        private static readonly List<PendingPrompt> _pendingPrompts = new();
        private const float PromptDelaySeconds = 0.35f;

        // "Activate a card or effect?": held until the game waits for input
        private static string _heldTimingPrompt;
        private static float _heldTimingExpiry;
        private const float TimingPromptLifetime = 5f;

        // "Your move": spoken once the turn's other news is queued
        private static float _yourMoveDeadline = -1f;
        private static long _yourMoveRequestedAt;
        private const float YourMoveDelaySeconds = 0.5f;

        // "Opponent is thinking": only when it lasts
        private static float _thinkingSince = -1f;
        private static bool _thinkingAnnounced;
        private const float ThinkingDelaySeconds = 2f;

        // Phase the player asked for; its arrival needs no second line
        private static int _requestedPhase = -1;
        private static float _requestedPhaseExpiry;
        private const float RequestedPhaseLifetime = 3f;

        #endregion

        #region Public Methods

        /// <summary>
        /// Says that the player asked for a phase, and remembers it so the
        /// resulting phase change is not announced a second time.
        /// </summary>
        public static void AnnouncePhaseRequest(Il2CppYgomGame.Duel.Engine.Phase phase)
        {
            _requestedPhase = (int)phase;
            _requestedPhaseExpiry = UnityEngine.Time.unscaledTime + RequestedPhaseLifetime;
            ScreenReader.Say(Loc.Get("duel_advancing_phase", GetPhaseName(phase)));
        }

        /// <summary>
        /// Cancels a pending "Your move" cue (e.g. after a rejected PvP
        /// command caused the server to re-send WaitInput(MainPhase)).
        /// </summary>
        public static void SuppressPendingYourMove()
        {
            _yourMoveDeadline = -1f;
        }

        #endregion

        #region Turn cues

        private static void ResetCues()
        {
            _pendingPrompts.Clear();
            _heldTimingPrompt = null;
            _yourMoveDeadline = -1f;
            _thinkingSince = -1f;
            _thinkingAnnounced = false;
            _requestedPhase = -1;
        }

        /// <summary>
        /// The game stopped for the player's input. Only an open main or
        /// battle phase is "your move"; selections and card lists bring
        /// their own prompt. During a summon the engine also waits for a
        /// zone, where "your move" made players think the summon was over.
        /// </summary>
        private static void HandleWaitInput(
            Il2CppYgomGame.Duel.Engine.MenuActType action)
        {
            float now = UnityEngine.Time.unscaledTime;
            _thinkingSince = -1f;
            _yourMoveDeadline = -1f;

            switch (action)
            {
                case Il2CppYgomGame.Duel.Engine.MenuActType.MainPhase:
                case Il2CppYgomGame.Duel.Engine.MenuActType.BattlePhase:
                    _yourMoveDeadline = now + YourMoveDelaySeconds;
                    _yourMoveRequestedAt = Environment.TickCount64;
                    break;

                case Il2CppYgomGame.Duel.Engine.MenuActType.CheckTiming:
                case Il2CppYgomGame.Duel.Engine.MenuActType.CheckChain:
                case Il2CppYgomGame.Duel.Engine.MenuActType.SummonChance:
                    if (_heldTimingPrompt != null && now < _heldTimingExpiry)
                        _pendingPrompts.Add(new PendingPrompt(_heldTimingPrompt,
                            now + PromptDelaySeconds, OnlyWhileWaiting: true));
                    _heldTimingPrompt = null;
                    break;
            }
        }

        /// <summary>CpuThinking: p2 is 0 when it starts and 1 when it ends.</summary>
        private static void HandleThinking(bool started) =>
            _thinkingSince = started ? UnityEngine.Time.unscaledTime : -1f;

        private static void UpdateTurnCues(float now)
        {
            if (_yourMoveDeadline >= 0f && now >= _yourMoveDeadline
                && !_pendingPhaseAnnouncement)
            {
                _yourMoveDeadline = -1f;
                // A player who already moved on knows that it is their move
                if (ScreenReader.LastInterruptAt < _yourMoveRequestedAt)
                    Announce(Loc.Get("duel_your_move"));
            }

            if (_thinkingSince >= 0f && !_thinkingAnnounced
                && now - _thinkingSince >= ThinkingDelaySeconds)
            {
                _thinkingSince = -1f;
                Announce(Loc.Get("duel_opponent_thinking"));
                // Set last: every other announcement clears it
                _thinkingAnnounced = true;
            }
        }

        #endregion

        #region Prompts

        /// <summary>Speaks prompt texts that no dialog has read in the meantime.</summary>
        private static void UpdatePrompts(float now)
        {
            for (int i = 0; i < _pendingPrompts.Count; i++)
            {
                var prompt = _pendingPrompts[i];
                if (now < prompt.Deadline) continue;
                _pendingPrompts.RemoveAt(i--);

                if (DuelHandler.IsPromptRead(prompt.Text)) continue;
                if (prompt.Text == Loc.Get("duel_dialog")
                    && DuelHandler.HasRecentPrompt()) continue;
                if (prompt.OnlyWhileWaiting && !IsWaitingForTiming()) continue;
                Announce(prompt.Text);
            }
        }

        private static bool IsWaitingForTiming()
        {
            var input = DuelState.InputType;
            return input == Il2CppYgomGame.Duel.Engine.MenuActType.CheckTiming
                || input == Il2CppYgomGame.Duel.Engine.MenuActType.CheckChain
                || input == Il2CppYgomGame.Duel.Engine.MenuActType.SummonChance;
        }

        /// <summary>
        /// Handles a RunDialog event. DuelSpeechPolicy decides by text id
        /// what is worth speaking; the text is always logged.
        /// </summary>
        private static void HandlePrompt(
            Il2CppYgomGame.Duel.Engine.DialogType type, int param3)
        {
            // Update and Close refer to the prompt that is already showing
            if (type == Il2CppYgomGame.Duel.Engine.DialogType.Update
                || type == Il2CppYgomGame.Duel.Engine.DialogType.Close) return;

            string text = null;
            var textIds = new List<int>();
            try
            {
                text = ComposeDialogText();
                int count = Il2CppYgomGame.Duel.Engine.DialogGetMixNum();
                for (int i = 0; i < count; i++)
                {
                    if (Il2CppYgomGame.Duel.Engine.DialogGetMixType(i)
                        == Il2CppYgomGame.Duel.Engine.DialogMixTextType.AddString)
                        textIds.Add(Il2CppYgomGame.Duel.Engine.DialogGetMixData(i));
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelDialog",
                    $"ComposeDialogText error: {ex.Message}");
            }

            float now = UnityEngine.Time.unscaledTime;
            var speech = DuelSpeechPolicy.ClassifyPrompt(textIds);
            DebugLogger.Log(LogCategory.Game, "DuelDialog",
                $"{type} p3={param3} ids=[{string.Join(",", textIds)}] {speech}: {text}");

            if (string.IsNullOrEmpty(text))
            {
                if (!DuelPvpStatePolicy.ShouldSpeakFallbackDialogPrompt(
                    isEmptyText: true,
                    DuelState.IsEngineHollow,
                    param3,
                    DuelHandler.HasRecentPrompt()))
                    return;
                text = Loc.Get("duel_dialog");
            }

            switch (speech)
            {
                case DuelPromptSpeech.Drop:
                    return;

                case DuelPromptSpeech.HoldForInput:
                    _heldTimingPrompt = text;
                    _heldTimingExpiry = now + TimingPromptLifetime;
                    return;

                case DuelPromptSpeech.Echo:
                    if (_recentCardEvents.WasAnnounced(param3 & 0xFFFF, now,
                        DuelSpeechPolicy.EchoWindowSeconds)) return;
                    break;
            }

            foreach (var prompt in _pendingPrompts)
                if (prompt.Text == text) return;
            _pendingPrompts.Add(new PendingPrompt(
                text, now + PromptDelaySeconds, OnlyWhileWaiting: false));
        }

        #endregion
    }
}
