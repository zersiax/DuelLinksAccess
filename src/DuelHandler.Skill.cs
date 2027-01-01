using System;
using System.Collections.Generic;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// Manual duelist skill access during duels.
    ///
    /// Keys:
    ///   K — Access the local player's main skill. When available, triggers
    ///       the game's native skill UI so SkillDialogViewController opens for
    ///       two-step confirmation (Enter/Space to activate, Escape to cancel).
    ///       When unavailable, announces the skill status without triggering.
    ///   Shift+K — Read the opponent's skill once revealed by activation.
    ///
    /// Availability is never announced automatically; the player queries or
    /// activates on demand with K.
    /// </summary>
    public partial class DuelHandler
    {
        #region Skill State

        private static readonly DuelSkillStateTracker _skillState = new();
        private static int _lastActivatedPlayer = -1;
        private static int _lastActivatedSkillId;
        private static float _lastActivatedAt = -10f;
        private readonly SkillDialogActionPolicy _skillDialogPolicy = new();
        private int _skillDialogCardIndex;

        /// <summary>
        /// True while SkillDialogViewController is visible and owned by
        /// DuelHandler, so DialogHandler does not run its generic scan on top.
        /// </summary>
        public static bool IsSkillDialogActive { get; private set; }

        #endregion

        #region Skill Events

        /// <summary>
        /// Called from the optional Harmony postfix on
        /// DuelClient.InvokeSetAvailableSkill. Records availability silently.
        /// </summary>
        public static void OnAvailableSkill(int player, int skillId)
        {
            int me = DuelState.MyPlayerNum();
            _skillState.OnAvailableSkill(player, skillId, me);
            DebugLogger.Log(LogCategory.Game, "DuelSkill",
                $"InvokeSetAvailableSkill(player={player}, skillId={skillId}, me={me})");
        }

        /// <summary>
        /// Called from the optional Harmony postfix on
        /// DuelClient.InvokeActivateSkill. Updates privacy tracking and posts
        /// an event announcement to the duel feed and event log.
        /// </summary>
        public static void OnSkillActivated(int player, int skillId)
        {
            skillId = NormalizeSkillId(skillId);
            if (skillId <= 0) return;

            float now = Time.unscaledTime;
            if (player == _lastActivatedPlayer
                && skillId == _lastActivatedSkillId
                && now - _lastActivatedAt < 1.0f)
            {
                return;
            }
            _lastActivatedPlayer = player;
            _lastActivatedSkillId = skillId;
            _lastActivatedAt = now;

            int me = DuelState.MyPlayerNum();
            bool isMine = _skillState.OnSkillActivated(player, skillId, me);
            string name = ResolveSkillName(skillId);
            DebugLogger.Log(LogCategory.Game, "DuelSkill",
                $"Skill activated(player={player}, skillId={skillId}, isMine={isMine}, name='{name}')");
            DuelEventAnnouncer.AnnounceSkillActivated(isMine, name);
        }

        /// <summary>
        /// Called from DuelEventAnnouncer on ViewType.RunCommand. In live
        /// duels, skill activations emit RunCommand(p1=player,
        /// p2=Cutin|Cutin2|ShiningDraw|Cutin3, p3=packedFlags|skillId) even
        /// when InvokeActivateSkill does not fire.
        /// </summary>
        public static void OnRunCommandSkill(int player, int subType, int param3)
        {
            if (!DuelSkillPolicy.TryDecodeRunCommandSkill(
                player, subType, param3, out int decodedPlayer, out int rawSkillId))
            {
                return;
            }

            int skillId = NormalizeSkillId(rawSkillId);
            try
            {
                string raw = Il2CppYgomGame.Utility.SkillUtil.GetName(skillId);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    DebugLogger.Log(LogCategory.Game, "DuelSkill",
                        $"RunCommand skill name empty: player={decodedPlayer} "
                        + $"type={subType} rawParam3=0x{param3:X} "
                        + $"rawSkillId={rawSkillId} normalizedSkillId={skillId}");
                    return;
                }
            }
            catch
            {
                return;
            }

            OnSkillActivated(decodedPlayer, skillId);
        }

        /// <summary>
        /// Called on TurnChange so a stale availability signal from the
        /// previous turn cannot carry over into a new turn.
        /// </summary>
        public static void OnTurnChanged()
        {
            _skillState.ClearLocalAvailability();
        }

        private void ResetSkillState()
        {
            _skillState.Reset();
            _lastActivatedPlayer = -1;
            _lastActivatedSkillId = 0;
            _lastActivatedAt = -10f;
            _skillDialogPolicy.Reset();
            _skillDialogCardIndex = 0;
            IsSkillDialogActive = false;
        }

        #endregion

        #region Skill Hotkey

        private bool ProcessSkillKey(bool dialogActive)
        {
            if (!DuelEventAnnouncer.InDuel || DuelEventAnnouncer.DuelEnded)
                return false;

            bool shift = Input.GetKey(KeyCode.LeftShift)
                || Input.GetKey(KeyCode.RightShift);

            if (shift)
            {
                if (!InputManager.TryConsumeKeyDown(KeyCode.K))
                    return false;

                ReadOpponentSkill();
                return true;
            }

            // Do not trigger skill activation while another modal dialog is open.
            if (dialogActive)
                return false;

            if (!InputManager.TryConsumeKeyDown(KeyCode.K))
                return false;

            TryAccessLocalSkill();
            return true;
        }

        private void ReadOpponentSkill()
        {
            if (DiagnosticPolicy.ShouldCollect(Main.DebugMode))
            {
                DebugLogger.Log(LogCategory.Game, "DuelSkill",
                    $"Shift+K pressed: revealed={_skillState.OpponentSkillRevealed} "
                    + $"oppSkillId={_skillState.OpponentSkillId} "
                    + $"me={DuelState.MyPlayerNum()}");
            }

            if (!_skillState.CanReadOpponentSkill)
            {
                ScreenReader.Say(Loc.Get("duel_skill_opponent_hidden"));
                return;
            }

            int skillId = _skillState.OpponentSkillId;
            string name = ResolveSkillName(skillId);
            string info = ResolveSkillInfo(skillId);
            if (!string.IsNullOrEmpty(info))
                ScreenReader.Say(Loc.Get("duel_skill_opponent_info", name, info));
            else
                ScreenReader.Say(Loc.Get("duel_skill_opponent_name", name));
        }

        private void TryAccessLocalSkill()
        {
            try
            {
                var client = Il2CppYgomGame.Duel.DuelClient.instance;
                int me = DuelState.MyPlayerNum();
                bool isHollow = DuelState.IsEngineHollow;
                bool isSkillNow = IsSkillAnimationRunning(client);

                var skillAct = client?.duelHUD?.skillActivation;
                bool hudCanClick = false;
                if (skillAct != null)
                {
                    try { hudCanClick = skillAct.isShowing && !skillAct.clicked; }
                    catch { }
                }

                FindEmotionalSkillControl(
                    client,
                    out UnityEngine.UI.Button emButton,
                    out bool emButtonGoActive,
                    out Il2CppYgomGame.Duel.EmotionalCommand emInstance);
                bool emButtonReady = emButton != null;
                bool emMethodAvailable = emInstance != null;
                bool availableSignal = _skillState.LocalSkillAvailable || emButtonGoActive;

                bool engineActivatable = false;
                if (!isHollow)
                {
                    try
                    {
                        engineActivatable = Il2CppYgomGame.Duel.Engine
                            .DLL_DuelSkillIsActivatable(me) != 0;
                    }
                    catch { }
                }

                int localSkillId = GetLocalEquippedSkillId(me);

                ProbeDrawOperation(
                    out _,
                    out bool inDrawOperation,
                    out _,
                    out bool drawAnimationRunning,
                    out _,
                    out _);

                if (DiagnosticPolicy.ShouldCollect(Main.DebugMode))
                {
                    string inputType = DuelState.InputType.ToString();
                    DebugLogger.Log(LogCategory.Game, "DuelSkill",
                        $"K pressed: me={me} skillId={localSkillId} isHollow={isHollow} "
                        + $"isSkillNow={isSkillNow} hudCanClick={hudCanClick} "
                        + $"emButtonReady={emButtonReady} emButtonGoActive={emButtonGoActive} "
                        + $"emMethodAvailable={emMethodAvailable} "
                        + $"signal={_skillState.LocalSkillAvailable} "
                        + $"engineActivatable={engineActivatable} inputType={inputType} "
                        + $"inDrawOp={inDrawOperation} drawAnim={drawAnimationRunning}");
                }

                var trigger = DuelSkillPolicy.ChooseTrigger(
                    isSkillNow,
                    hudCanClick,
                    emButtonReady,
                    emMethodAvailable,
                    availableSignal,
                    engineActivatable,
                    isHollow,
                    inDrawOperation,
                    drawAnimationRunning);

                if (trigger == SkillTriggerSource.None)
                {
                    if (isSkillNow)
                    {
                        ScreenReader.Say(Loc.Get("duel_skill_busy"));
                    }
                    else if (localSkillId > 0)
                    {
                        ScreenReader.Say(Loc.Get(
                            "duel_skill_unavailable_named",
                            ResolveSkillName(localSkillId)));
                    }
                    else
                    {
                        ScreenReader.Say(Loc.Get("duel_skill_none"));
                    }
                    return;
                }

                DebugLogger.Log(LogCategory.Game, "DuelSkill",
                    $"Triggering local skill via {trigger}");

                switch (trigger)
                {
                    case SkillTriggerSource.HudSkillActivation:
                        InvokeHudSkillActivation(skillAct);
                        break;

                    case SkillTriggerSource.EmotionalCommandButton:
                        emButton.onClick.Invoke();
                        break;

                    case SkillTriggerSource.EmotionalCommandMethod:
                        emInstance.OnSkill();
                        break;

                    case SkillTriggerSource.EngineDirect:
                        Il2CppYgomGame.Duel.Engine.DLL_DuelSkillActivate(me);
                        if (localSkillId > 0)
                        {
                            ScreenReader.Say(Loc.Get(
                                "duel_skill_confirmed",
                                ResolveSkillName(localSkillId)));
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelSkill",
                    $"TryAccessLocalSkill error: {ex.Message}");
                ScreenReader.Say(Loc.Get("duel_action_error"));
            }
        }

        private static void InvokeHudSkillActivation(
            Il2CppYgomGame.Duel.SkillActivation skillAct)
        {
            var btn = skillAct.activateButton;
            if (btn != null && btn.onClick != null)
            {
                btn.onClick.Invoke();
                return;
            }
            skillAct.OnClicked();
        }

        private static void FindEmotionalSkillControl(
            Il2CppYgomGame.Duel.DuelClient client,
            out UnityEngine.UI.Button readyButton,
            out bool activeDirectGo,
            out Il2CppYgomGame.Duel.EmotionalCommand firstInstance)
        {
            readyButton = null;
            activeDirectGo = false;
            firstInstance = null;

            var candidates = new List<Il2CppYgomGame.Duel.EmotionalCommand>();
            try
            {
                var workerEm = client?.worker2d?.emotionalCommand;
                if (workerEm != null) candidates.Add(workerEm);
            }
            catch { }

            try
            {
                var inst = Il2CppYgomGame.Duel.EmotionalCommand.Instance;
                if (inst != null) candidates.Add(inst);
            }
            catch { }

            try
            {
                var all = SceneFinder.FindAll<Il2CppYgomGame.Duel.EmotionalCommand>(
                    includeInactive: true);
                for (int i = 0; i < all.Count; i++)
                {
                    if (all[i] != null) candidates.Add(all[i]);
                }
            }
            catch { }

            var seen = new HashSet<IntPtr>();
            for (int i = 0; i < candidates.Count; i++)
            {
                var em = candidates[i];
                if (em == null || !seen.Add(em.Pointer)) continue;
                if (firstInstance == null) firstInstance = em;

                try
                {
                    var go = em.directSkillButton;
                    if (go == null || !go.activeInHierarchy) continue;

                    var btn = go.GetComponent<UnityEngine.UI.Button>()
                        ?? go.GetComponentInChildren<UnityEngine.UI.Button>(false);
                    if (btn != null)
                    {
                        if (btn.interactable && btn.onClick != null)
                        {
                            readyButton = btn;
                            activeDirectGo = true;
                            return;
                        }
                    }
                    else
                    {
                        // Active direct skill button without a standard UI.Button
                        // (e.g. custom pointer handler); let OnSkill() handle it.
                        activeDirectGo = true;
                    }
                }
                catch { }
            }
        }

        private static bool IsSkillAnimationRunning(
            Il2CppYgomGame.Duel.DuelClient client)
        {
            try
            {
                var worker = client?.worker2d;
                if (worker != null && worker.isSkillNow) return true;
                if (worker?.duelMenu != null && worker.duelMenu.IsSkillNow) return true;
            }
            catch { }
            return false;
        }

        #endregion

        #region Skill Confirmation Dialog

        /// <summary>
        /// Handles SkillDialogViewController — the game's two-step confirmation
        /// dialog opened when activating a skill. Announces name, description,
        /// and related cards immediately; Enter/Space calls Activate(),
        /// Escape/Backspace calls Close(), V/Tab re-reads, Left/Right browses
        /// related cards when present.
        /// </summary>
        private bool HandleSkillDialog()
        {
            if (!IsActive)
            {
                IsSkillDialogActive = false;
                return false;
            }

            float now = Time.unscaledTime;
            var dlg = FindActiveSkillDialog();
            bool visible = dlg != null
                && dlg.gameObject != null
                && dlg.gameObject.activeInHierarchy;

            if (!visible)
            {
                _skillDialogPolicy.TryBeginAnnounce(false, now);
                IsSkillDialogActive = false;
                _skillDialogCardIndex = 0;
                return false;
            }

            IsSkillDialogActive = true;

            if (!_skillDialogPolicy.ShouldHandle(true, now))
                return true;

            try
            {
                var relatedCards = GetSkillDialogCards(dlg);

                if (_skillDialogPolicy.TryBeginAnnounce(true, now))
                {
                    _skillDialogCardIndex = 0;
                    DumpSkillDialogState(dlg, relatedCards.Count);
                    AnnounceSkillDialog(dlg, relatedCards.Count);
                }

                if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                    || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                    || InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    bool alreadyActivated = SafeSkillDialogActivated(dlg);
                    if (SkillDialogActionPolicy.CanConfirmActivation(
                        hasActivateButton: false,
                        activateButtonInteractable: true,
                        alreadyActivated: alreadyActivated))
                    {
                        string name = ReadSkillDialogName(dlg);
                        DebugLogger.Log(LogCategory.Game, "DuelSkill",
                            $"SkillDialogViewController: calling Activate() for '{name}'");
                        dlg.Activate();
                        ScreenReader.Say(Loc.Get("duel_skill_confirmed", name));
                        _skillDialogPolicy.MarkCompleted(now);
                    }
                    return true;
                }

                if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                    || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
                {
                    DebugLogger.Log(LogCategory.Game, "DuelSkill",
                        "SkillDialogViewController: calling Close()");
                    dlg.Close();
                    ScreenReader.Say(Loc.Get("duel_skill_cancelled"));
                    _skillDialogPolicy.MarkCompleted(now);
                    return true;
                }

                if (InputManager.TryConsumeKeyDown(KeyCode.V)
                    || InputManager.TryConsumeKeyDown(KeyCode.Tab))
                {
                    AnnounceSkillDialog(dlg, relatedCards.Count);
                    return true;
                }

                if (relatedCards.Count > 0)
                {
                    int step = InputManager.TryConsumeKeyDownOrRepeat(KeyCode.RightArrow) ? 1
                        : InputManager.TryConsumeKeyDownOrRepeat(KeyCode.LeftArrow) ? -1 : 0;
                    if (step != 0)
                    {
                        _skillDialogCardIndex =
                            (_skillDialogCardIndex + step + relatedCards.Count)
                            % relatedCards.Count;
                        AnnounceSkillDialogCard(relatedCards, _skillDialogCardIndex);
                        return true;
                    }
                }

                // Consume all other keys while the skill dialog is open.
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelSkill",
                    $"HandleSkillDialog error: {ex.Message}");
                return false;
            }
        }

        private static Il2CppYgomGame.Duel.SkillDialogViewController FindActiveSkillDialog()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager != null)
                {
                    Il2CppYgomSystem.UI.ViewControllerManager mgr;
                    if (namedManager.TryGetValue("dialog", out mgr) && mgr != null)
                    {
                        var top = mgr.GetStackTopViewController();
                        var vc = top?.TryCast<Il2CppYgomGame.Duel.SkillDialogViewController>();
                        if (vc != null) return vc;
                    }
                }
            }
            catch { }

            try
            {
                return SceneFinder.FindActive<Il2CppYgomGame.Duel.SkillDialogViewController>();
            }
            catch { return null; }
        }

        private void AnnounceSkillDialog(
            Il2CppYgomGame.Duel.SkillDialogViewController dlg,
            int relatedCardCount)
        {
            string name = ReadSkillDialogName(dlg);
            string desc = ReadSkillDialogText(dlg);
            string prompt = !string.IsNullOrEmpty(desc)
                ? Loc.Get("duel_skill_confirm_prompt", name, desc)
                : Loc.Get("duel_skill_confirm_prompt_no_desc", name);

            if (relatedCardCount > 0)
            {
                prompt += " " + Loc.Get(
                    "duel_skill_confirm_cards_hint", relatedCardCount);
            }

            NotePromptOpen(name);
            ScreenReader.Say(prompt);
        }

        private static void AnnounceSkillDialogCard(List<int> mrks, int index)
        {
            if (index < 0 || index >= mrks.Count) return;
            int mrk = mrks[index];
            string cardName = ResolveCardNameForSkill(mrk);
            string desc = "";
            try
            {
                var content = Il2CppYgomGame.Card.Content.Instance;
                if (content != null)
                {
                    string raw = content.GetDesc(mrk);
                    if (!string.IsNullOrEmpty(raw))
                        desc = SpeechTextFormatter.StripRichText(raw).Trim();
                }
            }
            catch { }

            string item = Loc.Get(
                "duel_skill_confirm_card_item",
                index + 1,
                mrks.Count,
                cardName);
            ScreenReader.Say(!string.IsNullOrEmpty(desc) ? $"{item}. {desc}" : item);
        }

        private static List<int> GetSkillDialogCards(
            Il2CppYgomGame.Duel.SkillDialogViewController dlg)
        {
            var cards = new List<int>();
            try
            {
                var mrks = dlg.mrks;
                if (mrks == null) return cards;
                for (int i = 0; i < mrks.Count; i++)
                {
                    if (mrks[i] > 0) cards.Add(mrks[i]);
                }
            }
            catch { }
            return cards;
        }

        private static string ReadSkillDialogName(
            Il2CppYgomGame.Duel.SkillDialogViewController dlg)
        {
            string text = StripText(dlg.skillName);
            if (!string.IsNullOrEmpty(text)) return text;

            int id = GetLocalEquippedSkillId(DuelState.MyPlayerNum());
            return id > 0 ? ResolveSkillName(id) : Loc.Get("duel_skill_fallback_name");
        }

        private static string ReadSkillDialogText(
            Il2CppYgomGame.Duel.SkillDialogViewController dlg)
        {
            string text = StripText(dlg.skillText);
            if (!string.IsNullOrEmpty(text)) return text;

            int id = GetLocalEquippedSkillId(DuelState.MyPlayerNum());
            return id > 0 ? ResolveSkillInfo(id) : "";
        }

        private static bool SafeSkillDialogActivated(
            Il2CppYgomGame.Duel.SkillDialogViewController dlg)
        {
            try { return dlg.activated; }
            catch { return false; }
        }

        private static void DumpSkillDialogState(
            Il2CppYgomGame.Duel.SkillDialogViewController dlg,
            int cardCount)
        {
            if (!DiagnosticPolicy.ShouldCollect(Main.DebugMode)) return;
            try
            {
                string goName = dlg.gameObject?.name ?? "?";
                string name = StripText(dlg.skillName);
                string desc = StripText(dlg.skillText);
                bool activated = SafeSkillDialogActivated(dlg);
                bool isEx = false;
                try { isEx = dlg.isExSkill; } catch { }
                DebugLogger.Log(LogCategory.Game, "DuelSkill",
                    $"SkillDialog opened: go='{goName}' name='{name}' "
                    + $"descLen={desc.Length} activated={activated} "
                    + $"isEx={isEx} relatedCards={cardCount}");
            }
            catch { }
        }

        #endregion

        #region Skill Metadata Helpers

        private static int GetLocalEquippedSkillId(int localPlayer)
        {
            if (_skillState.LocalSkillId > 0)
                return _skillState.LocalSkillId;

            try
            {
                var init = Il2CppYgomGame.Duel.DuelClient.GetEngineInitializer();
                if (init != null)
                {
                    int id = (int)init.skill(localPlayer);
                    if (id > 0)
                    {
                        _skillState.SetLocalSkillId(id);
                        return id;
                    }
                }
            }
            catch { }

            return 0;
        }

        private static int NormalizeSkillId(int skillId)
        {
            if (skillId <= 0) return 0;
            try
            {
                int replaced = Il2CppYgomGame.Duel.Util.GetRelaceSkillID(skillId);
                if (replaced > 0) return replaced;
            }
            catch { }
            return skillId;
        }

        private static string ResolveSkillName(int skillId)
        {
            if (skillId <= 0) return Loc.Get("duel_skill_fallback_name");
            try
            {
                string raw = Il2CppYgomGame.Utility.SkillUtil.GetName(skillId);
                string clean = SpeechTextFormatter.StripRichText(raw)?.Trim();
                if (!string.IsNullOrEmpty(clean)) return clean;
            }
            catch { }
            return Loc.Get("skill_unknown", skillId);
        }

        private static string ResolveSkillInfo(int skillId)
        {
            if (skillId <= 0) return "";
            try
            {
                string raw = Il2CppYgomGame.Utility.SkillUtil.GetInfo(skillId);
                return SpeechTextFormatter.StripRichText(raw)?.Trim() ?? "";
            }
            catch { return ""; }
        }

        private static string ResolveCardNameForSkill(int mrk)
        {
            try
            {
                var content = Il2CppYgomGame.Card.Content.Instance;
                if (content != null)
                {
                    string name = content.GetName(mrk);
                    if (!string.IsNullOrEmpty(name)) return name;
                }
            }
            catch { }
            return Loc.Get("duel_unknown_card");
        }

        #endregion
    }
}
