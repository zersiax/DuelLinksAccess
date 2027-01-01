using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// Main handler for duel accessibility. Coordinates event announcements,
    /// event log browsing, field navigation, and card actions.
    ///
    /// Key bindings during duel:
    ///   Tab / Shift+Tab — Cycle field zones
    ///   Left / Right — Navigate cards within zone
    ///   Enter — Open actions for selected card
    ///   V — Re-read current card (verbose)
    ///   F — Field summary
    ///   P — Advance phase
    ///   K — Access or activate your skill (Shift+K reads opponent's revealed skill)
    ///   I — Status (LP, phase, turn)
    ///   J — Toggle event log browsing
    ///   Space — Draw card during Draw Phase
    ///   Result screen: Enter continues, Up/Down reach the other buttons
    ///   During log browsing:
    ///     Up/Down — Navigate entries (older/newer)
    ///     Tab — Re-read current entry
    ///     Escape or J — Close log
    ///   During action menu:
    ///     Up/Down — Navigate commands
    ///     Enter — Execute command
    ///     Escape — Cancel
    ///
    /// Field navigation is suppressed when a dialog overlay is active
    /// so DialogHandler can process duel dialogs (Yes/No, effect selection).
    /// </summary>
    public partial class DuelHandler
    {
        #region Fields

        private readonly DuelEventLog _eventLog = new();
        private readonly DuelFieldNavigator _fieldNav = new();
        private readonly AutomaticDrawController _automaticDraw = new();
        private bool _wasActive;
        private bool _tutorialArrowAnnounced;
        private bool _tutorialArrowDismissAttempted;

        // Post-duel result screen: DuelEndMessage.OnNextButton() is the OK click
        private bool _duelResultScanned;
        private Il2Cpp.DuelEndMessage _duelEndMessage;

        // Duel yes/no dialog (DuelCommonDialog) — tribute summon confirmation, etc.
        private bool _yesNoDialogAnnounced;
        private string _lastYesNoText = "";
        private float _yesNoCooldown; // Grace period after OnButton — game doesn't clear text immediately
        // Set by the DuelCommonDialog.OpenYesNo postfix: a genuinely new prompt
        // opened, even if its text matches the one we last answered.
        private static bool _yesNoOpenedSignal;

        // Battle position dialog — ATK or DEF position choice
        private bool _bpDialogAnnounced;

        // Select-effect dialog (SelectEffectDialog) — the tabbed picker shown when
        // a card has multiple effects to choose from. Each effect is a tab; the OK
        // button confirms the selected one. Not a VC/Htjson-stack dialog — it's a
        // MonoBehaviour on the duel worker (worker2d.selEffDialog), same as yes/no.
        private bool _selEffAnnounced;
        private int _selEffIndex;
        private float _selEffCooldown; // Grace period after confirm/cancel

        #endregion

        #region Properties

        /// <summary>
        /// Whether the duel handler is currently active.
        /// True when a duel is in progress OR the screen is classified as Duel.
        /// </summary>
        public bool IsActive => DuelEventAnnouncer.InDuel
            || GameStateTracker.CurrentScreen == GameScreen.Duel;

        #endregion

        #region Constructor

        public DuelHandler()
        {
            DuelEventAnnouncer.OnAnnouncement += OnDuelAnnouncement;
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Called every frame by Main.Update().
        /// Processes duel-specific key bindings and manages event log.
        /// </summary>
        public void Update()
        {
            if (!IsActive)
            {
                if (_wasActive)
                {
                    _wasActive = false;
                    if (_eventLog.IsBrowsing)
                        _eventLog.StopBrowsing();
                    _eventLog.Clear();
                    _fieldNav.Reset();
                    _automaticDraw.Reset();
                    ResetSkillState();
                    _tutorialArrowAnnounced = false;
                    _tutorialArrowDismissAttempted = false;
                    DuelEventAnnouncer.Reset();
                }
                return;
            }

            if (!_wasActive)
            {
                _wasActive = true;
                _tutorialArrowAnnounced = false;
                _tutorialArrowDismissAttempted = false;
                _duelResultScanned = false;
                _duelEndMessage = null;
                ResetPrompts();
                ResetSkillState();
                _yesNoDialogAnnounced = false;
                _lastYesNoText = "";
                _yesNoCooldown = 0f;
                _yesNoOpenedSignal = false;
                _selEffAnnounced = false;
                _selEffIndex = 0;
                _selEffCooldown = 0f;
                _eventLog.Clear();
                _fieldNav.Reset();
                _automaticDraw.Reset();
            }

            UpdateAutomaticDraw();
            CompleteAutomaticDrawPresentation();

            // Log browsing mode takes priority for navigation keys
            if (_eventLog.IsBrowsing)
            {
                ProcessLogBrowsing();
                return;
            }

            // Post-duel result screen takes priority — find DuelEndMessage and
            // call OnNextButton() directly (bypasses TutorialArrow entirely).
            if (DuelEventAnnouncer.DuelEnded)
            {
                HandleDuelResult();
                return;
            }

            // TutorialArrow overlay: two types:
            //   "click-to-continue" — dismissed by clicking anywhere (OnPointerClick)
            //   "pointing" — stays on screen, points at a game element to interact with
            // We detect "pointing" arrows by checking if a dismiss attempt failed.
            if (IsTutorialArrowActive())
            {
                if (!_tutorialArrowAnnounced)
                {
                    _tutorialArrowAnnounced = true;
                    if (_tutorialArrowDismissAttempted)
                    {
                        // Already tried to dismiss once — this is a "pointing" arrow.
                        // Don't re-announce. Let the user interact with the field.
                        ScreenReader.Say(Loc.Get("duel_tutorial_arrow_pointing"));
                    }
                    // "Click-to-continue" arrows are auto-dismissed below —
                    // no need to announce, it just adds noise
                }

                if (!_tutorialArrowDismissAttempted)
                {
                    // Auto-dismiss click-to-continue arrows silently
                    _tutorialArrowDismissAttempted = true;
                    _tutorialArrowAnnounced = false;
                    DismissTutorialOverlay();
                    return;
                }

                // Pointing arrow — Space re-attempts dismiss
                if (InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    DismissTutorialOverlay();
                    return;
                }
            }
            else
            {
                // Arrow gone — reset tracking
                if (_tutorialArrowDismissAttempted || _tutorialArrowAnnounced)
                {
                    _tutorialArrowDismissAttempted = false;
                    _tutorialArrowAnnounced = false;
                }
            }

            // Skill confirmation dialog (SkillDialogViewController) — two-step
            // activation opened by pressing K. Handled directly here so
            // DialogHandler does not delay or duplicate announcements.
            if (HandleSkillDialog()) return;

            // Duel yes/no dialog (DuelCommonDialog) — tribute summon confirmation, etc.
            // This is NOT a standard VC/Htjson dialog, it's a MonoBehaviour inside the duel.
            if (HandleDuelYesNoDialog()) return;

            // Battle position dialog — ATK or DEF position choice during normal summon.
            if (HandleBattlePositionDialog()) return;

            // Multi-effect picker (SelectEffectDialog) — choose which of a card's
            // effects to activate. Tabbed dialog with its own OK/confirm button.
            if (HandleSelectEffectDialog()) return;

            // Maximum monster: choose the card whose effect to use
            if (HandleMaxEffectDialog()) return;

            // Declaring a card name: search box above the card list
            if (HandleDeclarationDialog()) return;

            UpdateSelectionCounters();

            // Field navigation — most keys suppressed when a dialog overlay is active
            // so DialogHandler can handle duel dialogs (Yes/No, card selection).
            // Tab for zone cycling always works — it doesn't conflict with dialog keys.
            bool dialogActive = GameStateTracker.CurrentScreen
                == GameScreen.Dialog;

            // EmotionalList works regardless of dialog state — both when already
            // active and when first detected. RunList often fires alongside RunDialog,
            // so detection must happen before the dialogActive gate.
            if (_fieldNav.InEmotionalList || _fieldNav.CheckForEmotionalList())
            {
                _fieldNav.ProcessInput();
                return;
            }

            if (!dialogActive)
            {
                // Card selection (tribute/material) takes full priority
                if (_fieldNav.InCardSelect)
                {
                    _fieldNav.ProcessInput();
                    return;
                }

                // Action menu and target selection take full priority when open
                if (_fieldNav.InActionMenu || _fieldNav.InTargetMode)
                {
                    _fieldNav.ProcessInput();
                    return;
                }

                // Field nav handles Tab, Left/Right, Enter, C, F, P, Escape
                if (_fieldNav.ProcessInput()) return;
            }
            else
            {
                if (_fieldNav.InActionMenu)
                    _fieldNav.CancelActionMenu();

                // Allow non-conflicting keys (Tab, P, F, C) even during duel dialogs.
                // Dialog keys (Up/Down/Enter/Escape) stay with DialogHandler.
                if (DuelEventAnnouncer.InDuel)
                    _fieldNav.ProcessNonConflictingInput();
            }

            ProcessDuelKeys(dialogActive);
        }

        #endregion

        #region Private Methods

        private void ProcessLogBrowsing()
        {
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow))
            {
                _eventLog.BrowseOlder();
                return;
            }

            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow))
            {
                _eventLog.BrowseNewer();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                || InputManager.TryConsumeKeyDown(KeyCode.J))
            {
                _eventLog.StopBrowsing();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                _eventLog.ReadCurrent();
                return;
            }
        }

        private void ProcessDuelKeys(bool dialogActive)
        {
            if (ProcessSkillKey(dialogActive))
                return;

            if (!dialogActive
                && IsAutomaticDrawEligible()
                && InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                ProbeDrawOperation(
                    out _,
                    out _,
                    out bool skillSequenceActive,
                    out bool drawAnimationRunning,
                    out _,
                    out _);
                if (skillSequenceActive)
                {
                    DebugLogger.Log(LogCategory.Game, "DuelDraw",
                        "Manual draw ignored: skill sequence is active");
                    return;
                }

                try
                {
                    bool requested = _automaticDraw.RequestDraw(
                        true,
                        true,
                        true,
                        skillSequenceActive,
                        drawAnimationRunning,
                        Time.unscaledTime,
                        () => DispatchDrawCommand("Space retry"));
                    if (requested)
                    {
                        DebugLogger.Log(LogCategory.Game, "DuelDraw",
                            "Manual draw requested via Space");
                        CompleteAutomaticDrawPresentation();
                    }
                }
                catch (System.Exception ex)
                {
                    DebugLogger.Log(LogCategory.Game, "DuelDraw",
                        $"Manual draw request failed: {ex.Message}");
                }
                return;
            }

            // I = Status report (LP, phase, turn) — was S, now S is spell zone hotkey
            if (InputManager.TryConsumeKeyDown(KeyCode.I))
            {
                string status = DuelEventAnnouncer.GetStatusText();
                ScreenReader.Say(status);
                return;
            }

            // J = Open event log — was L, now L is LP hotkey
            if (InputManager.TryConsumeKeyDown(KeyCode.J))
            {
                _eventLog.StartBrowsing();
                return;
            }

            // Space (no prompt claimed it above, engine input window CLOSED)
            // = animation/resolution playback is running. Sighted players
            // tap the screen to fast-forward these while the PvP clock
            // drains; keyboard users had no equivalent (2026-07-17 tester
            // report). Send one real OS-level click at screen center — the
            // skip checks are native touch polls, so only a hardware click
            // registers. With the input window closed a tap cannot take
            // game actions (TapCard no-ops there, 2026-07-16 spell log),
            // so a mistimed press is a no-op. Repeat presses = repeat taps.
            if (InputManager.TryConsumeKeyDown(KeyCode.Space)
                && DuelEventAnnouncer.InDuel
                && !DuelEventAnnouncer.DuelEnded
                && DuelState.InputType
                    == Il2CppYgomGame.Duel.Engine.MenuActType.Null)
            {
                var center = new Vector2(
                    Screen.width * 0.5f, Screen.height * 0.5f);
                bool sent = Main.ClickViaHardwareMouse(center, "anim skip");
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"Space animation-skip click sent={sent}");
                return;
            }
        }

        private void UpdateAutomaticDraw()
        {
            bool duelActive = DuelEventAnnouncer.InDuel
                && !DuelEventAnnouncer.DuelEnded;
            bool localTurn = duelActive
                && DuelState.CurrentTurnPlayer == DuelState.MyPlayerNum();
            bool drawPhase = DuelState.InputType
                == Il2CppYgomGame.Duel.Engine.MenuActType.DrawPhase;

            ProbeDrawOperation(
                out _,
                out _,
                out bool skillSequenceActive,
                out bool drawAnimationRunning,
                out _,
                out _);

            try
            {
                _automaticDraw.Update(
                    duelActive,
                    localTurn,
                    drawPhase,
                    skillSequenceActive,
                    drawAnimationRunning,
                    Time.unscaledTime,
                    () => DispatchDrawCommand("fallback"));
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelDraw",
                    $"Draw phase update failed: {ex.Message}");
            }
        }

        private static bool IsAutomaticDrawEligible()
        {
            return DuelEventAnnouncer.InDuel
                && !DuelEventAnnouncer.DuelEnded
                && DuelState.CurrentTurnPlayer == DuelState.MyPlayerNum()
                && DuelState.InputType
                    == Il2CppYgomGame.Duel.Engine.MenuActType.DrawPhase;
        }

        internal static void ProbeDrawOperation(
            out Il2CppYgomGame.Duel.DrawOperationMultiDraw operation,
            out bool inDrawOperation,
            out bool skillSequenceActive,
            out bool drawAnimationRunning,
            out bool swipeReady,
            out bool detailReady)
        {
            operation = null;
            inDrawOperation = false;
            skillSequenceActive = IsSkillDialogActive;
            drawAnimationRunning = false;
            swipeReady = false;
            detailReady = false;

            try
            {
                operation = Il2CppYgomGame.Duel.DuelClient.instance?
                    .worker3d?.drawOperation?
                    .TryCast<Il2CppYgomGame.Duel.DrawOperationMultiDraw>();
                bool opActive = operation != null
                    && operation.step
                        != Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.Finish;
                inDrawOperation = opActive
                    && DuelState.InputType
                        == Il2CppYgomGame.Duel.Engine.MenuActType.DrawPhase;
                if (opActive)
                {
                    var step = operation.step;
                    var phase = operation.phase;
                    skillSequenceActive = skillSequenceActive
                        || operation.reqEnterSkillSequence
                        || operation.reqActivateSkill
                        || phase
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.TouchPhase.WaitActivateSkill
                        || step
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.WaitNoDeckDialog
                        || step
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.WaitNoDeckRunCommand;
                    drawAnimationRunning =
                        (step
                                == Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.Touchable
                            && phase
                                >= Il2CppYgomGame.Duel.DrawOperationMultiDraw.TouchPhase.CallVoice)
                        || step
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.WaitBack;
                    swipeReady = !skillSequenceActive
                        && step
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.Touchable
                        && phase
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.TouchPhase.Neutral
                        && operation.deckPlace != null;
                    detailReady = !skillSequenceActive
                        && step
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.Step.Touchable
                        && phase
                            == Il2CppYgomGame.Duel.DrawOperationMultiDraw.TouchPhase.WaitDetail;
                }
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelDraw",
                    $"Draw operation probe failed: {ex.Message}");
            }
        }

        private static void DispatchDrawCommand(string source)
        {
            int player = DuelState.MyPlayerNum();
            DebugLogger.Log(LogCategory.Game, "DuelDraw",
                $"Dispatching {source} draw command for player {player}");
            Il2CppYgomGame.Duel.Engine.DLL_DuelComDoCommand(
                player,
                15,
                0,
                (int)Il2CppYgomGame.Duel.Engine.CommandType.Draw);
        }

        private void CompleteAutomaticDrawPresentation()
        {
            ProbeDrawOperation(
                out var operation,
                out _,
                out bool skillSequenceActive,
                out _,
                out bool ready,
                out bool detailReady);

            try
            {
                _automaticDraw.CompleteGesture(
                    ready,
                    skillSequenceActive,
                    Time.unscaledTime,
                    () => SwipeDrawCard(operation));
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelDraw",
                    $"Draw gesture failed: {ex.Message}");
            }

            try
            {
                _automaticDraw.CompleteDetail(
                    detailReady,
                    skillSequenceActive,
                    () =>
                    {
                        operation.time = Il2CppYgomGame.Duel.DrawOperationMultiDraw
                            .waitDetailPhaseTimeLimit;
                        DebugLogger.Log(LogCategory.Game, "DuelDraw",
                            "Advanced draw card detail");
                    });
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelDraw",
                    $"Draw detail advance failed: {ex.Message}");
            }
        }

        private static void SwipeDrawCard(
            Il2CppYgomGame.Duel.DrawOperationMultiDraw operation)
        {
            var start = new Vector2(
                Screen.width * 0.85f, Screen.height * 0.25f);

            var end = new Vector2(Screen.width / 2f, Screen.height / 2f);

            var eventData = new UnityEngine.EventSystems.PointerEventData(
                UnityEngine.EventSystems.EventSystem.current)
            {
                button = UnityEngine.EventSystems.PointerEventData.InputButton.Left,
                pointerId = -1,
                position = start,
                pressPosition = start
            };

            operation.OnTapDownDrawCard(eventData);
            eventData.delta = end - eventData.position;
            eventData.position = end;
            operation.OnTapUpDrawCard(eventData);

            DebugLogger.Log(LogCategory.Game, "DuelDraw",
                $"Swiped draw card from ({start.x:F0},{start.y:F0}) " +
                $"to ({end.x:F0},{end.y:F0})");
        }

        private void OnDuelAnnouncement(string message)
        {
            _eventLog.Add(message);

            // Don't interrupt log browsing with live announcements
            if (_eventLog.IsBrowsing) return;

            ScreenReader.SayQueued(message);
        }

        /// <summary>
        /// Checks if TutorialArrow is the top VC on the dialog stack.
        /// </summary>
        private static bool IsTutorialArrowActive()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("dialog", out mgr)) return false;

                var topVc = mgr?.GetStackTopViewController();
                if (topVc?.gameObject == null) return false;

                return topVc.gameObject.name == "TutorialArrow";
            }
            catch { return false; }
        }

        /// <summary>
        /// Dismisses the TutorialArrow by calling OnPointerClick directly on
        /// the TutorialArrowViewController. Uses screen center as click position.
        /// </summary>
        private static void DismissTutorialOverlay()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("dialog", out mgr)) return;

                var topVc = mgr?.GetStackTopViewController();
                if (topVc?.gameObject == null) return;

                var arrowVc = topVc.TryCast<Il2CppYgomGame.Menu.TutorialArrowViewController>();
                if (arrowVc == null)
                {
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        "TutorialArrow cast failed, falling back to ExecuteEvents");
                    var fallbackData = new UnityEngine.EventSystems.PointerEventData(
                        UnityEngine.EventSystems.EventSystem.current);
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        topVc.gameObject, fallbackData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                    return;
                }

                // Use physicTarget position for pointing arrows, screen center otherwise
                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);

                var physicTarget = arrowVc.physicTarget;
                if (physicTarget != null)
                {
                    var cam = arrowVc.targetCamera;
                    if (cam == null) cam = Camera.main;

                    if (cam != null)
                    {
                        Vector3 sp = cam.WorldToScreenPoint(
                            physicTarget.transform.position);
                        eventData.position = new Vector2(sp.x, sp.y);
                        DebugLogger.Log(LogCategory.Game, "DuelHandler",
                            $"Clicking arrow at physicTarget ({sp.x:F0}, {sp.y:F0}) via {cam.name}");
                    }
                    else
                    {
                        eventData.position = new Vector2(
                            Screen.width / 2f, Screen.height / 2f);
                        DebugLogger.Log(LogCategory.Game, "DuelHandler",
                            "No camera for physicTarget, using screen center");
                    }
                }
                else
                {
                    eventData.position = new Vector2(
                        Screen.width / 2f, Screen.height / 2f);
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        "Clicking arrow at screen center (no physicTarget)");
                }

                arrowVc.OnPointerClick(eventData);
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"DismissTutorialOverlay error: {ex.Message}");
            }
        }

        /// <summary>
        /// Called from the Harmony postfix on DuelCommonDialog.OpenYesNo.
        /// Marks that the game opened a new yes/no prompt, so it is handled
        /// even when its text matches the previously answered prompt.
        /// </summary>
        public static void OnYesNoOpened()
        {
            _yesNoOpenedSignal = true;
            DebugLogger.Log(LogCategory.Game, "DuelHandler",
                "DuelCommonDialog.OpenYesNo: new prompt opened");
        }

        /// <summary>
        /// Checks for and handles the duel yes/no dialog (DuelCommonDialog).
        /// This dialog appears for tribute summon confirmation, effect activation prompts, etc.
        /// It's a MonoBehaviour on the duel HUD, not a standard VC-based dialog.
        /// Returns true if a yes/no dialog is active and input was consumed.
        /// </summary>
        private bool HandleDuelYesNoDialog()
        {
            // Use IsActive (InDuel OR screen==Duel) instead of just InDuel,
            // because resumed duels never fire DuelStart so InDuel stays false.
            if (!IsActive) return false;

            // The game just opened a new prompt: forget the previously answered
            // text and end the cooldown so an identical prompt (second tribute
            // summon of the same monster) is announced and handled.
            if (_yesNoOpenedSignal)
            {
                _yesNoOpenedSignal = false;
                _lastYesNoText = "";
                _yesNoDialogAnnounced = false;
                _yesNoCooldown = 0f;
            }

            // After calling OnButton, the game doesn't clear dlgText immediately.
            // Skip checks during the cooldown so the user can proceed (e.g., select
            // tribute materials) without the stale text blocking input.
            if (_yesNoCooldown > 0f)
            {
                _yesNoCooldown -= Time.deltaTime;
                return false;
            }

            try
            {
                var client = Il2CppYgomGame.Duel.DuelClient.instance;
                var worker = client?.worker2d;
                var dlg = worker?.yesnoDialog;

                if (dlg == null || dlg.content == null || !dlg.content.activeSelf)
                {
                    // Dialog closed — reset tracking, including the answered
                    // text, so a later prompt with the same text is treated as new.
                    _yesNoDialogAnnounced = false;
                    _lastYesNoText = "";
                    return false;
                }

                // The game keeps DuelCommonDialog content active during the entire duel
                // but only populates dlgText when a real yes/no prompt is showing.
                // Treat empty text as inactive to avoid intercepting other dialogs' keys.
                string text = "";
                try
                {
                    text = SpeechTextFormatter.StripRichText(
                        dlg.dlgText?.text ?? "");
                }
                catch { }

                if (string.IsNullOrEmpty(text))
                {
                    _yesNoDialogAnnounced = false;
                    _lastYesNoText = "";
                    return false;
                }

                // If the text is the same as what we already responded to, the game
                // hasn't cleared it yet — don't re-activate. Only activate on NEW text.
                if (text == _lastYesNoText && !_yesNoDialogAnnounced)
                    return false;

                // Dialog is active with real text — read if not yet announced
                if (!_yesNoDialogAnnounced)
                {
                    _yesNoDialogAnnounced = true;
                    _lastYesNoText = text;
                    NotePromptOpen(text);
                    ScreenReader.SayQueued(Loc.Get("duel_yesno_prompt", text));

                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"DuelCommonDialog active: text='{text}'");
                }

                KeepPromptOpen();

                // Enter/Space = Yes
                if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                    || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                    || InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        "DuelCommonDialog: calling OnButton(0) (Yes)");
                    dlg.OnButton(0);
                    ScreenReader.Say(Loc.Get("duel_yes"));
                    _yesNoDialogAnnounced = false;
                    _yesNoCooldown = 0.5f;
                    return true;
                }

                // Escape = No
                if (InputManager.TryConsumeKeyDown(KeyCode.Escape))
                {
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        "DuelCommonDialog: calling OnButton(1) (No)");
                    dlg.OnButton(1);
                    ScreenReader.Say(Loc.Get("duel_no"));
                    _yesNoDialogAnnounced = false;
                    _yesNoCooldown = 0.5f;
                    return true;
                }

                // Consume other keys while dialog is active
                return true;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"DuelYesNo error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Handles the battle position dialog — choose ATK or DEF position during summon.
        /// The game shows BattlePositionDialog (via worker2d.bpDialog) when summoning a
        /// monster that can be placed in either position.
        /// Enter/1 = ATK position, 2 = DEF position.
        /// </summary>
        private bool HandleBattlePositionDialog()
        {
            if (!IsActive) return false;

            try
            {
                var client = Il2CppYgomGame.Duel.DuelClient.instance;
                var worker = client?.worker2d;
                var bpDlg = worker?.bpDialog;

                if (bpDlg == null) { _bpDialogAnnounced = false; return false; }

                // Check if dialog's content is active AND has a valid card
                // (cardId > 0 distinguishes an active prompt from a dormant component)
                var content = bpDlg.content;
                if (content == null || !content.activeInHierarchy)
                {
                    _bpDialogAnnounced = false;
                    return false;
                }

                int cardId = 0;
                try { cardId = bpDlg.cardId; } catch { }
                if (cardId <= 0)
                {
                    _bpDialogAnnounced = false;
                    return false;
                }

                // Announce the dialog
                if (!_bpDialogAnnounced)
                {
                    _bpDialogAnnounced = true;
                    ScreenReader.SayQueued(Loc.Get("duel_battle_position"));
                }

                // Enter or 1 = ATK position
                if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                    || InputManager.TryConsumeKeyDown(KeyCode.Alpha1))
                {
                    bpDlg.OnClickCard(1); // left=1 = left card = ATK
                    bpDlg.OnConfirm();
                    ScreenReader.Say(Loc.Get("duel_atk_position"));
                    _bpDialogAnnounced = false;
                    return true;
                }

                // 2 = DEF position
                if (InputManager.TryConsumeKeyDown(KeyCode.Alpha2))
                {
                    bpDlg.OnClickCard(0); // left=0 = right card = DEF
                    bpDlg.OnConfirm();
                    ScreenReader.Say(Loc.Get("duel_def_position"));
                    _bpDialogAnnounced = false;
                    return true;
                }

                // Escape = back/cancel
                if (InputManager.TryConsumeKeyDown(KeyCode.Escape))
                {
                    bpDlg.OnBack();
                    _bpDialogAnnounced = false;
                    return true;
                }

                // Consume keys while dialog is active
                return true;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"BattlePosition error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Handles the multi-effect picker (SelectEffectDialog) — shown when a card
        /// has more than one effect and the player must choose which to activate
        /// (e.g. a monster with two optional effects). It's a tabbed MonoBehaviour
        /// on worker2d.selEffDialog, not a VC/Htjson-stack dialog: each effect is a
        /// tab under tabParent, effectText shows the selected effect's description,
        /// and okButton confirms. Up/Down move between effects (firing each tab's
        /// own toggle so the game updates selectedIdx + effectText), Enter/Space
        /// confirm via OnClickOk, Escape cancels via OnClickCancel. Returns true
        /// when the dialog is active and input was consumed.
        /// </summary>
        private bool HandleSelectEffectDialog()
        {
            if (!IsActive) return false;

            // Grace period after confirm/cancel — the game doesn't tear the
            // dialog down instantly, so skip checks briefly to avoid re-entry.
            if (_selEffCooldown > 0f)
            {
                _selEffCooldown -= Time.deltaTime;
                return false;
            }

            try
            {
                var client = Il2CppYgomGame.Duel.DuelClient.instance;
                var worker = client?.worker2d;
                var dlg = worker?.selEffDialog;

                var content = dlg?.content;
                if (dlg == null || content == null || !content.activeInHierarchy)
                {
                    if (_selEffAnnounced)
                    {
                        _selEffAnnounced = false;
                        _selEffIndex = 0;
                    }
                    return false;
                }

                var tabs = GetEffectTabs(dlg);
                int count = tabs.Count;

                // First detection — announce and dump the structure so the first
                // live encounter either works or reveals the exact tab layout.
                if (!_selEffAnnounced)
                {
                    _selEffAnnounced = true;
                    int sel = SafeSelectedIdx(dlg);
                    _selEffIndex = (count > 0 && sel >= 0 && sel < count) ? sel : 0;

                    DumpSelectEffectState(dlg, tabs);

                    string info = StripText(dlg.infoText);
                    string eff = StripText(dlg.effectText);
                    bool canCancel = SelectEffectPolicy.CanCancel(SafeCancelIdx(dlg));
                    bool canConfirm = CanConfirmSelectEffect(dlg);
                    string prompt = count > 1
                        ? Loc.Get(
                            canCancel ? "duel_effect_intro" : "duel_effect_intro_mandatory",
                            info, _selEffIndex + 1, count, eff)
                        : Loc.Get(
                            canCancel ? "duel_effect_single" : "duel_effect_single_mandatory",
                            info, eff);
                    if (!canConfirm)
                        prompt += " " + Loc.Get("duel_effect_unavailable");
                    NotePromptOpen(info);
                    ScreenReader.SayQueued(prompt);
                }
                KeepPromptOpen();

                // Up / Left = previous effect
                if (count > 1
                    && (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow)
                        || InputManager.TryConsumeKeyDownOrRepeat(KeyCode.LeftArrow)))
                {
                    _selEffIndex = SelectEffectPolicy.StepIndex(_selEffIndex, count, -1);
                    SelectEffectTab(dlg, tabs, _selEffIndex);
                    AnnounceEffect(dlg, tabs);
                    return true;
                }

                // Down / Right = next effect
                if (count > 1
                    && (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow)
                        || InputManager.TryConsumeKeyDownOrRepeat(KeyCode.RightArrow)))
                {
                    _selEffIndex = SelectEffectPolicy.StepIndex(_selEffIndex, count, 1);
                    SelectEffectTab(dlg, tabs, _selEffIndex);
                    AnnounceEffect(dlg, tabs);
                    return true;
                }

                // Enter/Space = confirm the selected effect
                if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                    || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                    || InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    if (!CanConfirmSelectEffect(dlg))
                    {
                        DebugLogger.Log(LogCategory.Game, "DuelHandler",
                            $"SelectEffectDialog: effect {_selEffIndex} (selectedIdx={SafeSelectedIdx(dlg)}) unavailable");
                        ScreenReader.Say(Loc.Get("duel_effect_unavailable"));
                        return true;
                    }

                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"SelectEffectDialog: OnClickOk() selectedIdx={SafeSelectedIdx(dlg)}");
                    dlg.OnClickOk();
                    ScreenReader.Say(Loc.Get("duel_effect_confirmed"));
                    _selEffAnnounced = false;
                    _selEffIndex = 0;
                    _selEffCooldown = 0.5f;
                    return true;
                }

                // Escape / Backspace = cancel when allowed
                if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                    || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
                {
                    int cancelIdx = SafeCancelIdx(dlg);
                    if (!SelectEffectPolicy.CanCancel(cancelIdx))
                    {
                        DebugLogger.Log(LogCategory.Game, "DuelHandler",
                            $"SelectEffectDialog: cancel blocked (cancelIdx={cancelIdx})");
                        ScreenReader.Say(Loc.Get("duel_cannot_cancel"));
                        return true;
                    }

                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        "SelectEffectDialog: OnClickCancel()");
                    dlg.OnClickCancel();
                    ScreenReader.Say(Loc.Get("duel_effect_cancelled"));
                    _selEffAnnounced = false;
                    _selEffIndex = 0;
                    _selEffCooldown = 0.5f;
                    return true;
                }

                // V / Tab = re-read the current effect
                if (InputManager.TryConsumeKeyDown(KeyCode.V)
                    || InputManager.TryConsumeKeyDown(KeyCode.Tab))
                {
                    AnnounceEffect(dlg, tabs);
                    return true;
                }

                // Consume other keys while the dialog is up.
                return true;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"SelectEffectDialog error: {ex.Message}");
                return false;
            }
        }

        /// <summary>Announces the currently focused effect (number + description + availability).</summary>
        private void AnnounceEffect(Il2CppYgomGame.Duel.SelectEffectDialog dlg,
            System.Collections.Generic.List<GameObject> tabs)
        {
            string eff = StripText(dlg.effectText);
            // Fall back to the tab's own label when effectText is empty.
            if (string.IsNullOrWhiteSpace(eff)
                && _selEffIndex >= 0 && _selEffIndex < tabs.Count)
                eff = LabelExtractor.GetLabel(tabs[_selEffIndex]);
            string text = tabs.Count > 0
                ? Loc.Get("duel_effect_item", _selEffIndex + 1, tabs.Count, eff)
                : eff;
            if (!CanConfirmSelectEffect(dlg))
                text += " " + Loc.Get("duel_effect_unavailable");
            ScreenReader.Say(text);
        }

        /// <summary>
        /// Collects the effect tabs inside tabParent. In Duel Links, tabParent
        /// holds a layout container whose descendants are the individual
        /// YgomTabButton tabs (not direct children of tabParent). Searches
        /// active descendants by control type before falling back to direct
        /// active children.
        /// </summary>
        private static System.Collections.Generic.List<GameObject> GetEffectTabs(
            Il2CppYgomGame.Duel.SelectEffectDialog dlg)
        {
            var tabs = new System.Collections.Generic.List<GameObject>();
            var seen = new System.Collections.Generic.HashSet<System.IntPtr>();
            try
            {
                var parent = dlg.tabParent;
                if (parent == null) return tabs;

                // 1. Individual YgomTabButton controls (standard Duel Links tab bar)
                try
                {
                    var ygomTabs = parent.GetComponentsInChildren<
                        Il2CppYgomSystem.UI.YgomTabButton>(false);
                    for (int i = 0; ygomTabs != null && i < ygomTabs.Length; i++)
                    {
                        var t = ygomTabs[i];
                        if (t == null || t.gameObject == null
                            || !t.gameObject.activeInHierarchy) continue;
                        if (seen.Add(t.gameObject.Pointer))
                            tabs.Add(t.gameObject);
                    }
                }
                catch { }
                if (tabs.Count > 0) return tabs;

                // 2. Individual YgomButton controls
                try
                {
                    var ygomBtns = parent.GetComponentsInChildren<
                        Il2CppYgomSystem.UI.YgomButton>(false);
                    for (int i = 0; ygomBtns != null && i < ygomBtns.Length; i++)
                    {
                        var b = ygomBtns[i];
                        if (b == null || b.gameObject == null
                            || !b.gameObject.activeInHierarchy) continue;
                        if (seen.Add(b.gameObject.Pointer))
                            tabs.Add(b.gameObject);
                    }
                }
                catch { }
                if (tabs.Count > 0) return tabs;

                // 3. Standard Unity Toggle / Button controls
                try
                {
                    var toggles = parent.GetComponentsInChildren<
                        UnityEngine.UI.Toggle>(false);
                    for (int i = 0; toggles != null && i < toggles.Length; i++)
                    {
                        var t = toggles[i];
                        if (t == null || t.gameObject == null
                            || !t.gameObject.activeInHierarchy) continue;
                        if (seen.Add(t.gameObject.Pointer))
                            tabs.Add(t.gameObject);
                    }
                }
                catch { }
                if (tabs.Count > 0) return tabs;

                try
                {
                    var buttons = parent.GetComponentsInChildren<
                        UnityEngine.UI.Button>(false);
                    for (int i = 0; buttons != null && i < buttons.Length; i++)
                    {
                        var b = buttons[i];
                        if (b == null || b.gameObject == null
                            || !b.gameObject.activeInHierarchy) continue;
                        if (seen.Add(b.gameObject.Pointer))
                            tabs.Add(b.gameObject);
                    }
                }
                catch { }
                if (tabs.Count > 0) return tabs;

                // 4. Fallback: active direct children of tabParent
                int n = parent.childCount;
                for (int i = 0; i < n; i++)
                {
                    var child = parent.GetChild(i);
                    if (child == null) continue;
                    var go = child.gameObject;
                    if (go == null || !go.activeSelf) continue;
                    if (seen.Add(go.Pointer))
                        tabs.Add(go);
                }
            }
            catch { }
            return tabs;
        }

        /// <summary>
        /// Selects effect tab <paramref name="index"/> by firing its own control,
        /// so the game runs its native selection path (updates selectedIdx,
        /// effectText, and OK button interactability).
        /// </summary>
        private static void SelectEffectTab(
            Il2CppYgomGame.Duel.SelectEffectDialog dlg,
            System.Collections.Generic.List<GameObject> tabs,
            int index)
        {
            if (index < 0 || index >= tabs.Count) return;
            var go = tabs[index];
            if (go == null) return;
            int before = SafeSelectedIdx(dlg);
            try
            {
                var pointerData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);

                var ygomTab = go.GetComponent<Il2CppYgomSystem.UI.YgomTabButton>()
                    ?? go.GetComponentInChildren<Il2CppYgomSystem.UI.YgomTabButton>(true);
                if (ygomTab != null)
                {
                    ygomTab.OnPointerClick(pointerData);
                    if (SafeSelectedIdx(dlg) != index && ygomTab.onClick != null)
                        ygomTab.onClick.Invoke();
                    if (SafeSelectedIdx(dlg) != index)
                        ygomTab.OnSelectTab();
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"SelectEffectTab: YgomTabButton '{go.name}' {before} -> {SafeSelectedIdx(dlg)}");
                    if (SafeSelectedIdx(dlg) == index) return;
                }

                var ygomBtn = go.GetComponent<Il2CppYgomSystem.UI.YgomButton>()
                    ?? go.GetComponentInChildren<Il2CppYgomSystem.UI.YgomButton>(true);
                if (ygomBtn != null)
                {
                    ygomBtn.OnPointerClick(pointerData);
                    if (SafeSelectedIdx(dlg) != index && ygomBtn.onClick != null)
                        ygomBtn.onClick.Invoke();
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"SelectEffectTab: YgomButton '{go.name}' {before} -> {SafeSelectedIdx(dlg)}");
                    if (SafeSelectedIdx(dlg) == index) return;
                }

                var toggle = go.GetComponent<UnityEngine.UI.Toggle>()
                    ?? go.GetComponentInChildren<UnityEngine.UI.Toggle>(true);
                if (toggle != null)
                {
                    toggle.isOn = true;
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"SelectEffectTab: Toggle '{go.name}' {before} -> {SafeSelectedIdx(dlg)}");
                    if (SafeSelectedIdx(dlg) == index) return;
                }

                var btn = go.GetComponent<UnityEngine.UI.Button>()
                    ?? go.GetComponentInChildren<UnityEngine.UI.Button>(true);
                if (btn != null)
                {
                    btn.onClick.Invoke();
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"SelectEffectTab: Button '{go.name}' {before} -> {SafeSelectedIdx(dlg)}");
                    if (SafeSelectedIdx(dlg) == index) return;
                }

                UnityEngine.EventSystems.ExecuteEvents.Execute(
                    go, pointerData,
                    UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                if (SafeSelectedIdx(dlg) != index)
                {
                    UnityEngine.EventSystems.ExecuteEvents.ExecuteHierarchy(
                        go, pointerData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                }

                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"SelectEffectTab: ExecuteEvents on '{go.name}' {before} -> {SafeSelectedIdx(dlg)}");
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"SelectEffectTab error: {ex.Message}");
            }
        }

        private static bool CanConfirmSelectEffect(
            Il2CppYgomGame.Duel.SelectEffectDialog dlg)
        {
            bool ok1Active = false, ok1Interactable = false;
            bool ok2Active = false, ok2Interactable = false;
            bool hasAny = false;
            try
            {
                var ok1 = dlg.okButton;
                if (ok1 != null)
                {
                    hasAny = true;
                    ok1Active = ok1.gameObject != null && ok1.gameObject.activeInHierarchy;
                    ok1Interactable = ok1.interactable;
                }
            }
            catch { }

            try
            {
                var ok2 = dlg.okButton2;
                if (ok2 != null)
                {
                    hasAny = true;
                    ok2Active = ok2.gameObject != null && ok2.gameObject.activeInHierarchy;
                    ok2Interactable = ok2.interactable;
                }
            }
            catch { }

            return SelectEffectPolicy.CanConfirm(
                ok1Active, ok1Interactable,
                ok2Active, ok2Interactable,
                hasAny);
        }

        /// <summary>Reads dlg.cancelIdx defensively (-1 on failure).</summary>
        private static int SafeCancelIdx(Il2CppYgomGame.Duel.SelectEffectDialog dlg)
        {
            try { return dlg.cancelIdx; } catch { return -1; }
        }

        /// <summary>Reads dlg.selectedIdx defensively (-1 on failure).</summary>
        private static int SafeSelectedIdx(Il2CppYgomGame.Duel.SelectEffectDialog dlg)
        {
            try { return dlg.selectedIdx; } catch { return -1; }
        }

        /// <summary>Strips rich text from a Unity Text, empty string on failure.</summary>
        private static string StripText(UnityEngine.UI.Text t)
        {
            try { return SpeechTextFormatter.StripRichText(t?.text ?? ""); }
            catch { return ""; }
        }

        /// <summary>
        /// Diagnostic dump of the SelectEffectDialog structure on first detection.
        /// Debug-log only (no TTS). Reveals the tab layout so the handler can be
        /// corrected if the tab→effect mapping turns out different in-game.
        /// </summary>
        private static void DumpSelectEffectState(
            Il2CppYgomGame.Duel.SelectEffectDialog dlg,
            System.Collections.Generic.List<GameObject> tabs)
        {
            try
            {
                string info = StripText(dlg.infoText);
                string eff = StripText(dlg.effectText);
                int sel = SafeSelectedIdx(dlg);
                int cancel = SafeCancelIdx(dlg);
                bool ok1 = false, ok2 = false;
                try { ok1 = dlg.okButton != null && dlg.okButton.interactable; } catch { }
                try { ok2 = dlg.okButton2 != null && dlg.okButton2.interactable; } catch { }
                int tabParentChildren = -1;
                try { tabParentChildren = dlg.tabParent != null ? dlg.tabParent.childCount : -1; } catch { }

                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"[SelEff] info='{info}' effect='{eff}' selectedIdx={sel} "
                    + $"cancelIdx={cancel} tabParentChildren={tabParentChildren} "
                    + $"tabs={tabs.Count} ok1i={ok1} ok2i={ok2}");

                for (int i = 0; i < tabs.Count; i++)
                {
                    var go = tabs[i];
                    string label = "?";
                    try { label = LabelExtractor.GetLabel(go); } catch { }
                    var yt = go.GetComponent<Il2CppYgomSystem.UI.YgomTabButton>()
                        ?? go.GetComponentInChildren<Il2CppYgomSystem.UI.YgomTabButton>(true);
                    bool hasYgomTab = yt != null;
                    bool tabSel = false, tabVis = false;
                    if (yt != null)
                    {
                        try { tabSel = yt.isSelected; } catch { }
                        try { tabVis = yt.isVisible; } catch { }
                    }
                    bool hasYgomBtn = false, hasToggle = false, hasButton = false;
                    try { hasYgomBtn = go.GetComponent<Il2CppYgomSystem.UI.YgomButton>() != null; } catch { }
                    try { hasToggle = go.GetComponent<UnityEngine.UI.Toggle>() != null; } catch { }
                    try { hasButton = go.GetComponent<UnityEngine.UI.Button>() != null; } catch { }
                    DebugLogger.Log(LogCategory.Game, "DuelHandler",
                        $"[SelEff]   tab[{i}] name='{go.name}' label='{label}' "
                        + $"ygomTab={hasYgomTab}(sel={tabSel},vis={tabVis}) ygomBtn={hasYgomBtn} "
                        + $"toggle={hasToggle} button={hasButton}");
                }
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Game, "DuelHandler",
                    $"[SelEff] dump error: {ex.Message}");
            }
        }

        #endregion
    }
}
