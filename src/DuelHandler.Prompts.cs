using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// The rarer duel prompts: choosing the part of a Maximum monster whose
    /// effect to use, declaring a card name, and the counters shown while
    /// picking Ritual tributes or discards.
    ///
    /// Prompts open on their own, so their first line is queued behind the
    /// duel events that led to them. Only answers to key presses interrupt.
    /// </summary>
    public partial class DuelHandler
    {
        #region Fields

        // Text of the prompt last read here, so that the same text arriving
        // as a RunDialog event is not spoken again
        private static string _openPromptText = "";
        private static float _openPromptSeenAt = -100f;
        private const float PromptMemorySeconds = 1.5f;

        private bool _maxEffectAnnounced;
        private float _maxEffectCooldown;

        private readonly TextEntry _declarationEntry = new();
        private bool _declarationAnnounced;
        private float _declarationResultAt = -1f;
        private const float DeclarationResultDelay = 1.0f;

        private string _lastLevelText;
        private string _lastDiscardText;

        #endregion

        #region Prompt bookkeeping

        /// <summary>
        /// Whether a duel dialog with this text is open, or was a moment
        /// ago, and has therefore already been read.
        /// </summary>
        public static bool IsPromptRead(string text)
        {
            if (_openPromptText.Length == 0
                || Time.unscaledTime - _openPromptSeenAt > PromptMemorySeconds)
                return false;
            string wanted = NormalizePrompt(text);
            return wanted.Length > 0
                && (_openPromptText.Contains(wanted) || wanted.Contains(_openPromptText));
        }

        /// <summary>
        /// True when any UI duel prompt is open or was read recently.
        /// Used to suppress generic fallback "Duel prompt" announcements.
        /// </summary>
        public static bool HasRecentPrompt() =>
            _openPromptText.Length > 0
            && Time.unscaledTime - _openPromptSeenAt <= PromptMemorySeconds;

        private static string NormalizePrompt(string text) =>
            Regex.Replace(text ?? "", @"\s+", " ").Trim();

        private static void NotePromptOpen(string text)
        {
            _openPromptText = NormalizePrompt(text);
            _openPromptSeenAt = Time.unscaledTime;
        }

        private static void KeepPromptOpen() => _openPromptSeenAt = Time.unscaledTime;

        private void ResetPrompts()
        {
            _openPromptText = "";
            _maxEffectAnnounced = false;
            _maxEffectCooldown = 0f;
            _declarationEntry.End();
            _declarationAnnounced = false;
            _declarationResultAt = -1f;
            _lastLevelText = null;
            _lastDiscardText = null;
        }

        private static bool EnterPressed() =>
            InputManager.TryConsumeKeyDown(KeyCode.Return)
            || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter);

        #endregion

        #region Maximum monster effect

        /// <summary>
        /// SelectMaxEffectDialog: a Maximum monster consists of three cards,
        /// and the player picks the one whose effect to activate. Left and
        /// right choose, Enter confirms, Escape cancels.
        /// </summary>
        private bool HandleMaxEffectDialog()
        {
            if (_maxEffectCooldown > 0f)
            {
                _maxEffectCooldown -= Time.deltaTime;
                return false;
            }

            try
            {
                var dlg = Il2CppYgomGame.Duel.DuelClient.instance?.worker2d?.selMaxEffDialog;
                var content = dlg?.content;
                if (content == null || !content.activeInHierarchy)
                {
                    _maxEffectAnnounced = false;
                    return false;
                }

                int count = dlg.mrk?.Length ?? 0;
                if (!_maxEffectAnnounced)
                {
                    _maxEffectAnnounced = true;
                    string info = StripText(dlg.infoText);
                    NotePromptOpen(info);
                    ScreenReader.SayQueued(Loc.Get("duel_max_effect_intro", info));
                    if (dlg.selectedIdx >= 0)
                        ScreenReader.SayQueued(DescribeMaxEffect(dlg, count));
                }
                KeepPromptOpen();

                int step = InputManager.TryConsumeKeyDownOrRepeat(KeyCode.RightArrow) ? 1
                    : InputManager.TryConsumeKeyDownOrRepeat(KeyCode.LeftArrow) ? -1 : 0;
                if (step != 0 && count > 0)
                {
                    int current = dlg.selectedIdx;
                    int next = current < 0
                        ? (step > 0 ? 0 : count - 1)
                        : (current + step + count) % count;
                    dlg.OnSelectCard(next);
                    ScreenReader.Say(DescribeMaxEffect(dlg, count));
                    return true;
                }

                if (InputManager.TryConsumeKeyDown(KeyCode.V))
                {
                    ScreenReader.Say(DescribeMaxEffect(dlg, count));
                    return true;
                }

                if (EnterPressed())
                {
                    if (dlg.selectedIdx < 0)
                    {
                        ScreenReader.Say(Loc.Get("duel_no_card_selected"));
                        return true;
                    }
                    if (dlg.okButton != null && !dlg.okButton.interactable)
                    {
                        ScreenReader.Say(Loc.Get("duel_max_effect_unavailable"));
                        return true;
                    }
                    dlg.OnClickOk();
                    ScreenReader.Say(Loc.Get("duel_effect_confirmed"));
                    _maxEffectAnnounced = false;
                    _maxEffectCooldown = 0.5f;
                    return true;
                }

                if (InputManager.TryConsumeKeyDown(KeyCode.Escape))
                {
                    dlg.OnCancel();
                    ScreenReader.Say(Loc.Get("duel_effect_cancelled"));
                    _maxEffectAnnounced = false;
                    _maxEffectCooldown = 0.5f;
                }
                return true;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"SelectMaxEffectDialog error: {ex.Message}");
                return false;
            }
        }

        private static string DescribeMaxEffect(
            Il2CppYgomGame.Duel.SelectMaxEffectDialog dlg, int count)
        {
            int index = dlg.selectedIdx;
            if (index < 0) return Loc.Get("duel_no_card_selected");
            string text = Loc.Get("duel_max_effect_item",
                StripText(dlg.cardName), index + 1, count, StripText(dlg.effectText));
            var usable = dlg.activate;
            return usable != null && index < usable.Length && !usable[index]
                ? text + " " + Loc.Get("duel_max_effect_unavailable") : text;
        }

        #endregion

        #region Card name declaration

        /// <summary>
        /// DeclarationDialog: "declare a card name". The game shows a search
        /// box above a card list that starts empty. F (or Enter while there
        /// is no list) types a search, D lists the cards of the own deck;
        /// the results open as a normal card list. Returns true when this
        /// frame's input was used here.
        /// </summary>
        private bool HandleDeclarationDialog()
        {
            try
            {
                var dlg = Il2CppYgomGame.Duel.DuelClient.instance?.worker2d?.declaration;
                if (dlg == null || !dlg.IsOpen || dlg.input == null
                    || !dlg.input.gameObject.activeInHierarchy)
                {
                    _declarationAnnounced = false;
                    _declarationResultAt = -1f;
                    if (_declarationEntry.IsActive) _declarationEntry.End();
                    return false;
                }

                if (!_declarationAnnounced)
                {
                    _declarationAnnounced = true;
                    string info = StripText(dlg.infoText);
                    NotePromptOpen(info);
                    ScreenReader.SayQueued(Loc.Get("duel_declare_intro", info));
                }
                KeepPromptOpen();

                if (_declarationEntry.IsActive)
                {
                    if (_declarationEntry.Update() == TextEntryResult.Committed)
                    {
                        dlg.OnClickSearch();
                        _declarationResultAt = Time.unscaledTime + DeclarationResultDelay;
                    }
                    return true;
                }

                int results = 0;
                try
                {
                    results = Il2CppYgomGame.Duel.EmotionalList.Instance?.itemList?.Count ?? 0;
                }
                catch { }

                // Found cards are announced by the card list itself
                if (_declarationResultAt >= 0f && Time.unscaledTime >= _declarationResultAt)
                {
                    _declarationResultAt = -1f;
                    if (results == 0)
                        ScreenReader.SayQueued(Loc.Get("duel_declare_no_results"));
                }

                if (InputManager.TryConsumeKeyDown(KeyCode.F)
                    || (results == 0 && EnterPressed()))
                {
                    _declarationEntry.Begin(dlg.input, Loc.Get("duel_declare_field"));
                    return true;
                }
                if (InputManager.TryConsumeKeyDown(KeyCode.D))
                {
                    dlg.OnClickDeckButton();
                    ScreenReader.Say(Loc.Get("duel_declare_deck"));
                    _declarationResultAt = Time.unscaledTime + DeclarationResultDelay;
                    return true;
                }
                return false;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"DeclarationDialog error: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region Selection counters

        /// <summary>
        /// Announces the counters that accompany a selection: the level or
        /// ATK total for Ritual tributes (LevelStarDialog) and the number of
        /// cards left to discard (DiscardDialog). They take no input.
        /// </summary>
        private void UpdateSelectionCounters()
        {
            try
            {
                var worker = Il2CppYgomGame.Duel.DuelClient.instance?.worker2d;
                AnnounceCounter(ReadLevelCounter(worker?.levelStar), ref _lastLevelText);
                AnnounceCounter(ReadDiscardCounter(worker?.discard), ref _lastDiscardText);
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"Selection counter error: {ex.Message}");
            }
        }

        private static void AnnounceCounter(string text, ref string last)
        {
            if (text == last) return;
            last = text;
            if (!string.IsNullOrEmpty(text)) ScreenReader.SayQueued(text);
        }

        private static string ReadLevelCounter(Il2CppYgomGame.Duel.LevelStarDialog dlg)
        {
            if (dlg == null || !dlg.gameObject.activeInHierarchy) return null;

            string info = StripText(dlg.information);
            if (dlg.atkBase != null && dlg.atkBase.activeInHierarchy)
                return Loc.Get("duel_ritual_atk", info,
                    StripText(dlg.curAtkText), StripText(dlg.needAtkText));

            // The game colors one star per level reached
            int reached = 0;
            var stars = dlg.stars;
            for (int i = 0; stars != null && i < stars.Length; i++)
                if (stars[i] != null && stars[i].color == dlg.satisfyColor) reached++;
            return Loc.Get("duel_ritual_level", info, reached, dlg.needNum);
        }

        private static string ReadDiscardCounter(Il2CppYgomGame.Duel.DiscardDialog dlg)
        {
            if (dlg == null || !dlg.gameObject.activeInHierarchy) return null;
            string remain = StripText(dlg.remain);
            if (!DuelPvpStatePolicy.ShouldAnnounceDiscardRemain(remain))
                return null;
            return $"{StripText(dlg.dialogText)} {remain}".Trim();
        }

        #endregion

        #region Result screen

        private readonly List<string> _resultOptions = new();
        private int _resultIndex;
        private float _nextResultScan;
        private const float ResultScanInterval = 0.25f;

        private const string ResultNext = "duel_result_next";
        private const string ResultRetry = "duel_result_retry";
        private const string ResultSaveReplay = "duel_result_save_replay";
        private const string ResultGood = "duel_result_good";

        /// <summary>
        /// Post-duel result screen ("YOU WIN" with an OK button). Calls the
        /// methods of DuelEndMessage that the game's own buttons call:
        /// OnNextButton sets isNextButtonClicked, which
        /// TaskHUDDuelEnd.WaitWinLoseStep waits for. Up and down reach the
        /// other buttons when the game shows them.
        /// </summary>
        private void HandleDuelResult()
        {
            if (_duelEndMessage == null)
            {
                // Answered already, or not created yet: look again at intervals
                if (_duelResultScanned || Time.unscaledTime < _nextResultScan) return;
                _nextResultScan = Time.unscaledTime + ResultScanInterval;

                _duelEndMessage = SceneFinder.FindActive<Il2Cpp.DuelEndMessage>();
                if (_duelEndMessage == null) return;
                _duelResultScanned = true;
                _resultIndex = 0;
                AnnounceDuelResult();
            }

            // The finished duel can still be reviewed
            if (InputManager.TryConsumeKeyDown(KeyCode.J))
            {
                _eventLog.StartBrowsing();
                return;
            }

            int step = InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow) ? 1
                : InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow) ? -1 : 0;
            if (step != 0)
            {
                RefreshResultOptions();
                _resultIndex = (_resultIndex + step + _resultOptions.Count)
                    % _resultOptions.Count;
                ScreenReader.Say(Loc.Get("duel_card_position", _resultIndex + 1,
                    _resultOptions.Count, Loc.Get(_resultOptions[_resultIndex])));
                return;
            }

            if (EnterPressed() || InputManager.TryConsumeKeyDown(KeyCode.Space))
                ActivateResultOption();
        }

        private void AnnounceDuelResult()
        {
            string result;
            try
            {
                var type = _duelEndMessage.resultType;
                result = type switch
                {
                    Il2CppYgomGame.Duel.Engine.ResultType.Win => Loc.Get("duel_result_win"),
                    Il2CppYgomGame.Duel.Engine.ResultType.Lose => Loc.Get("duel_result_lose"),
                    Il2CppYgomGame.Duel.Engine.ResultType.Draw => Loc.Get("duel_result_draw"),
                    _ => type.ToString()
                };
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelResult",
                    $"Result type error: {ex.Message}");
                result = Loc.Get("duel_ended");
            }

            RefreshResultOptions();
            ScreenReader.SayQueued(Loc.Get(_resultOptions.Count > 1
                ? "duel_result_screen_options" : "duel_result_screen", result));
            DebugLogger.Log(LogCategory.Game, "DuelResult",
                $"DuelEndMessage found, result='{result}', "
                + $"options=[{string.Join(",", _resultOptions)}]");
        }

        private void RefreshResultOptions()
        {
            _resultOptions.Clear();
            _resultOptions.Add(ResultNext);
            AddResultOption(ResultRetry, _duelEndMessage.retryButton);
            AddResultOption(ResultSaveReplay, _duelEndMessage.registerReplayButton);
            AddResultOption(ResultGood, _duelEndMessage.goodButton?.gameObject);
            if (_resultIndex >= _resultOptions.Count) _resultIndex = 0;
        }

        private void AddResultOption(string key, GameObject button)
        {
            if (button != null && button.activeInHierarchy) _resultOptions.Add(key);
        }

        private void ActivateResultOption()
        {
            RefreshResultOptions();
            string option = _resultOptions[_resultIndex];
            DebugLogger.Log(LogCategory.Game, "DuelResult", $"Activating {option}");
            try
            {
                switch (option)
                {
                    case ResultRetry:
                        _duelEndMessage.OnRetryButton();
                        _duelEndMessage = null;
                        break;
                    case ResultSaveReplay:
                        _duelEndMessage.OnRegisterReplayButton();
                        break;
                    case ResultGood:
                        _duelEndMessage.OnSendGoodButton();
                        break;
                    default:
                        _duelEndMessage.OnNextButton();
                        _duelEndMessage = null;
                        break;
                }
                ScreenReader.Say(Loc.Get(option));
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelResult",
                    $"{option} error: {ex.Message}");
                ScreenReader.Say(Loc.Get("duel_action_error"));
            }
        }

        #endregion
    }
}
