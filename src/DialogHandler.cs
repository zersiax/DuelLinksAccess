using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Handles generic game dialogs by finding all interactive elements
    /// in the dialog hierarchy and making them keyboard-navigable.
    /// Up/Down to cycle through items, Left/Right to adjust sliders,
    /// Enter to click buttons, Tab to re-read current item, Space to re-scan.
    /// </summary>
    public partial class DialogHandler
    {
        #region Fields

        private string _lastDialogName = "";
        private int _lastDialogInstanceId = -1;
        private bool _scanned;
        private float _scanDelay;
        private int _scanAttempts;
        private readonly List<DialogItem> _items = new();
        private int _focusIndex;

        // Text mode: dialog has text but no buttons — Enter/Space dismisses
        private bool _textMode;
        private string _lastDialogText = "";
        private GameObject _dialogRoot;

        /// <summary>
        /// Normalized copy of the most recently announced dialog text, for
        /// cross-handler dedupe: scenario message windows mirror
        /// TutorialDuelMessage content, and ScreenButtonHandler's scenario
        /// poll must not re-announce a line the user just heard from here
        /// (unlock-scene line duplication, 2026-07-16 report).
        /// </summary>
        internal static string LastAnnouncedTextNormalized { get; private set; } = "";

        /// <summary>
        /// Announces dialog text unless the scenario poll already spoke the
        /// same line (scenario lines surface both in the scenario message
        /// window and as TutorialDuelMessage popups; the poll has no scan
        /// delay so it usually speaks first — announcing here again is the
        /// double-speak, 2026-07-17 report). Records the normalized text for
        /// the reverse dedupe direction either way.
        /// </summary>
        private void AnnounceDialogText(string dialogText)
        {
            string normalized = LabelExtractor.NormalizeWhitespace(dialogText);
            bool scenarioBeneath =
                GetTopVc("content")?.gameObject?.name?.Contains("Scenario") == true;

            if (scenarioBeneath && LabelExtractor.NormalizedOverlap(
                    normalized, ScreenButtonHandler.LastScenarioTextNormalized))
            {
                // Still record it so retry scans skip and Tab re-read works.
                LastAnnouncedTextNormalized = normalized;
                MelonLogger.Msg(
                    $"[Dialog] Text (suppressed, scenario already spoke): " +
                    $"{dialogText.Substring(0, Math.Min(200, dialogText.Length))}");
                return;
            }

            ScreenReader.Say(dialogText);
            LastAnnouncedTextNormalized = normalized;
            MelonLogger.Msg($"[Dialog] Text: {dialogText.Substring(0, Math.Min(200, dialogText.Length))}");
        }

        // Passthrough: TutorialArrowPart with no content — let other handlers run
        private bool _passthrough;

        // Which manager the current dialog VC lives in (usually "dialog",
        // but TutorialArrowPart can appear in "content" manager)
        private string _activeManager = "dialog";

        // Post-activation rescan: after clicking a button that may open a
        // stacked dialog, we rescan after a delay to detect the new content
        private float _postActivationRescanDelay = -1f;

        // Tab-aware rescan: after clicking a tab button, force rescan
        // even though VC instanceId doesn't change
        private float _tabRescanDelay = -1f;

        // Slider refresh: moving a slider can enable a button that was disabled
        // at scan time (e.g. the Age Verification OK button), so re-check the
        // dialog's buttons shortly after each slider change.
        private float _sliderRefreshDelay = -1f;

        // Controls whose label carries state (character list selection,
        // CLOSE -> CONFIRM, settings switches): relabel in place shortly
        // after the press and read the focused item.
        private float _relabelDelay = -1f;

        // Relabel without reading the focused item (after a text entry the
        // confirmation of the typed text must not be cut off).
        private bool _relabelSilent;

        // Typing into a game text field (search box, name, ATK range).
        private readonly TextEntry _textEntry = new();

        #endregion

        #region Types

        private enum ItemType { Button, Slider, Header, Text, Other }

        private class DialogItem
        {
            public GameObject Go;
            public string Label;
            public ItemType Type;
            public Slider SliderComponent; // non-null for sliders
            // Tab without a Selectable (YgomTabButton), null if none
            public Il2CppYgomSystem.UI.YgomTabButton Tab;
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Called every frame by Main.Update().
        /// Active when GameStateTracker detects a Dialog screen.
        /// </summary>
        public void Update()
        {
            if (GameStateTracker.CurrentScreen != GameScreen.Dialog)
            {
                if (_lastDialogName != "")
                {
                    _lastDialogName = "";
                    _lastDialogInstanceId = -1;
                    _scanned = false;
                    _textMode = false;
                    _lastDialogText = "";
                    _dialogRoot = null;
                    _items.Clear();
                    _postActivationRescanDelay = -1f;
                    _tabRescanDelay = -1f;
                    _sliderRefreshDelay = -1f;
                    _passthrough = false;
                    _activeManager = "dialog";
                    _textEntry.End();
                }
                return;
            }

            string currentName = GameStateTracker.LastViewControllerName;

            // Check if the top VC instance changed (stacked dialog push/pop).
            // Name alone isn't enough — two HtjsonDialogs have the same name.
            int currentInstanceId = GetTopVcInstanceId("dialog");
            bool vcChanged = currentName != _lastDialogName
                || (currentInstanceId != _lastDialogInstanceId && currentInstanceId != -1);

            // New dialog appeared or stacked dialog changed — start delayed scan
            if (vcChanged)
            {
                _lastDialogName = currentName;
                _lastDialogInstanceId = currentInstanceId;
                _scanned = false;
                _textMode = false;
                _lastDialogText = "";
                _scanDelay = 2.0f;
                _scanAttempts = 0;
                _postActivationRescanDelay = -1f;
                _tabRescanDelay = -1f;
                _sliderRefreshDelay = -1f;
                _passthrough = false;
                _textEntry.End();
                GameStateTracker.SkipTutorialArrowPart = false;
                // TutorialArrowPart is an overlay — scan fast and don't
                // announce "Dialog" (it will be dismissed to expose the
                // real dialog below, which gets its own announcement).
                if (currentName == "TutorialArrowPart")
                {
                    _scanDelay = 0.3f;
                }
                else if (!DuelEventAnnouncer.InDuel)
                {
                    ScreenReader.Say(Loc.Get("screen_dialog"));
                }
            }

            // Keep game InputFields unfocused while DialogHandler owns navigation
            // (e.g. SearchSettingViewController auto-focuses its search box on
            // open; leaving it focused makes Unity intercept Enter and submit/
            // close the dialog before TextEntry can start).
            if (!_textEntry.IsActive)
                TextEntry.DefocusActiveField();

            // Post-activation rescan: after clicking a button, check if a new
            // dialog was pushed on top (e.g. Privacy Notice opens policy viewer)
            if (_postActivationRescanDelay >= 0f)
            {
                _postActivationRescanDelay -= Time.deltaTime;
                if (_postActivationRescanDelay <= 0f)
                {
                    _postActivationRescanDelay = -1f;
                    int newId = GetTopVcInstanceId("dialog");
                    if (newId != _lastDialogInstanceId && newId != -1)
                    {
                        MelonLogger.Msg("[Dialog] Post-activation: stacked dialog detected, rescanning");
                        _lastDialogInstanceId = newId;
                        _scanned = false;
                        _scanDelay = 0.5f;
                        _scanAttempts = 0;
                    }
                }
            }

            // Tab-aware rescan: after clicking a tab button, rescan content
            // even though the VC instanceId hasn't changed
            if (_tabRescanDelay >= 0f)
            {
                _tabRescanDelay -= Time.deltaTime;
                if (_tabRescanDelay <= 0f)
                {
                    _tabRescanDelay = -1f;
                    MelonLogger.Msg("[Dialog] Tab rescan: refreshing content");
                    _scanned = false;
                    _scanDelay = 0.1f;
                    _scanAttempts = 0;
                }
            }

            if (_relabelDelay >= 0f)
            {
                _relabelDelay -= Time.deltaTime;
                if (_relabelDelay <= 0f)
                {
                    _relabelDelay = -1f;
                    RefreshLabelsInPlace();
                }
            }

            if (_sliderRefreshDelay >= 0f)
            {
                _sliderRefreshDelay -= Time.deltaTime;
                if (_sliderRefreshDelay <= 0f)
                {
                    _sliderRefreshDelay = -1f;
                    AddNewlyEnabledButtons();
                }
            }

            if (!_scanned)
            {
                _scanDelay -= Time.deltaTime;
                if (_scanDelay <= 0f)
                {
                    _scanAttempts++;
                    ScanDialog();

                    // TutorialArrowPart with no content: skip retries entirely.
                    // These never have scannable items — retrying wastes 6 seconds.
                    // Pass through immediately so the orphan handler can dismiss it.
                    bool isTutorialArrowEmpty = _items.Count == 0 && !_textMode && IsTutorialArrowOnTop();

                    bool shouldRetry = LateContentRetryPolicy.ShouldRetry(
                        _items.Count, _textMode, isTutorialArrowEmpty);
                    if (shouldRetry)
                    {
                        _scanDelay = LateContentRetryPolicy.GetDelay(
                            _scanAttempts, 2.0f, 5.0f);
                        if (_scanAttempts <= 3)
                        {
                            MelonLogger.Msg(
                                $"[Dialog] No dialog items found, retrying in {_scanDelay}s (attempt {_scanAttempts})");
                        }
                    }
                    else
                    {
                        _scanned = true;

                        if (isTutorialArrowEmpty)
                        {
                            MelonLogger.Msg("[Dialog] TutorialArrowPart has no content, passing through immediately");
                            _passthrough = true;
                            // Tell GameStateTracker to skip this arrow so the screen
                            // reclassifies from Dialog to the content VC (e.g. Home).
                            // ForceReevaluate resets the debounce so the change applies
                            // on the next frame instead of waiting 150ms.
                            GameStateTracker.SkipTutorialArrowPart = true;
                            GameStateTracker.ForceReevaluate();
                        }
                    }
                }
            }

            ProcessInput();
        }

        /// <summary>
        /// Whether a dialog is currently being handled.
        /// </summary>
        public bool IsActive =>
            GameStateTracker.CurrentScreen == GameScreen.Dialog
            && !_passthrough;

        #endregion

        #region Scanning

        private void ScanDialog()
        {
            _items.Clear();
            _focusIndex = 0;

            try
            {
                // Find the TOP dialog VC — scan only the active dialog, not
                // the entire manager (which may contain multiple stacked dialogs).
                // TutorialArrowPart can appear in "content" manager instead of "dialog".
                GameObject dialogRoot = GetTopVcRoot("dialog");
                _activeManager = "dialog";
                if (dialogRoot == null)
                {
                    var contentRoot = GetTopVcRoot("content");
                    if (contentRoot != null &&
                        (contentRoot.name == "TutorialArrow" || contentRoot.name == "TutorialArrowPart"))
                    {
                        dialogRoot = contentRoot;
                        _activeManager = "content";
                    }
                }
                if (dialogRoot == null)
                {
                    if (DiagnosticPolicy.ShouldCollect(Main.DebugMode))
                        MelonLogger.Msg("[Dialog] No top dialog VC found");
                    return;
                }

                if (DiagnosticPolicy.ShouldCollect(Main.DebugMode))
                {
                    MelonLogger.Msg($"[Dialog] Scanning dialog root: {dialogRoot.name}");
                    LogDialogVcType(dialogRoot.name);
                    DumpDialogDiagnostics(dialogRoot);
                }

                // Read and announce dialog text first (Say to interrupt "Dialog" announcement).
                // Skip re-announcing identical text on retry scans.
                string dialogText = ReadDialogText(dialogRoot);
                if (!string.IsNullOrEmpty(dialogText) && dialogText != _lastDialogText)
                {
                    AnnounceDialogText(dialogText);
                }

                // Find sliders in the dialog hierarchy (including inactive — just loaded)
                FindSliders(dialogRoot);

                // Find clickable buttons in the dialog hierarchy
                FindButtons(dialogRoot);

                // Find section headers (e.g. "Character Unlock Missions", "Stage Missions")
                // and insert them in DOM order among the button items
                FindCategoryHeaders(dialogRoot);
                AddArticleLines(dialogRoot);
                AddHtjsonTableRows(dialogRoot);

                // Switch toggles whose only graphic is a "Background" image,
                // and YgomTabButton tabs (no Selectable): the graphic scan
                // above misses both (DialogHandler.Controls.cs)
                AddSwitchToggles(dialogRoot);
                AddItemWidgets(dialogRoot);
                AddTabButtons(dialogRoot);
                RefineSettingsDialog(dialogRoot);
                RefineSectionedDialog(dialogRoot);

                // Character list / filter dialog: replace the bare "LV: 23"
                // cell labels with character names resolved from the VC's data
                ApplyCharaFilterLabels(dialogRoot);

                // Deck accessory dialogs (sleeve / mat / ace card): name the
                // image-only grid cells and preview buttons from the VC data
                ApplyAccessoryLabels(dialogRoot);

                // Auto Deck Build dialog: name the All/Rest/skill toggles with
                // their current selected state and the deck-size/advanced
                // controls from the VC's own live data
                ApplyAutoDeckLabels(dialogRoot);

                // If top VC has nothing (empty overlay like TutorialArrowPart),
                // dismiss it or pass through so other handlers can run
                if (_items.Count == 0 && string.IsNullOrEmpty(dialogText))
                {
                    if (IsTutorialArrowOnTop())
                    {
                        // If a real dialog VC sits below the overlay in the dialog
                        // manager, dismiss the overlay so that dialog becomes
                        // accessible. Only for dialog manager — content-manager
                        // arrows (Duel Trials quiz banners) must not be touched.
                        if (_activeManager == "dialog" && HasDialogBeneathArrow())
                        {
                            MelonLogger.Msg("[Dialog] TutorialArrow overlay over real dialog — dismissing");
                            DismissTutorialArrowOverlay();
                        }
                        // Standalone arrow (nothing below) or content manager:
                        // passthrough logic in Update() handles it.
                        return;
                    }

                    var managerRoot = GetManagerRoot("dialog");
                    if (managerRoot != null && managerRoot != dialogRoot)
                    {
                        MelonLogger.Msg($"[Dialog] Top VC empty, falling back to manager root");
                        dialogRoot = managerRoot;

                        dialogText = ReadDialogText(dialogRoot);
                        if (!string.IsNullOrEmpty(dialogText) && dialogText != _lastDialogText)
                        {
                            AnnounceDialogText(dialogText);
                        }

                        FindSliders(dialogRoot);
                        FindButtons(dialogRoot);
                        FindCategoryHeaders(dialogRoot);
                        AddArticleLines(dialogRoot);
                    }
                }

                // Collapse duplicate Htjson list rows (missions, reward lists)
                // and give their Info buttons row context before reporting.
                TidyHtjsonListItems();
                DisambiguateDuplicateLabels();

                MelonLogger.Msg($"[Dialog] Found {_items.Count} interactive items");

                _dialogRoot = dialogRoot;

                // If dialog has tabs, announce the active tab name
                string activeTabName = GetActiveTabName(dialogRoot);
                if (activeTabName != null)
                    ScreenReader.SayQueued(activeTabName + " tab");

                // Debug: dump non-button text elements and datapaths to discover
                // category headers and mission data structure
                if (Main.DebugMode && activeTabName != null)
                    DumpCategoryStructure(dialogRoot);

                if (_items.Count > 0)
                {
                    _textMode = false;
                    ScreenReader.SayQueued(Loc.Get("dialog_buttons", _items.Count));
                    AnnounceCurrentItem(queued: true);
                }
                else if (!string.IsNullOrEmpty(dialogText))
                {
                    // Text found but no buttons — enter text mode
                    _textMode = true;
                    _lastDialogText = dialogText;
                    ScreenReader.SayQueued(Loc.Get("dialog_text_mode"));
                }
                else
                {
                    ScreenReader.SayQueued(Loc.Get("dialog_no_buttons"));
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ScanDialog error: {ex.Message}");
            }
        }

        /// <summary>
        /// Dumps diagnostic info for the dialog: toggles, button states, special VCs.
        /// Helps debug cases where buttons appear but don't respond (e.g. Privacy Notice).
        /// </summary>
        /// <summary>
        /// Debug: dumps text elements and HtjsonNode datapaths to discover
        /// mission category headers and grouping structure.
        /// </summary>
        private void DumpCategoryStructure(GameObject root)
        {
            try
            {
                MelonLogger.Msg("[Dialog][CatDump] === Category Structure Dump ===");

                // Dump all active Text elements with their hierarchy paths
                var texts = root.GetComponentsInChildren<Text>(true);
                if (texts != null)
                {
                    foreach (var text in texts)
                    {
                        if (text == null || text.gameObject == null) continue;
                        if (!text.gameObject.activeInHierarchy) continue;
                        string val = LabelExtractor.StripRichText(text.text);
                        if (string.IsNullOrWhiteSpace(val) || val.Length < 2) continue;
                        if (val.All(char.IsDigit)) continue;

                        // Check if this text element is part of a Selectable (button)
                        var selectable = text.GetComponentInParent<Selectable>();
                        string kind = selectable != null ? "BTN-TEXT" : "LABEL";

                        MelonLogger.Msg($"[Dialog][CatDump] [{kind}] \"{val}\" path={GetGameObjectPath(text.gameObject)}");
                    }
                }

                // Dump HtjsonNode datapaths from scanned items
                foreach (var item in _items)
                {
                    if (item.Go == null) continue;
                    try
                    {
                        var current = item.Go.transform;
                        int depth = 0;
                        while (current != null && depth < 3)
                        {
                            var node = current.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>();
                            if (node != null && node.replaceParam != null)
                            {
                                Il2CppSystem.Object dpVal;
                                if (node.replaceParam.TryGetValue("%datapath%", out dpVal) && dpVal != null)
                                {
                                    MelonLogger.Msg($"[Dialog][CatDump] DATAPATH \"{item.Label}\" -> {dpVal}");
                                    break;
                                }
                            }
                            current = current.parent;
                            depth++;
                        }
                    }
                    catch { }
                }

                MelonLogger.Msg("[Dialog][CatDump] === End Dump ===");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog][CatDump] Error: {ex.Message}");
            }
        }

        private void DumpDialogDiagnostics(GameObject root)
        {
            try
            {
                // Check for PolicySettingsDialogViewController anywhere in the hierarchy
                var policyVc = root.GetComponentInChildren<Il2CppYgomGame.Settings.PolicySettingsDialogViewController>(true);
                if (policyVc != null)
                {
                    MelonLogger.Msg($"[Dialog][Diag] PolicySettingsDialogVC FOUND");
                    MelonLogger.Msg($"[Dialog][Diag]   optionCheck GO: {(policyVc.optionCheck != null ? policyVc.optionCheck.name : "null")}");
                    MelonLogger.Msg($"[Dialog][Diag]   optionDesc GO: {(policyVc.optionDesc != null ? policyVc.optionDesc.name : "null")}");
                    if (policyVc.optionCheck != null)
                    {
                        var toggle = policyVc.optionCheck.GetComponent<Toggle>();
                        if (toggle != null)
                            MelonLogger.Msg($"[Dialog][Diag]   optionCheck Toggle: isOn={toggle.isOn}, interactable={toggle.interactable}");
                        else
                            MelonLogger.Msg($"[Dialog][Diag]   optionCheck has no Toggle component");
                    }
                }

                // Also check the manager root (PolicyVC may not be on top VC)
                var managerRoot = GetManagerRoot("dialog");
                if (managerRoot != null && managerRoot != root)
                {
                    var policyVc2 = managerRoot.GetComponentInChildren<Il2CppYgomGame.Settings.PolicySettingsDialogViewController>(true);
                    if (policyVc2 != null && policyVc2 != policyVc)
                        MelonLogger.Msg($"[Dialog][Diag] PolicySettingsDialogVC found on manager root (not top VC)");
                }

                // Dump all Toggles in the dialog
                var toggles = root.GetComponentsInChildren<Toggle>(true);
                if (toggles != null && toggles.Length > 0)
                {
                    MelonLogger.Msg($"[Dialog][Diag] Found {toggles.Length} Toggle(s):");
                    foreach (var t in toggles)
                    {
                        if (t == null) continue;
                        MelonLogger.Msg($"[Dialog][Diag]   Toggle: {t.gameObject.name} isOn={t.isOn} interactable={t.interactable} path={GetGameObjectPath(t.gameObject)}");
                    }
                }

                // Dump all Buttons with their interactable state
                var buttons = root.GetComponentsInChildren<Button>(true);
                if (buttons != null && buttons.Length > 0)
                {
                    MelonLogger.Msg($"[Dialog][Diag] Found {buttons.Length} Button(s):");
                    foreach (var b in buttons)
                    {
                        if (b == null) continue;
                        string label = LabelExtractor.GetLabel(b.gameObject);
                        MelonLogger.Msg($"[Dialog][Diag]   Button: \"{label}\" ({b.gameObject.name}) interactable={b.interactable} path={GetGameObjectPath(b.gameObject)}");
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog][Diag] Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Reads all text content from the dialog hierarchy.
        /// </summary>
        private string ReadDialogText(GameObject root)
        {
            // Settings: every text belongs to a control row and is read with
            // that control; only the title is dialog text.
            if (root != null && root.name == "SettingsDialog")
                return SettingsDialogTitle(root);
            // Sectioned dialogs: every text is a heading or part of a control.
            if (IsSectionedDialog(root))
                return DialogTitleText(root);

            var parts = new List<string>();

            // Tables are read row by row as items; the title names whose
            // results they are (KC Cup Points: the player).
            var tables = root != null ? FindHtjsonTables(root) : new List<HtjsonTable>();
            if (tables.Count > 0)
            {
                string title = HtjsonDialogTitle(root);
                if (title != null) parts.Add(title);
            }

            // Try YgomTextAccessor first (game's text system)
            try
            {
                var ytas = root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(true);
                if (ytas != null)
                {
                    foreach (var text in ytas)
                    {
                        if (text == null) continue;
                        if (text.gameObject != null && !text.gameObject.activeInHierarchy) continue;
                        if (IsInPullDownEntry(text.transform)) continue;
                        if (tables.Count > 0 && IsInTable(text.transform, tables)) continue;
                        // Objectives are read with their mission row's reward item.
                        if (LabelExtractor.IsMissionRowText(text.transform)) continue;
                        string t = LabelExtractor.StripRichText(text.text);
                        if (string.IsNullOrWhiteSpace(t) || t.Length < 2) continue;
                        if (t.All(char.IsDigit)) continue;
                        if (!parts.Contains(t))
                            parts.Add(t);
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ReadDialogText YTA error: {ex.Message}");
            }

            // Also try Unity Text as fallback
            if (parts.Count == 0)
            {
                try
                {
                    var texts = root.GetComponentsInChildren<Text>(true);
                    if (texts != null)
                    {
                        foreach (var text in texts)
                        {
                            if (text == null) continue;
                            if (text.gameObject != null && !text.gameObject.activeInHierarchy) continue;
                            if (IsInPullDownEntry(text.transform)) continue;
                            string t = LabelExtractor.StripRichText(text.text);
                            if (string.IsNullOrWhiteSpace(t) || t.Length < 2) continue;
                            if (t.All(char.IsDigit)) continue;
                            if (!parts.Contains(t))
                                parts.Add(t);
                        }
                    }
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"[Dialog] ReadDialogText Text error: {ex.Message}");
                }
            }

            return LabelExtractor.JoinSentences(parts);
        }

        /// <summary>
        /// True below a PullDown entry: its text is read as the entry's label,
        /// so it is not repeated as dialog text.
        /// </summary>
        private static bool IsInPullDownEntry(Transform t)
        {
            for (; t != null; t = t.parent)
                if (t.name.Contains("PullDownEntry")) return true;
            return false;
        }

        /// <summary>
        /// Scans for category/section headers (Text inside "div" parent) and
        /// inserts them into _items in DOM order relative to existing items.
        /// Called after FindButtons so headers interleave correctly with content.
        /// </summary>
        private void FindCategoryHeaders(GameObject root)
        {
            try
            {
                var texts = root.GetComponentsInChildren<Text>(true);
                if (texts == null || texts.Length == 0) return;

                // Collect header candidates
                var headers = new List<DialogItem>();
                var processed = new HashSet<GameObject>();
                foreach (var item in _items)
                    processed.Add(item.Go);

                foreach (var text in texts)
                {
                    if (text == null || text.gameObject == null) continue;
                    if (!text.gameObject.activeInHierarchy) continue;

                    var go = text.gameObject;
                    if (processed.Contains(go)) continue;

                    // Category header pattern: GO named "text" inside a "div"
                    // parent, or inside a section title bar (vl with the
                    // MenuUseInfoBase2 sprite: "Recommended Replays").
                    // Tag chips (GUI_Customaize_SelectTitle* divs: "GR
                    // Festival Duels", "★52") are row details, not headers.
                    if (go.name != "text") continue;
                    var parentTr = go.transform.parent;
                    if (parentTr == null) continue;
                    string parentSprite = null;
                    try { parentSprite = parentTr.GetComponent<Image>()?.sprite?.name; } catch { }
                    bool titleBar = parentTr.name == "vl" && parentSprite == "GUI_T_MenuUseInfoBase2";
                    if (parentTr.name != "div" && !titleBar) continue;
                    if (parentSprite != null && parentSprite.StartsWith("GUI_Customaize_SelectTitle")) continue;

                    string headerText = LabelExtractor.StripRichText(text.text);
                    if (string.IsNullOrEmpty(headerText) || headerText.Length < 3) continue;
                    if (LabelExtractor.IsPlaceholderText(headerText)) continue;

                    processed.Add(go);
                    headers.Add(new DialogItem
                    {
                        Go = go,
                        Label = headerText,
                        Type = ItemType.Header
                    });
                    MelonLogger.Msg($"[Dialog] Header: \"{headerText}\" path={GetGameObjectPath(go)}");
                }

                if (headers.Count == 0) return;

                // Build DOM order index: map each GO to its depth-first position
                var allTransforms = root.GetComponentsInChildren<Transform>(true);
                var domIndex = new Dictionary<GameObject, int>();
                for (int i = 0; i < allTransforms.Length; i++)
                {
                    if (allTransforms[i] != null && allTransforms[i].gameObject != null)
                        domIndex[allTransforms[i].gameObject] = i;
                }

                // Insert headers at correct positions among existing items
                foreach (var header in headers)
                {
                    int headerIdx;
                    if (!domIndex.TryGetValue(header.Go, out headerIdx))
                    {
                        _items.Add(header);
                        continue;
                    }

                    // Find the first existing item that comes AFTER this header in DOM
                    int insertAt = _items.Count;
                    for (int i = 0; i < _items.Count; i++)
                    {
                        int itemIdx;
                        if (domIndex.TryGetValue(_items[i].Go, out itemIdx) && itemIdx > headerIdx)
                        {
                            insertAt = i;
                            break;
                        }
                    }
                    _items.Insert(insertAt, header);
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] FindCategoryHeaders error: {ex.Message}");
            }
        }

        private void FindSliders(GameObject root)
        {
            try
            {
                var sliders = root.GetComponentsInChildren<Slider>(true);
                if (sliders == null) return;

                foreach (var slider in sliders)
                {
                    if (slider == null) continue;
                    var go = slider.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;

                    string label = LabelExtractor.GetSliderLabel(slider);
                    _items.Add(new DialogItem
                    {
                        Go = go,
                        Label = label,
                        Type = ItemType.Slider,
                        SliderComponent = slider
                    });

                    MelonLogger.Msg($"[Dialog] Slider: \"{label}\" value={slider.value} min={slider.minValue} max={slider.maxValue} wholeNumbers={slider.wholeNumbers}");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] FindSliders error: {ex.Message}");
            }
        }

        private void FindButtons(GameObject root)
        {
            try
            {
                // Find all Graphics with raycastTarget in dialog hierarchy
                var graphics = root.GetComponentsInChildren<Graphic>(true);
                if (graphics == null) return;

                // Track which GOs we've already processed
                var processed = new HashSet<GameObject>();
                foreach (var item in _items)
                    processed.Add(item.Go);

                foreach (var graphic in graphics)
                {
                    if (graphic == null) continue;
                    if (!graphic.raycastTarget) continue;

                    var go = graphic.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    if (processed.Contains(go)) continue;

                    // Skip non-interactive elements (backgrounds, layouts, masks).
                    // Layout names only when the GO has no interactable
                    // Selectable: Duel Column article rows are "vl" buttons.
                    string goName = go.name.ToLower();
                    var ownSelectable = go.GetComponent<Selectable>();
                    bool clickable = ownSelectable != null && ownSelectable.interactable
                        && !HasClickableDescendant(go);
                    if (((goName == "vl" || goName == "hl") && !clickable)
                        || goName == "background"
                        || goName == "mask" || goName == "fillbg" || goName == "fill"
                        || goName == "fillmask" || goName == "handle"
                        || goName == "handleslidearea" || goName == "fillarea"
                        || goName == "slidingarea" || goName == "frame"
                        || goName == "bgcover" || goName == "titleset")
                        continue;

                    // Skip slider sub-elements (already handled as Slider)
                    if (IsChildOfSlider(go, root)) continue;

                    // Must look like a button — has a Selectable, or has "btn"/"button" in name,
                    // or is an Image with text children
                    bool isButton = false;
                    string label = null;

                    var selectable = go.GetComponent<Selectable>();
                    bool nameLooksInteractive = goName.Contains("btn")
                        || goName.Contains("button")
                        || goName.Contains("close")
                        || goName.Contains("ok");
                    bool selectedTab = false;
                    try
                    {
                        selectedTab = selectable != null
                            && !selectable.interactable
                            && IsTabButton(go);
                    }
                    catch { }
                    isButton = DialogControlPolicy.ShouldInclude(
                        selectable != null,
                        selectable?.interactable == true,
                        nameLooksInteractive,
                        selectedTab);
                    if (!isButton) continue;

                    // PullDown: the dimmed background is a close-on-tap button
                    // (Cancel / Escape do the same), and some lists carry a
                    // blank template row. Neither is an option.
                    if (go.name == "PullDown" && go.GetComponent<Il2CppYgomGame.Menu.PullDownViewController>() != null)
                        continue;
                    // Scrollbars only mirror the list position
                    if (go.GetComponent<Scrollbar>() != null) continue;
                    if (LabelExtractor.IsBlankPullDownEntry(go)) continue;

                    label = LabelExtractor.GetLabel(go);
                    if (string.IsNullOrEmpty(label)) label = go.name;

                    processed.Add(go);

                    // Annotate tab buttons so users can distinguish tabs from content
                    try
                    {
                        if (IsTabButton(go))
                        {
                            var sel = go.GetComponent<Selectable>();
                            label += (sel != null && !sel.interactable) ? ", selected tab" : ", tab";
                        }
                    }
                    catch { }

                    _items.Add(new DialogItem
                    {
                        Go = go,
                        Label = label,
                        Type = ItemType.Button
                    });

                    // Per-item log is diagnostic only. Guard it (and the path
                    // walk it needs) behind debug mode — a long list like the
                    // World missions tab otherwise pays hundreds of synchronous
                    // disk writes per scan, which stalls the populate.
                    if (Main.DebugMode)
                        MelonLogger.Msg($"[Dialog] Button: \"{label}\" ({go.name}) path={GetGameObjectPath(go)}");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] FindButtons error: {ex.Message}");
            }
        }

        /// <summary>
        /// True when an active, interactable Selectable sits below the GO. A
        /// clickable layout container (vl / hl) counts as a row of its own
        /// only when nothing inside it is clickable — otherwise its inner
        /// buttons already represent it.
        /// </summary>
        private static bool HasClickableDescendant(GameObject go)
        {
            foreach (var s in go.GetComponentsInChildren<Selectable>(false))
            {
                if (s == null || s.gameObject == go) continue;
                if (s.interactable) return true;
            }
            return false;
        }

        /// <summary>
        /// Htjson list rows (missions, reward lists) render each entry as three
        /// overlapping interactive elements: a TextArea (the readable,
        /// actionable row — activating it already invokes the sibling
        /// ButtonSet), its sibling ButtonSet (same label and action), and a
        /// child "Info" button (the "i" icon that opens details about that
        /// row's subject). Left as-is this triples the nav stops per row (the
        /// World missions tab reached ~210 items this way) and leaves every
        /// Info button announced as a bare, context-free "Info".
        ///
        /// This drops each ButtonSet whose TextArea sibling is present (a pure
        /// duplicate — zero loss, activation still works) and relabels each
        /// Info button with the row it belongs to, so it stays reachable but
        /// self-describing ("&lt;mission&gt;, more info"). Standalone ButtonSets
        /// (no paired TextArea, e.g. an "OK" button) and orphan Info buttons
        /// are left untouched.
        /// </summary>
        private void TidyHtjsonListItems()
        {
            try
            {
                if (_items.Count == 0) return;

                // Map each kept TextArea row to its label. A ButtonSet under the
                // same parent is that row's duplicate actuator; an Info button
                // nested under the TextArea belongs to that same row.
                var textAreaParents = new HashSet<Transform>();
                var rowLabelByTextArea = new Dictionary<Transform, string>();
                foreach (var item in _items)
                {
                    if (item.Go == null || IsReadOnly(item)) continue;
                    if (item.Go.name != "TextArea") continue;
                    var t = item.Go.transform;
                    var p = t.parent;
                    if (p != null) textAreaParents.Add(p);
                    rowLabelByTextArea[t] = item.Label;
                }
                if (textAreaParents.Count == 0) return;

                int before = _items.Count;
                _items.RemoveAll(it =>
                {
                    if (it.Go == null || IsReadOnly(it)) return false;
                    if (it.Go.name != "ButtonSet") return false;
                    var p = it.Go.transform.parent;
                    return p != null && textAreaParents.Contains(p);
                });

                int removed = before - _items.Count;
                if (removed > 0)
                    MelonLogger.Msg($"[Dialog] Collapsed {removed} duplicate ButtonSet row(s)");

                // Relabel Info buttons with their owning row's text.
                int relabeled = 0;
                foreach (var it in _items)
                {
                    if (it.Go == null || IsReadOnly(it)) continue;
                    if (it.Go.name != "InfoButton") continue;

                    // Walk up to the ancestor TextArea that owns this Info icon.
                    string rowLabel = null;
                    var cur = it.Go.transform.parent;
                    for (int d = 0; d < 5 && cur != null; d++, cur = cur.parent)
                    {
                        if (rowLabelByTextArea.TryGetValue(cur, out var lbl))
                        {
                            rowLabel = lbl;
                            break;
                        }
                    }
                    if (string.IsNullOrEmpty(rowLabel)) continue;

                    it.Label = Loc.Get("dialog_row_info", rowLabel);
                    relabeled++;
                }
                if (relabeled > 0)
                    MelonLogger.Msg($"[Dialog] Labeled {relabeled} Info button(s) with row context");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] TidyHtjsonListItems error: {ex.Message}");
            }
        }

        /// <summary>Headings and article lines: read, never activated.</summary>
        private static bool IsReadOnly(DialogItem item)
            => item.Type == ItemType.Header || item.Type == ItemType.Text;

        /// <summary>
        /// Duel Column articles (Htjson dialogs drawn as chat balloons,
        /// GUI_T_Balloon* sprites): the conversation and the notes are plain
        /// text, so the button scan only finds the few balloons that open an
        /// extra-info popup. Add every remaining text line as a read-only
        /// item in reading order, and give the clickable balloons their full
        /// line plus "more info". Other dialogs are left alone.
        /// </summary>
        private void AddArticleLines(GameObject root)
        {
            try
            {
                bool article = false;
                foreach (var img in root.GetComponentsInChildren<Image>(false))
                    if (img.sprite != null && img.sprite.name.StartsWith("GUI_T_Balloon")) { article = true; break; }
                if (!article) return;

                // Clickable balloons: full line instead of the first line.
                foreach (var it in _items)
                {
                    if (it.Go == null || IsReadOnly(it)) continue;
                    bool infoBalloon = false;
                    foreach (var img in it.Go.GetComponentsInChildren<Image>(false))
                        if (img.sprite != null && img.sprite.name.StartsWith("GUI_T_Balloon") && img.sprite.name.EndsWith("_Info")) { infoBalloon = true; break; }
                    if (!infoBalloon) continue;
                    string full = JoinTexts(it.Go);
                    if (!string.IsNullOrEmpty(full)) it.Label = Loc.Get("dialog_row_info", full);
                }

                var allTransforms = root.GetComponentsInChildren<Transform>(true);
                var domIndex = new Dictionary<GameObject, int>();
                for (int i = 0; i < allTransforms.Length; i++)
                    if (allTransforms[i] != null) domIndex[allTransforms[i].gameObject] = i;

                var owners = new List<Transform>();
                foreach (var it in _items)
                    if (it.Go != null) owners.Add(it.Go.transform);

                int added = 0;
                foreach (var t in root.GetComponentsInChildren<Text>(false))
                {
                    if (t == null || t.gameObject.name != "text") continue;
                    string line = CleanLine(t.text);
                    if (string.IsNullOrEmpty(line)) continue;
                    if (System.Text.RegularExpressions.Regex.IsMatch(line, @"^\d+\s*/\s*\d+$")) continue; // pager counter
                    bool owned = false;
                    foreach (var o in owners)
                        if (t.transform == o || t.transform.IsChildOf(o)) { owned = true; break; }
                    if (owned) continue;

                    var item = new DialogItem { Go = t.gameObject, Label = line, Type = ItemType.Text };
                    int idx = domIndex.TryGetValue(t.gameObject, out var d) ? d : int.MaxValue;
                    int insertAt = _items.Count;
                    for (int i = 0; i < _items.Count; i++)
                    {
                        if (_items[i].Go != null && domIndex.TryGetValue(_items[i].Go, out var di) && di > idx)
                        {
                            insertAt = i;
                            break;
                        }
                    }
                    _items.Insert(insertAt, item);
                    owners.Add(t.transform);
                    added++;
                }
                if (added > 0) MelonLogger.Msg($"[Dialog] Added {added} article text line(s)");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] AddArticleLines error: {ex.Message}");
            }
        }

        private static string CleanLine(string raw)
        {
            string s = LabelExtractor.StripRichText(raw);
            if (string.IsNullOrEmpty(s)) return null;
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
            return s.Length > 0 ? s : null;
        }

        private static string JoinTexts(GameObject go)
        {
            var parts = new List<string>();
            foreach (var t in go.GetComponentsInChildren<Text>(false))
            {
                string line = CleanLine(t.text);
                if (line != null) parts.Add(line);
            }
            return parts.Count > 0 ? string.Join(" ", parts) : null;
        }

        /// <summary>
        /// Rows that share an action label (Items dialog: "Go to Shop" under
        /// both Bonus Duelist and Master Gate Key) are indistinguishable when
        /// read one by one. Prefix each such button with its row's context:
        /// the short texts of the lowest ancestor level at which the rows'
        /// texts differ.
        /// </summary>
        private void DisambiguateDuplicateLabels()
        {
            try
            {
                var groups = new Dictionary<string, List<DialogItem>>();
                foreach (var it in _items)
                {
                    if (it.Go == null || IsReadOnly(it) || string.IsNullOrEmpty(it.Label)) continue;
                    if (!groups.TryGetValue(it.Label, out var list))
                        groups[it.Label] = list = new List<DialogItem>();
                    list.Add(it);
                }
                foreach (var kv in groups)
                {
                    if (kv.Value.Count < 2) continue;
                    // Climb from the button until the rows' texts differ:
                    // Items dialog rows differ by title one level up, Replays
                    // rows only by the player names a level further.
                    for (int depth = 1; depth <= 4; depth++)
                    {
                        var contexts = new List<string>();
                        foreach (var it in kv.Value) contexts.Add(RowContext(it.Go, depth));
                        if (contexts.Contains(null) || new HashSet<string>(contexts).Count < contexts.Count)
                            continue;
                        for (int i = 0; i < kv.Value.Count; i++)
                            kv.Value[i].Label = Loc.Get("dialog_row_action", contexts[i], kv.Key);
                        MelonLogger.Msg($"[Dialog] Gave {kv.Value.Count} \"{kv.Key}\" buttons row context (depth {depth})");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] DisambiguateDuplicateLabels error: {ex.Message}");
            }
        }

        /// <summary>
        /// Short texts (40 chars or less) under the button's ancestor at
        /// the given depth, outside the button itself, joined in order.
        /// </summary>
        private static string RowContext(GameObject button, int depth)
        {
            var cur = button.transform;
            for (int d = 0; d < depth && cur != null; d++) cur = cur.parent;
            if (cur == null) return null;
            var parts = new List<string>();
            foreach (var t in cur.GetComponentsInChildren<Text>(false))
            {
                if (t.transform.IsChildOf(button.transform)) continue;
                string s = LabelExtractor.StripRichText(t.text)?.Trim();
                if (string.IsNullOrEmpty(s) || s.Length > 40 || parts.Contains(s)) continue;
                parts.Add(System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " "));
            }
            // More than a handful of texts is no longer a row but a whole
            // page section (event info: the first of two "How to unlock"
            // buttons got every text of the page). No context then.
            if (parts.Count > 5) return null;
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }

        /// <summary>
        /// Character list / filter dialog (CharaFilterDialogViewController):
        /// the grid cells carry no text except a small "LV: n" label, so the
        /// generic scan announces levels only (v10.9.0 user report,
        /// 2026-07-10). Resolve each cell's character id from the VC's own
        /// data (activeSeries ordering, then the per-series cid list) and
        /// relabel the cell items "name, LV: n". Trailing cells beyond the
        /// data are empty grid fillers and get removed.
        /// </summary>
        private void ApplyCharaFilterLabels(GameObject dialogRoot)
        {
            try
            {
                var vc = dialogRoot.GetComponent<
                    Il2CppYgomGame.Menu.CharaFilterDialogViewController>();
                if (vc == null) return;

                // Flatten the dialog's chara data in display order.
                var cids = new List<int>();
                var actives = vc.activeSeries;
                var charas = vc.charas;
                if (actives == null || charas == null) return;
                for (int i = 0; i < actives.Count; i++)
                {
                    if (charas.TryGetValue(actives[i], out var list) && list != null)
                    {
                        for (int j = 0; j < list.Count; j++)
                            cids.Add(list[j]);
                    }
                }
                if (cids.Count == 0) return;

                // Rows sit under contentRoot in sibling order; each row's
                // buttons[] are the cells, filled left to right.
                var content = vc.contentRoot;
                if (content == null) return;

                var rows = new List<Il2CppYgomGame.Menu.CharaFilterRow>();
                for (int i = 0; i < content.childCount; i++)
                {
                    var row = content.GetChild(i)?.GetComponent<
                        Il2CppYgomGame.Menu.CharaFilterRow>();
                    if (row != null && row.gameObject.activeInHierarchy)
                        rows.Add(row);
                }
                if (rows.Count == 0) return;

                int flat = 0;
                var fillerCells = new List<GameObject>();
                foreach (var row in rows)
                {
                    var buttons = row.buttons;
                    var levels = row.levels;
                    if (buttons == null) continue;

                    for (int c = 0; c < buttons.Length; c++)
                    {
                        var go = buttons[c]?.gameObject;
                        if (go == null || !go.activeInHierarchy) continue;

                        int itemIdx = _items.FindIndex(it => it.Go == go);

                        if (flat >= cids.Count)
                        {
                            // Grid filler after the last real character.
                            if (itemIdx >= 0) fillerCells.Add(go);
                            continue;
                        }

                        int cid = cids[flat];
                        flat++;
                        if (itemIdx < 0) continue;

                        string name = ResolveCharaName(cid);
                        if (string.IsNullOrEmpty(name)) continue;

                        string lv = null;
                        try
                        {
                            if (levels != null && c < levels.Length)
                                lv = levels[c]?.text;
                        }
                        catch { }

                        _items[itemIdx].Label = string.IsNullOrWhiteSpace(lv)
                            ? name : $"{name}, {lv.Trim()}";
                        // The highlight frame is added under the picked cell
                        var cursor = go.transform.Find("HomeCharaSelectCursor(Clone)");
                        if (cursor != null && cursor.gameObject.activeInHierarchy)
                            _items[itemIdx].Label += ", " + Loc.Get("label_selected");
                        DebugLogger.Log(LogCategory.Handler, "Dialog",
                            $"CharaFilter cell {flat - 1}: cid={cid} -> " +
                            $"\"{_items[itemIdx].Label}\"");
                    }
                }

                if (fillerCells.Count > 0)
                    _items.RemoveAll(it => fillerCells.Contains(it.Go));

                if (flat < cids.Count)
                {
                    // More characters than instantiated cells — the scroll
                    // view recycles rows. Off-screen entries are unreachable
                    // for now; log so the limitation is visible in reports.
                    DebugLogger.Log(LogCategory.Handler, "Dialog",
                        $"CharaFilter: {cids.Count - flat} of {cids.Count} " +
                        $"charas beyond the instantiated rows");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ApplyCharaFilterLabels error: {ex.Message}");
            }
        }

        /// <summary>True for a cell of the character list grid.</summary>
        private static bool IsCharaFilterCell(GameObject go)
        {
            try { return go != null && go.GetComponentInParent<Il2CppYgomGame.Menu.CharaFilterRow>() != null; }
            catch { return false; }
        }

        /// <summary>
        /// After a press on a stateful control: the character list relabels
        /// its cells (selection mark) and other buttons (CLOSE becomes
        /// CONFIRM); the Settings dialog rebuilds its row labels (switch and
        /// mute state). Then reads the focused item.
        /// </summary>
        private void RefreshLabelsInPlace()
        {
            bool silent = _relabelSilent;
            _relabelSilent = false;
            var root = GetTopVcRoot(_activeManager);
            if (root == null) return;
            if (root.name == "SettingsDialog")
            {
                RefineSettingsDialog(root, reorder: false);
                if (!silent) AnnounceCurrentItem();
                return;
            }
            foreach (var it in _items)
            {
                if (it.Type != ItemType.Button || !LabelExtractor.IsAlive(it.Go) || IsCharaFilterCell(it.Go))
                    continue;
                string label = LabelExtractor.GetLabel(it.Go);
                if (!string.IsNullOrEmpty(label)) it.Label = label;
            }
            ApplyCharaFilterLabels(root);
            RefineSectionedDialog(root, insertHeadings: false);
            if (!silent) AnnounceCurrentItem();
            // A press can enable a button (foil order: CONFIRM once all four
            // are placed).
            if (IsRefinedDialog(root)) AddNewlyEnabledButtons();
        }

        /// <summary>Resolves a character id to a display name via CharaUtil.</summary>
        private static string ResolveCharaName(int cid)
        {
            if (cid <= 0) return null;
            foreach (var resolver in new Func<int, string>[]
            {
                Il2CppYgomGame.Utility.CharaUtil.GetNameWithSeries,
                Il2CppYgomGame.Utility.CharaUtil.GetNameAndSeries,
                Il2CppYgomGame.Utility.CharaUtil.GetName
            })
            {
                try
                {
                    string v = resolver(cid);
                    if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// Deck accessory dialogs: the sleeve/mat picker cells and preview
        /// buttons are image-only, so the generic scan yields bare GO names.
        /// Detects the three accessory VCs and relabels their items from the
        /// VC's own data (SleeveUtil / MatUtil name resolvers).
        /// </summary>
        private void ApplyAccessoryLabels(GameObject dialogRoot)
        {
            try
            {
                var hub = dialogRoot.GetComponent<
                    Il2CppYgomGame.Deck.AccessoryDialogViewController>();
                if (hub != null)
                {
                    ApplyAccessoryHubLabels(hub);
                    return;
                }

                var list = dialogRoot.GetComponent<
                    Il2CppYgomGame.Customize.AccessoriesListDialogViewController>();
                if (list != null)
                {
                    ApplyAccessoriesListLabels(list);
                    return;
                }

                var confirm = dialogRoot.GetComponent<
                    Il2CppYgomGame.Customize.AccessoryChangeConfirmDialogViewController>();
                if (confirm != null)
                    ApplyAccessoryConfirmLabels(confirm);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ApplyAccessoryLabels error: {ex.Message}");
            }
        }

        /// <summary>
        /// AccessoryDialogViewController (deck editor accessory hub): labels
        /// the sleeve/mat/ace-card preview buttons with the currently equipped
        /// item's name so the user hears what is set before changing it.
        /// </summary>
        private void ApplyAccessoryHubLabels(
            Il2CppYgomGame.Deck.AccessoryDialogViewController vc)
        {
            // GetName output is self-describing ("Card Sleeves: Default" /
            // "Game Mat: Default" — 2026-07-11 log), so only wrap it in our
            // category prefix when resolution fell back to the raw id.
            string sleeveName = BuildAccessoryLabel("accessory_sleeve",
                Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE.Sleeve,
                vc.sleeveId);
            string matName = BuildAccessoryLabel("accessory_mat",
                Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE.Mat,
                vc.matId);
            string aceName = null;
            try { aceName = vc.aceCardName?.text; } catch { }

            DebugLogger.Log(LogCategory.Handler, "Dialog",
                $"Accessory hub: deckId={vc.deckId} sleeveId={vc.sleeveId} " +
                $"matId={vc.matId} locked={vc.isLocked}");

            Transform sleeveTf = null, matTf = null, aceTf = null;
            try { sleeveTf = vc.sleeveImage?.transform; } catch { }
            try { matTf = vc.matImage?.transform; } catch { }
            try { aceTf = vc.aceCardImage?.transform; } catch { }

            foreach (var item in _items)
            {
                if (item.Go == null) continue;
                var tf = item.Go.transform;

                // The sleeve/mat/ace-card areas are zoom PREVIEWS (they open
                // an image-only TextureImageDialog — 2026-07-11 user log).
                // The actual change flow is the game's own "Change
                // accessories" / "Change card" buttons on this dialog. Mark
                // the previews so users don't mistake them for the picker.
                if (IsSameOrRelated(tf, sleeveTf))
                    item.Label = Loc.Get("accessory_preview", sleeveName);
                else if (IsSameOrRelated(tf, matTf))
                    item.Label = Loc.Get("accessory_preview", matName);
                else if (IsSameOrRelated(tf, aceTf))
                    item.Label = Loc.Get("accessory_preview",
                        Loc.Get("accessory_ace",
                            string.IsNullOrWhiteSpace(aceName)
                                ? Loc.Get("accessory_none") : aceName.Trim()));
            }
        }

        /// <summary>
        /// AccessoriesListDialogViewController (sleeve/mat/emblem picker):
        /// maps the visible grid cells to the dialog's display-order id list
        /// (setupList) and relabels them with the accessory name, plus
        /// "current" / "new" markers. Cells beyond the data are grid fillers
        /// and get removed. Off-screen entries (ScrollRect row recycling) are
        /// unreachable — logged as a known limitation.
        /// </summary>
        private void ApplyAccessoriesListLabels(
            Il2CppYgomGame.Customize.AccessoriesListDialogViewController vc)
        {
            var ids = vc.setupList;
            if (ids == null || ids.Count == 0)
            {
                DebugLogger.Log(LogCategory.Handler, "Dialog",
                    "Accessories list: setupList empty");
                return;
            }

            string currentId = null;
            try { currentId = vc.curAccessoryId; } catch { }
            var mode = vc.Mode;

            var content = vc.scrollRect?.content;
            if (content == null) return;

            int flat = 0;
            var fillerCells = new List<GameObject>();
            for (int i = 0; i < content.childCount; i++)
            {
                var row = content.GetChild(i)?.GetComponent<
                    Il2CppYgomGame.Customize.AccessoriesListRow>();
                if (row == null || !row.gameObject.activeInHierarchy) continue;

                var buttons = row.buttons;
                if (buttons == null) continue;
                var newIcons = row.newIcons;

                for (int c = 0; c < buttons.Count; c++)
                {
                    var go = buttons[c]?.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;

                    int itemIdx = _items.FindIndex(it => it.Go == go);

                    if (flat >= ids.Count)
                    {
                        // Grid filler after the last real accessory
                        if (itemIdx >= 0) fillerCells.Add(go);
                        continue;
                    }

                    string id = ids[flat];
                    flat++;

                    // The game pads setupList to the row width with empty
                    // ids (2026-07-11 log: 2 sleeves -> ids [4000, 4080,
                    // "", "", ""]). Those cells are placeholders — drop them.
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        if (itemIdx >= 0) fillerCells.Add(go);
                        continue;
                    }

                    if (itemIdx < 0) continue;

                    string label = ResolveAccessoryName(mode, id);
                    if (!string.IsNullOrEmpty(currentId) && id == currentId)
                        label = Loc.Get("accessory_current", label);
                    try
                    {
                        if (newIcons != null && c < newIcons.Count
                            && newIcons[c] != null
                            && newIcons[c].gameObject.activeSelf)
                            label = Loc.Get("accessory_new", label);
                    }
                    catch { }

                    _items[itemIdx].Label = label;
                    DebugLogger.Log(LogCategory.Handler, "Dialog",
                        $"Accessory cell {flat - 1}: id={id} -> \"{label}\"");
                }
            }

            if (fillerCells.Count > 0)
                _items.RemoveAll(it => fillerCells.Contains(it.Go));

            DebugLogger.Log(LogCategory.Handler, "Dialog",
                $"Accessories list: mode={mode} ids={ids.Count} " +
                $"cells mapped={flat} current={currentId ?? "?"}");

            if (flat < ids.Count)
            {
                // More accessories than instantiated cells — the scroll view
                // recycles rows. Off-screen entries are unreachable for now.
                DebugLogger.Log(LogCategory.Handler, "Dialog",
                    $"Accessories list: {ids.Count - flat} of {ids.Count} " +
                    $"entries beyond the instantiated rows");
            }
        }

        /// <summary>
        /// AccessoryChangeConfirmDialogViewController: names the sleeve/mat
        /// apply-toggles (image checkboxes) with their state, and replaces
        /// junk labels on the known yes / no-change buttons. Scope buttons
        /// (this deck / character decks / series decks) carry real text
        /// labels the generic extractor already reads.
        /// </summary>
        private void ApplyAccessoryConfirmLabels(
            Il2CppYgomGame.Customize.AccessoryChangeConfirmDialogViewController vc)
        {
            Transform protectorTf = null, duelFieldTf = null,
                yesTf = null, noChangeTf = null;
            try { protectorTf = vc.protectorToggle?.transform; } catch { }
            try { duelFieldTf = vc.duelFieldToggle?.transform; } catch { }
            try { yesTf = vc.yesButton?.transform; } catch { }
            try { noChangeTf = vc.nochangeButton?.transform; } catch { }

            bool protectorOn = false, duelFieldOn = false;
            try { protectorOn = vc.protectorToggle?.isOn ?? false; } catch { }
            try { duelFieldOn = vc.duelFieldToggle?.isOn ?? false; } catch { }

            foreach (var item in _items)
            {
                if (item.Go == null) continue;
                var tf = item.Go.transform;

                if (IsSameOrRelated(tf, protectorTf))
                    item.Label = Loc.Get("accessory_confirm_sleeve_toggle",
                        Loc.Get(protectorOn ? "accessory_checked" : "accessory_unchecked"));
                else if (IsSameOrRelated(tf, duelFieldTf))
                    item.Label = Loc.Get("accessory_confirm_mat_toggle",
                        Loc.Get(duelFieldOn ? "accessory_checked" : "accessory_unchecked"));
                else if (IsSameOrRelated(tf, yesTf) && IsJunkLabel(item.Label, item.Go))
                    item.Label = Loc.Get("accessory_confirm_yes");
                else if (IsSameOrRelated(tf, noChangeTf) && IsJunkLabel(item.Label, item.Go))
                    item.Label = Loc.Get("accessory_confirm_nochange");
            }

            DebugLogger.Log(LogCategory.Handler, "Dialog",
                $"Accessory confirm: sleeveToggle={protectorOn} " +
                $"matToggle={duelFieldOn}");
        }

        /// <summary>
        /// Auto Deck Build dialog (AutoDeckDialogViewController, pushed from
        /// DeckEdit2ViewController.AutoClicked()): the All/Rest, "no card",
        /// and skill options are YgomToggle checkboxes. The generic scan
        /// yields only their static row text, with no indication of which is
        /// currently selected and no explanation when a choice is greyed
        /// out (isXSelectable=false). Also labels the advanced-options
        /// accordion toggle and the main-deck-size control from the VC's
        /// own live data. The confirm/cancel buttons at the bottom are the
        /// base CommonDialogViewController Button1-4 and are already reached
        /// by the plain generic Button scan — no special-casing needed there.
        /// </summary>
        private void ApplyAutoDeckLabels(GameObject dialogRoot)
        {
            try
            {
                var vc = dialogRoot.GetComponent<
                    Il2CppYgomGame.Deck.AutoDeckDialogViewController>();
                if (vc == null) return;

                LabelAutoDeckToggle(vc.allButton, vc.allText,
                    vc.isAllOrRestSelectable, vc.allInvalidAlert);
                LabelAutoDeckToggle(vc.restButton, vc.restText,
                    vc.isAllOrRestSelectable, vc.restInvalidAlert);
                LabelAutoDeckToggle(vc.noCardButton, vc.noCardText,
                    vc.isNoCardSelectable, null);
                LabelAutoDeckToggle(vc.skillButton, vc.skillText,
                    vc.isSkillSelectable, null);

                // Advanced-options accordion header
                try
                {
                    var accTitleTf = vc.accordionTitle?.transform;
                    var item = accTitleTf == null ? null : _items.Find(it =>
                        it.Go != null && IsSameOrRelated(it.Go.transform, accTitleTf));
                    if (item != null)
                    {
                        string title = LabelExtractor.StripRichText(
                            vc.accordionTitle?.text ?? "").Trim();
                        if (string.IsNullOrWhiteSpace(title))
                            title = Loc.Get("deck_auto_advanced");
                        item.Label = Loc.Get(
                            vc.accOpened ? "deck_auto_expanded" : "deck_auto_collapsed",
                            title);
                    }
                }
                catch { }

                // Main-deck-size control
                try
                {
                    var deckNumTf = vc.deckNumText?.transform;
                    var item = deckNumTf == null ? null : _items.Find(it =>
                        it.Go != null && IsSameOrRelated(it.Go.transform, deckNumTf));
                    if (item != null)
                    {
                        string current = vc.deckNumText?.text;
                        item.Label = Loc.Get("deck_auto_size",
                            string.IsNullOrWhiteSpace(current) ? "?" : current.Trim(),
                            vc.deckNumMin, vc.deckNumMax);
                    }
                }
                catch { }

                DebugLogger.Log(LogCategory.Handler, "Dialog",
                    $"AutoDeck dialog: allOrRest={vc.allOrRest} noCard={vc.noCard} " +
                    $"skill={vc.skillChecked} deckNum={vc.curDeckNum} " +
                    $"accOpened={vc.accOpened}");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ApplyAutoDeckLabels error: {ex.Message}");
            }
        }

        /// <summary>
        /// Labels a single Auto Deck Build toggle row with its live text plus
        /// selected/not-selected state, and the game's own invalid-alert text
        /// when the option is currently greyed out (isXSelectable=false).
        /// </summary>
        private void LabelAutoDeckToggle(Il2CppYgomSystem.UI.YgomToggle toggle,
            Text text, bool selectable, Text invalidAlert)
        {
            if (toggle == null) return;
            try
            {
                var tf = toggle.transform;
                var item = _items.Find(it =>
                    it.Go != null && IsSameOrRelated(it.Go.transform, tf));
                if (item == null) return;

                string baseText = LabelExtractor.StripRichText(text?.text ?? "").Trim();
                if (string.IsNullOrWhiteSpace(baseText)) baseText = item.Label;

                bool isOn = toggle.isOn;
                string label = Loc.Get(
                    isOn ? "deck_auto_selected" : "deck_auto_not_selected", baseText);

                if (!selectable)
                {
                    string reason = LabelExtractor.StripRichText(
                        invalidAlert?.text ?? "").Trim();
                    if (!string.IsNullOrEmpty(reason))
                        label = Loc.Get("deck_auto_unavailable", label, reason);
                }

                item.Label = label;
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] LabelAutoDeckToggle error: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves an accessory id to a label, wrapping it in the given
        /// category prefix (e.g. "Card sleeve: {0}") only when name
        /// resolution fell back to the raw id — resolved names already
        /// carry their category ("Card Sleeves: Default").
        /// </summary>
        private static string BuildAccessoryLabel(string prefixKey,
            Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE mode,
            int id)
        {
            string raw = id.ToString();
            string name = ResolveAccessoryName(mode, raw);
            return name == raw ? Loc.Get(prefixKey, name) : name;
        }

        /// <summary>
        /// Resolves an accessory id to a display name for the given picker
        /// mode (SleeveUtil for sleeves, MatUtil for mats). Falls back to the
        /// raw id when the id isn't numeric or the resolver has no name
        /// (e.g. emblems, which have no Util resolver).
        /// </summary>
        private static string ResolveAccessoryName(
            Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE mode,
            string id)
        {
            try
            {
                if (int.TryParse(id, out int numId))
                {
                    string name = null;
                    switch (mode)
                    {
                        case Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE.Sleeve:
                        case Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE.Shop_Sleeve:
                            name = Il2CppYgomGame.Utility.SleeveUtil.GetName(numId);
                            break;
                        case Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE.Mat:
                        case Il2CppYgomGame.Customize.AccessoriesListDialogViewController.MODE.Shop_Mat:
                            name = Il2CppYgomGame.Utility.MatUtil.GetName(numId);
                            break;
                    }
                    if (!string.IsNullOrWhiteSpace(name))
                        return LabelExtractor.StripRichText(name).Trim();
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ResolveAccessoryName({mode}, {id}) error: {ex.Message}");
            }
            return id;
        }

        /// <summary>
        /// True when the extracted label is unusable for speech: empty, the
        /// bare GO name, a generic "Button", or hardcoded Japanese.
        /// </summary>
        private static bool IsJunkLabel(string label, GameObject go)
        {
            if (string.IsNullOrWhiteSpace(label)) return true;
            if (label == "Button") return true;
            if (go != null && (label == go.name
                || label == LabelExtractor.CleanGoName(go.name))) return true;
            return LabelExtractor.ContainsJapanese(label);
        }

        /// <summary>
        /// True when the two transforms refer to the same UI control: equal,
        /// or one is an ancestor of the other (a button often wraps the image
        /// the VC field points at, or vice versa).
        /// </summary>
        private static bool IsSameOrRelated(Transform a, Transform b)
        {
            if (a == null || b == null) return false;
            if (a == b) return true;
            return a.IsChildOf(b) || b.IsChildOf(a);
        }

        private bool IsChildOfSlider(GameObject go, GameObject root)
        {
            try
            {
                var parentSliders = root.GetComponentsInChildren<Slider>(true);
                if (parentSliders == null) return false;

                foreach (var slider in parentSliders)
                {
                    if (slider == null) continue;
                    if (go.transform.IsChildOf(slider.transform))
                        return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Finds the currently selected tab's label text in the dialog.
        /// Supports both YgomTabButton and Htjson tab bars (sibling btn GOs
        /// where the selected tab has interactable=False).
        /// </summary>
        private string GetActiveTabName(GameObject root)
        {
            // Try YgomTabButton first
            try
            {
                var tabButtons = root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTabButton>(true);
                if (tabButtons != null && tabButtons.Length > 0)
                {
                    foreach (var tb in tabButtons)
                    {
                        if (tb == null || !tb.isSelected) continue;
                        var label = tb.selectLabel ?? tb.normalLabel;
                        if (label != null)
                        {
                            string text = LabelExtractor.StripRichText(label.text);
                            if (!string.IsNullOrEmpty(text) && !LabelExtractor.IsPlaceholderText(text))
                                return text;
                        }
                    }
                }
            }
            catch { }

            // Try Htjson tab bar: sibling "btn" GOs where selected = non-interactable
            try
            {
                foreach (var item in _items)
                {
                    if (item.Go == null || item.Go.name != "btn") continue;
                    var sel = item.Go.GetComponent<Selectable>();
                    if (sel == null || sel.interactable) continue;

                    // This is the non-interactable (selected) tab
                    string label = item.Label;
                    // Strip the ", selected tab" suffix we may have added
                    if (label.EndsWith(", selected tab"))
                        label = label.Substring(0, label.Length - ", selected tab".Length);
                    return label;
                }
            }
            catch { }

            return null;
        }

        /// <summary>
        /// Detects if a GO is a tab button. Checks for YgomTabButton component
        /// or the Htjson tab bar pattern (multiple sibling "btn" GOs in an "hl").
        /// </summary>
        private bool IsTabButton(GameObject go)
        {
            try
            {
                // Check for YgomTabButton
                var ygomTab = go.GetComponent<Il2CppYgomSystem.UI.YgomTabButton>();
                if (ygomTab == null)
                    ygomTab = go.GetComponentInParent<Il2CppYgomSystem.UI.YgomTabButton>();
                if (ygomTab != null)
                    return true;

                // Htjson tab pattern: GO named "btn" inside an "hl" parent
                // with multiple sibling "btn" GOs (tab bar layout)
                if (go.name != "btn") return false;
                var parent = go.transform.parent;
                if (parent == null || parent.name != "hl") return false;

                int btnCount = 0;
                for (int i = 0; i < parent.childCount; i++)
                {
                    if (parent.GetChild(i).name == "btn")
                        btnCount++;
                }
                return btnCount >= 3; // At least 3 tab-like siblings
            }
            catch { }
            return false;
        }

        private string GetGameObjectPath(GameObject go)
        {
            try
            {
                string path = go.name;
                var t = go.transform.parent;
                int depth = 0;
                while (t != null && depth < 6)
                {
                    path = t.name + "/" + path;
                    t = t.parent;
                    depth++;
                }
                return path;
            }
            catch
            {
                return go.name;
            }
        }

        /// <summary>
        /// Gets the manager's own gameObject — includes ALL stacked dialogs.
        /// Used as fallback when the top VC is an empty overlay.
        /// </summary>
        private GameObject GetManagerRoot(string managerName)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return null;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue(managerName, out mgr)) return null;
                return mgr?.gameObject;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the top ViewController's gameObject from a named manager.
        /// Unlike GetManagerRoot, this returns only the active dialog — not the
        /// entire manager hierarchy. Critical for layered dialogs (e.g.
        /// TutorialDuelMessage on top of Mission).
        /// </summary>
        private GameObject GetTopVcRoot(string managerName)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return null;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue(managerName, out mgr)) return null;
                if (mgr == null) return null;

                var topVc = mgr.GetStackTopViewController();
                if (topVc?.gameObject == null) return null;

                return topVc.gameObject;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the instance ID of the top ViewController in a named manager.
        /// Used to detect stacked dialog changes (same name, different instance).
        /// </summary>
        private int GetTopVcInstanceId(string managerName)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return -1;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue(managerName, out mgr)) return -1;
                if (mgr == null) return -1;

                var topVc = mgr.GetStackTopViewController();
                if (topVc?.gameObject == null) return -1;

                return topVc.gameObject.GetInstanceID();
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>
        /// Gets the top ViewController component from a named manager.
        /// Used for calling SendBack() to dismiss dialogs.
        /// </summary>
        private Il2CppYgomSystem.UI.ViewController GetTopVc(string managerName)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return null;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue(managerName, out mgr)) return null;
                if (mgr == null) return null;

                return mgr.GetStackTopViewController();
            }
            catch
            {
                return null;
            }
        }

        #endregion

        #region Input

        private void ProcessInput()
        {
            // Typing into a text field owns every key until Enter / Escape.
            if (_textEntry.IsActive)
            {
                if (_textEntry.Update() == TextEntryResult.Committed)
                {
                    // Buttons follow the new text (search: CLOSE -> APPLY).
                    _relabelSilent = true;
                    _relabelDelay = 0.3f;
                }
                return;
            }

            // Text mode: no buttons, just text — Enter/Space to dismiss
            if (_textMode)
            {
                if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                    || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                    || InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    DismissDialog();
                    return;
                }
                if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
                {
                    if (!string.IsNullOrEmpty(_lastDialogText))
                        ScreenReader.Say(_lastDialogText);
                    return;
                }
                return;
            }

            if (_items.Count == 0)
            {
                if (InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    _scanned = false;
                    _scanDelay = 0.1f;
                    _scanAttempts = 0;
                    ScreenReader.Say(Loc.Get("screen_rescan"));
                }
                else if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                    || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
                {
                    DismissDialog();
                }
                return;
            }

            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow))
            {
                _focusIndex--;
                if (_focusIndex < 0) _focusIndex = _items.Count - 1;
                AnnounceCurrentItem();
            }
            else if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow))
            {
                _focusIndex++;
                if (_focusIndex >= _items.Count) _focusIndex = 0;
                AnnounceCurrentItem();
            }
            else if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.LeftArrow))
            {
                AdjustSlider(-1);
            }
            else if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.RightArrow))
            {
                AdjustSlider(1);
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                // Headers are non-interactive — skip to next item
                if (_focusIndex >= 0 && _focusIndex < _items.Count
                    && IsReadOnly(_items[_focusIndex]))
                {
                    _focusIndex++;
                    if (_focusIndex >= _items.Count) _focusIndex = 0;
                    AnnounceCurrentItem();
                }
                else
                {
                    ActivateCurrentItem();
                }
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                // Re-read dialog text from the active dialog VC
                var root = GetTopVcRoot(_activeManager);
                if (root != null)
                {
                    string text = ReadDialogText(root);
                    if (!string.IsNullOrEmpty(text))
                        ScreenReader.Say(text);
                    else
                        AnnounceCurrentItem();
                }
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                _scanned = false;
                _scanDelay = 0.5f;
                _scanAttempts = 0;
            }
        }

        #endregion

        #region Actions

        private void AnnounceCurrentItem(bool queued = false)
        {
            if (_focusIndex < 0 || _focusIndex >= _items.Count) return;

            var item = _items[_focusIndex];

            if (!LabelExtractor.IsAlive(item.Go))
            {
                _items.RemoveAt(_focusIndex);
                if (_focusIndex >= _items.Count) _focusIndex = Math.Max(0, _items.Count - 1);
                return;
            }

            int pos = _focusIndex + 1;
            int total = _items.Count;

            string msg;
            if (item.Type == ItemType.Header)
            {
                msg = Loc.Get("dialog_heading_item", pos, total, item.Label);
            }
            else if (item.Type == ItemType.Slider && item.SliderComponent != null)
            {
                int val = Mathf.RoundToInt(item.SliderComponent.value);
                int min = Mathf.RoundToInt(item.SliderComponent.minValue);
                int max = Mathf.RoundToInt(item.SliderComponent.maxValue);
                // The label is the slider's caption ("BGM"), or the generic
                // "Slider: n" fallback when the dialog has none
                bool captioned = !string.IsNullOrEmpty(item.Label)
                    && !item.Label.StartsWith(Loc.Get("screen_slider", ""));
                msg = captioned
                    ? Loc.Get("dialog_slider_item", pos, total, val, min, max, item.Label)
                    : Loc.Get("dialog_slider_item_plain", pos, total, val, min, max);
            }
            else
            {
                msg = Loc.Get("dialog_button_item", pos, total, item.Label);
            }

            if (queued)
                ScreenReader.SayQueued(msg);
            else
                ScreenReader.Say(msg);
        }

        private void AdjustSlider(int direction)
        {
            if (_focusIndex < 0 || _focusIndex >= _items.Count) return;

            var item = _items[_focusIndex];
            if (item.Type != ItemType.Slider || item.SliderComponent == null)
                return;

            var slider = item.SliderComponent;
            float step = slider.wholeNumbers ? 1f : (slider.maxValue - slider.minValue) / 20f;
            float newValue = Mathf.Clamp(
                slider.value + direction * step,
                slider.minValue,
                slider.maxValue);

            slider.value = newValue;

            int val = Mathf.RoundToInt(newValue);
            ScreenReader.Say(val.ToString());
            _sliderRefreshDelay = SliderRefreshSeconds;
        }

        private const float SliderRefreshSeconds = 0.3f;

        /// <summary>
        /// Adds buttons that became interactable after the dialog was scanned
        /// (FindButtons skips disabled ones), keeping focus and the existing
        /// items as they are, and announces each new one.
        /// </summary>
        private void AddNewlyEnabledButtons()
        {
            if (_dialogRoot == null || !LabelExtractor.IsAlive(_dialogRoot)) return;

            var known = new HashSet<GameObject>();
            foreach (var it in _items)
                if (it.Go != null) known.Add(it.Go);

            int before = _items.Count;
            FindButtons(_dialogRoot);

            var added = new List<string>();
            for (int i = _items.Count - 1; i >= before; i--)
            {
                if (_items[i].Go == null || known.Contains(_items[i].Go))
                    _items.RemoveAt(i);
                else
                    added.Insert(0, _items[i].Label);
            }

            foreach (var label in added)
            {
                MelonLogger.Msg($"[Dialog] Slider refresh: button now available: {label}");
                ScreenReader.SayQueued(Loc.Get("dialog_button_enabled", label));
            }
        }

        private void ActivateCurrentItem()
        {
            if (_focusIndex < 0 || _focusIndex >= _items.Count) return;

            var item = _items[_focusIndex];

            if (!LabelExtractor.IsAlive(item.Go))
            {
                ScreenReader.Say(Loc.Get("dialog_click_error"));
                _items.RemoveAt(_focusIndex);
                if (_focusIndex >= _items.Count) _focusIndex = Math.Max(0, _items.Count - 1);
                return;
            }

            // Selectable-less tab (YgomTabButton): select it, rescan content
            if (item.Tab != null)
            {
                ActivateTabItem(item);
                return;
            }

            // Text field: type into it with the mod (TextEntry), never focus
            // the game's field.
            var field = TextEntry.FindField(item.Go);
            if (field != null)
            {
                _textEntry.Begin(field, item.Label);
                return;
            }

            var itemSelectable = GetNearestSelectable(item.Go);
            if (!DialogControlPolicy.CanActivate(
                itemSelectable != null,
                itemSelectable?.interactable == true))
            {
                ScreenReader.Say(Loc.Get("dialog_click_error"));
                return;
            }

            // If TutorialArrow is on top, route through its ipclick handler.
            // The tutorial system requires clicks to go through the arrow's
            // routing — direct clicks on the target button don't register.
            if (IsTutorialArrowOnTop() && ActivateViaTutorialArrow(item.Label))
                return;

            try
            {
                MelonLogger.Msg($"[Dialog] Activating: {item.Label} ({item.Go.name})");

                // Diagnostics: log interactable state and toggle status at activation time
                var selectable = itemSelectable;
                if (selectable != null)
                    MelonLogger.Msg($"[Dialog]   Selectable interactable={selectable.interactable}");
                else
                    MelonLogger.Msg($"[Dialog]   No Selectable component on button GO");

                var btn = item.Go.GetComponent<Button>();
                if (btn != null)
                    MelonLogger.Msg($"[Dialog]   Button component: interactable={btn.interactable}, onClick listeners={btn.onClick.GetPersistentEventCount()}");

                // Check for any Toggle on or near this button
                var toggle = item.Go.GetComponent<Toggle>();
                if (toggle != null)
                    MelonLogger.Msg($"[Dialog]   Toggle on button: isOn={toggle.isOn}, interactable={toggle.interactable}");
                var parentToggle = item.Go.GetComponentInParent<Toggle>();
                if (parentToggle != null)
                    MelonLogger.Msg($"[Dialog]   Parent Toggle: isOn={parentToggle.isOn}, interactable={parentToggle.interactable}");

                // Special case: Privacy Notice "I've confirmed" button has no click
                // handlers — must call PolicySettingsDialogViewController.OnConfirm() directly
                if (TryActivateSpecialDialog(item))
                    return;

                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);

                // Strategy 1: Htjson ButtonWidget — fire full click cycle on its YgomButton
                bool activated = false;
                var buttonWidget = item.Go.GetComponentInParent<Il2CppYgomSystem.Htjson.ButtonWidget>();
                if (buttonWidget != null)
                {
                    var ygomBtn = buttonWidget.button;
                    if (ygomBtn != null && ygomBtn.gameObject != null
                        && IsControlInteractable(ygomBtn.gameObject))
                    {
                        MelonLogger.Msg($"[Dialog] Htjson ButtonWidget, clicking YgomButton on {ygomBtn.gameObject.name}");
                        var btnGo = ygomBtn.gameObject;
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            btnGo, eventData,
                            UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            btnGo, eventData,
                            UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            btnGo, eventData,
                            UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                        activated = true;
                    }
                }

                // Strategy 2: Htjson CheckBoxWidget — OnPointerClick dispatches to receiver
                if (!activated)
                {
                    var checkBox = item.Go.GetComponent<Il2CppYgomSystem.Htjson.CheckBoxWidget>();
                    if (checkBox != null)
                    {
                        MelonLogger.Msg($"[Dialog] Htjson CheckBoxWidget on {item.Go.name}");
                        checkBox.OnPointerClick(eventData);
                        activated = true;
                    }
                }

                // Strategy 2c: TextArea with sibling ButtonSet — Htjson link handler.
                // SetButtonLink binds webapi URLs as runtime onClick listeners on
                // the ButtonSet, not the TextArea. The TextArea's Button has 0
                // persistent listeners so onClick.Invoke() is a no-op on it.
                if (!activated && item.Go.name == "TextArea" && btn != null
                    && btn.onClick.GetPersistentEventCount() == 0)
                {
                    var itemParent = item.Go.transform.parent;
                    if (itemParent != null)
                    {
                        var siblingBtnSet = itemParent.Find("ButtonSet");
                        if (siblingBtnSet != null)
                        {
                            var btnSetButton = siblingBtnSet.GetComponent<Button>();
                            if (btnSetButton != null
                                && btnSetButton.interactable
                                && btnSetButton.onClick != null)
                            {
                                MelonLogger.Msg($"[Dialog] TextArea -> sibling ButtonSet onClick.Invoke");
                                btnSetButton.onClick.Invoke();
                                activated = true;
                            }
                        }
                    }
                }

                // Strategy 3: Button.onClick.Invoke — works for runtime-added
                // listeners (Htjson buttons) where ExecuteEvents fails.
                // Guard on btn.interactable: genuinely disabled game buttons (e.g. NEXT
                // before settings are configured) must not be bypassed this way.
                if (!activated && btn != null && btn.interactable)
                {
                    MelonLogger.Msg($"[Dialog] Using Button.onClick.Invoke()");
                    btn.onClick.Invoke();
                    activated = true;
                }

                // Strategy 3b: Htjson ButtonSet / div — handler may be on a parent
                // container (e.g. Task0_0). Walk up and fire onClick on any Button.
                if (!activated && (item.Go.name == "ButtonSet" || item.Go.name == "div"))
                {
                    var parent = item.Go.transform.parent;
                    int depth = 0;
                    while (parent != null && depth < 4)
                    {
                        var parentBtn = parent.GetComponent<Button>();
                        if (parentBtn != null
                            && parentBtn.interactable
                            && parentBtn.onClick != null)
                        {
                            MelonLogger.Msg($"[Dialog] ButtonSet parent onClick.Invoke on {parent.gameObject.name}");
                            parentBtn.onClick.Invoke();
                            activated = true;
                            break;
                        }
                        parent = parent.parent;
                        depth++;
                    }
                }

                // Strategy 4: Full click cycle via ExecuteEvents as fallback
                if (!activated)
                {
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        item.Go, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        item.Go, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        item.Go, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                }

                if (IsCharaFilterCell(item.Go) || IsSettingsDialogItem(item.Go)
                    || (itemSelectable?.GetComponent<Toggle>() != null && IsRefinedDialog(GetTopVcRoot(_activeManager))))
                    _relabelDelay = 0.3f; // announces the new state
                else
                    ScreenReader.Say(item.Label);

                // Schedule a post-activation rescan to detect stacked dialogs
                // (e.g. clicking "Privacy Notice" opens a new dialog on top)
                _postActivationRescanDelay = 1.5f;

                // Detect tab button activation — schedule content rescan.
                // Tab switching doesn't change the VC instance, so the
                // post-activation stacked-dialog check won't trigger.
                if (IsTabButton(item.Go))
                {
                    MelonLogger.Msg($"[Dialog] Tab button activated, scheduling content rescan");
                    _tabRescanDelay = 1.0f;
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] Activate error: {ex.Message}");
                ScreenReader.Say(Loc.Get("dialog_click_error"));
            }
        }

        private static Selectable GetNearestSelectable(GameObject go)
        {
            if (go == null) return null;
            return go.GetComponent<Selectable>()
                ?? go.GetComponentInParent<Selectable>();
        }

        private static bool IsControlInteractable(GameObject go)
        {
            var selectable = GetNearestSelectable(go);
            return DialogControlPolicy.CanActivate(
                selectable != null,
                selectable?.interactable == true);
        }

        /// <summary>
        /// Handles dialogs where standard click simulation doesn't work.
        /// Returns true if this method handled the activation.
        /// </summary>
        private bool TryActivateSpecialDialog(DialogItem item)
        {
            try
            {
                // Privacy Notice: "I've confirmed" has no click handlers.
                // Must call PolicySettingsDialogViewController.OnConfirm() directly.
                if (item.Label == "I've confirmed")
                {
                    // Walk the dialog manager VC stack to find PolicySettingsDialogVC.
                    // FindObjectOfType fails for this IL2CPP type.
                    var policyVc = FindVcInStack<
                        Il2CppYgomGame.Settings.PolicySettingsDialogViewController>("dialog");
                    if (policyVc != null)
                    {
                        MelonLogger.Msg("[Dialog] Calling PolicySettingsDialogVC.OnConfirm()");
                        policyVc.OnConfirm();
                        ScreenReader.Say(item.Label);
                        return true;
                    }
                    MelonLogger.Msg("[Dialog] PolicySettingsDialogVC not found in stack, falling back to click");
                }

                // ConfirmDialogViewController (ticket exchange, card trader, etc.)
                // Both "btn" GOs share the same onClick handler, so Button.onClick.Invoke()
                // always triggers YES/TRADE. We need OnClickedNo() / OnClickedYes() directly.
                var confirmVc = FindVcInStack<
                    Il2CppYgomGame.Menu.ConfirmDialogViewController>("dialog");
                if (confirmVc != null)
                {
                    // Determine which button by label
                    string label = item.Label?.ToUpperInvariant() ?? "";
                    if (label == "NO" || label == "CANCEL" || label == "CLOSE"
                        || label == "いいえ" || label == "キャンセル")
                    {
                        MelonLogger.Msg("[Dialog] ConfirmDialog: calling OnClickedNo()");
                        confirmVc.OnClickedNo();
                        ScreenReader.Say(item.Label);
                        return true;
                    }
                    else if (label == "TRADE" || label == "YES" || label == "OK"
                        || label == "EXCHANGE" || label == "CONFIRM"
                        || label == "はい" || label == "交換")
                    {
                        MelonLogger.Msg("[Dialog] ConfirmDialog: calling OnClickedYes()");
                        confirmVc.OnClickedYes();
                        ScreenReader.Say(item.Label);
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] TryActivateSpecialDialog error: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Walks the VC stack in a named manager and returns the first VC
        /// that can be cast to the requested type. Used when FindObjectOfType
        /// fails for IL2CPP types.
        /// </summary>
        private T FindVcInStack<T>(string managerName) where T : Il2CppSystem.Object
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return null;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue(managerName, out mgr)) return null;
                if (mgr == null) return null;

                int count = mgr.GetStackCount();
                MelonLogger.Msg($"[Dialog] Searching VC stack ({count} entries) for {typeof(T).Name}");

                for (int i = 0; i < count; i++)
                {
                    var vc = mgr.GetStackViewController(i);
                    if (vc == null) continue;

                    MelonLogger.Msg($"[Dialog]   Stack[{i}]: {vc.gameObject?.name} ({vc.GetIl2CppType()?.Name})");

                    var cast = vc.TryCast<T>();
                    if (cast != null)
                    {
                        MelonLogger.Msg($"[Dialog]   Found {typeof(T).Name} at stack index {i}");
                        return cast;
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] FindVcInStack error: {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// Dismisses a text-only dialog. For TutorialDuelMessage, uses OnPointerClick
        /// to simulate a real tap — SendBack skips the tutorial advancement callback.
        /// For other dialogs, uses SendBack (proper VC dismiss), then falls back to
        /// click simulation on the dialog root.
        /// </summary>
        private void DismissDialog()
        {
            try
            {
                var topVc = GetTopVc(_activeManager);
                if (topVc != null)
                {
                    string vcName = topVc.gameObject?.name ?? "";

                    // TutorialDuelMessage must be dismissed via OnPointerClick, not
                    // SendBack. The tutorial system passes a callback via Open() that
                    // only fires on proper dismissal — SendBack bypasses it, leaving
                    // the tutorial (and stage advancement) stuck.
                    if (vcName == "TutorialDuelMessage")
                    {
                        MelonLogger.Msg("[Dialog] Dismissing TutorialDuelMessage via OnPointerClick");
                        var eventData = new UnityEngine.EventSystems.PointerEventData(
                            UnityEngine.EventSystems.EventSystem.current);
                        eventData.position = new Vector2(Screen.width / 2f, Screen.height / 2f);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            topVc.gameObject, eventData,
                            UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                        return;
                    }

                    // Other dialogs: SendBack (proper ViewController dismiss)
                    MelonLogger.Msg($"[Dialog] Dismissing via SendBack on {vcName}");
                    topVc.SendBack();
                    return;
                }

                // Strategy 2: Click on the stored dialog root
                if (_dialogRoot != null)
                {
                    MelonLogger.Msg("[Dialog] Dismissing via click on dialog root");
                    var eventData = new UnityEngine.EventSystems.PointerEventData(
                        UnityEngine.EventSystems.EventSystem.current);
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        _dialogRoot, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] DismissDialog error: {ex.Message}");
            }
        }

        #endregion

        #region TutorialArrow

        /// <summary>
        /// Checks if a TutorialArrow overlay is the top dialog VC.
        /// These overlays have no content but block interaction with dialogs underneath.
        /// </summary>
        private bool IsTutorialArrowOnTop()
        {
            try
            {
                var topGo = GetTopVcRoot(_activeManager);
                if (topGo == null) return false;
                string name = topGo.name;
                return name == "TutorialArrow" || name == "TutorialArrowPart";
            }
            catch { return false; }
        }

        /// <summary>
        /// Returns true when the dialog manager stack has a real VC below the
        /// top TutorialArrow overlay (stack depth >= 2).
        /// </summary>
        private bool HasDialogBeneathArrow()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;
                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("dialog", out mgr) || mgr == null) return false;
                return mgr.GetStackCount() >= 2;
            }
            catch { return false; }
        }

        /// <summary>
        /// Dismisses the TutorialArrow overlay via OnPointerClick at screen centre.
        /// After dismissal the underlying dialog VC becomes the new stack top and
        /// DialogHandler will re-scan it on the next vcChanged cycle.
        /// </summary>
        private void DismissTutorialArrowOverlay()
        {
            try
            {
                var topVc = GetTopVc(_activeManager);
                if (topVc == null) return;
                var arrowVc = topVc.TryCast<Il2CppYgomGame.Menu.TutorialArrowViewController>();
                if (arrowVc == null) return;
                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);
                eventData.position = new Vector2(Screen.width / 2f, Screen.height / 2f);
                arrowVc.OnPointerClick(eventData);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] DismissTutorialArrowOverlay error: {ex.Message}");
            }
        }

        /// <summary>
        /// Routes a click through the TutorialArrow by tapping the arrow VC itself.
        /// Clicks the TutorialArrow's ipclick target directly. The tutorial system
        /// requires clicks to route through the arrow — but arrowVc.OnPointerClick
        /// silently fails when the click position doesn't hit the physicTarget.
        /// Calling ipclick handlers directly bypasses that position check.
        /// Returns false so ActivateCurrentItem still runs btn.onClick as backup.
        /// </summary>
        private bool ActivateViaTutorialArrow(string label)
        {
            try
            {
                var topVc = GetTopVc(_activeManager);
                if (topVc == null) return false;

                var arrowVc = topVc.TryCast<Il2CppYgomGame.Menu.TutorialArrowViewController>();
                if (arrowVc == null) return false;

                var ipclick = arrowVc.ipclick;
                if (ipclick == null || ipclick.Length == 0)
                {
                    MelonLogger.Msg("[Dialog] TutorialArrow has no ipclick handlers");
                    return false;
                }

                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);
                eventData.position = new Vector2(Screen.width / 2f, Screen.height / 2f);

                // Click ipclick handlers directly — bypasses arrow's position check
                for (int i = 0; i < ipclick.Length; i++)
                {
                    try
                    {
                        var handler = ipclick[i];
                        if (handler == null) continue;

                        var button = handler.TryCast<Il2CppYgomSystem.UI.YgomButton>();
                        if (button != null)
                        {
                            MelonLogger.Msg($"[Dialog] Clicking ipclick[{i}] YgomButton on {button.gameObject?.name ?? "?"}");
                            button.OnPointerClick(eventData);
                            ScreenReader.Say(label);
                            return false;
                        }

                        var mb = handler.TryCast<MonoBehaviour>();
                        if (mb?.gameObject != null)
                        {
                            MelonLogger.Msg($"[Dialog] Clicking ipclick[{i}] {mb.GetType().Name} on {mb.gameObject.name}");
                            UnityEngine.EventSystems.ExecuteEvents.Execute(
                                mb.gameObject, eventData,
                                UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                            ScreenReader.Say(label);
                            return false;
                        }
                    }
                    catch (Exception ex)
                    {
                        MelonLogger.Msg($"[Dialog] ipclick[{i}] error: {ex.Message}");
                    }
                }

                MelonLogger.Msg("[Dialog] All ipclick handlers failed, falling through");
                return false;
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] ActivateViaTutorialArrow error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Dismisses a TutorialArrow overlay via OnPointerClick or fallback click.
        /// </summary>
        private void DismissTutorialArrow()
        {
            try
            {
                var topVc = GetTopVc(_activeManager);
                if (topVc?.gameObject == null) return;

                MelonLogger.Msg($"[Dialog] Dismissing TutorialArrow: {topVc.gameObject.name}");

                var arrowVc = topVc.TryCast<Il2CppYgomGame.Menu.TutorialArrowViewController>();
                if (arrowVc != null)
                {
                    // Use the proper click method with physicTarget + RegistPointerCurrentRaycast
                    Main.ClickArrowAtTarget(arrowVc);
                    return;
                }

                // Fallback: generic pointer click
                var fallbackData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);
                UnityEngine.EventSystems.ExecuteEvents.Execute(
                    topVc.gameObject, fallbackData,
                    UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] DismissTutorialArrow error: {ex.Message}");
            }
        }

        #endregion

        #region Diagnostics

        /// <summary>
        /// Logs the VC type and full dialog stack for diagnostics.
        /// Helps identify unknown dialog types when debugging stuck screens.
        /// </summary>
        private static void LogDialogVcType(string goName)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("dialog", out mgr)) return;

                var topVc = mgr?.GetStackTopViewController();
                if (topVc == null) return;

                // Log the actual C# type of the VC
                string typeName = topVc.GetType()?.Name ?? "?";
                MelonLogger.Msg($"[Dialog][Type] {goName} -> VC type: {typeName}");

                // Check for TutorialArrow/Part overlay
                bool isArrow = goName == "TutorialArrow" || goName == "TutorialArrowPart";
                if (isArrow)
                {
                    var arrowVc = topVc.TryCast<Il2CppYgomGame.Menu.TutorialArrowViewController>();
                    if (arrowVc != null)
                    {
                        var ipclick = arrowVc.ipclick;
                        var target = arrowVc.physicTarget;
                        MelonLogger.Msg($"[Dialog][Type]   Arrow: ipclick={ipclick?.Length ?? 0}, physicTarget={target?.gameObject?.name ?? "null"}");

                        if (ipclick != null && ipclick.Length > 0)
                        {
                            for (int i = 0; i < ipclick.Length; i++)
                            {
                                try
                                {
                                    var handler = ipclick[i];
                                    if (handler == null) { MelonLogger.Msg($"[Dialog][Type]   ipclick[{i}]: null"); continue; }

                                    // IPointerClickHandler is an interface — cast through Il2CppObjectBase
                                    var il2cppObj = handler.TryCast<Il2CppSystem.Object>();
                                    string typeName2 = il2cppObj?.GetIl2CppType()?.Name ?? handler.GetType().Name;

                                    var mb = handler.TryCast<MonoBehaviour>();
                                    string goName2 = mb?.gameObject?.name ?? "no-GO";
                                    string goPath = "";
                                    if (mb?.gameObject != null)
                                    {
                                        var t = mb.gameObject.transform.parent;
                                        int d = 0;
                                        while (t != null && d < 4) { goPath = t.name + "/" + goPath; t = t.parent; d++; }
                                    }
                                    MelonLogger.Msg($"[Dialog][Type]   ipclick[{i}]: GO={goName2}, type={typeName2}, path={goPath}{goName2}");
                                }
                                catch (Exception ex2)
                                {
                                    MelonLogger.Msg($"[Dialog][Type]   ipclick[{i}]: error={ex2.Message}");
                                }
                            }
                        }
                    }
                }

                // Log the full dialog stack
                // Walk content manager too for context
                foreach (string mgrName in new[] { "dialog", "dialogbase", "content" })
                {
                    Il2CppYgomSystem.UI.ViewControllerManager m;
                    if (namedManager.TryGetValue(mgrName, out m))
                    {
                        var vc = m?.GetStackTopViewController();
                        if (vc?.gameObject != null)
                            MelonLogger.Msg($"[Dialog][Stack] {mgrName} = {vc.gameObject.name} (type: {vc.GetType()?.Name})");
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog][Type] Error: {ex.Message}");
            }
        }

        #endregion
    }
}
