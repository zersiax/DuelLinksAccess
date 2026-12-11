using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Generic handler for any non-dialog, non-duel screen.
    /// Two modes of operation:
    ///
    /// Button mode: When interactive elements are found, provides keyboard navigation.
    ///   Up/Down to cycle items, Enter to click, Left/Right for sliders,
    ///   Tab to re-read, Space to re-scan, Escape to go back.
    ///
    /// Text mode: When no buttons are found but text exists (e.g. scenario dialogue,
    ///   tutorials), reads text aloud and lets Enter/Space advance by simulating a click.
    ///   Polls for text changes to auto-read new dialogue.
    /// </summary>
    public partial class ScreenButtonHandler
    {
        #region Fields

        private string _lastVcName = "";
        private bool _scanned;
        private float _scanDelay;
        private int _scanAttempts;
        private readonly List<ScreenItem> _items = new();
        private int _focusIndex;

        // Text mode fields
        private bool _textMode;
        private string _lastReadText = "";
        private GameObject _screenRoot;

        // Duel World map area cycling
        private int _currentMapArea = 0;
        private static readonly string[] _mapAreaNames = { "Street", "Alley", "Park", "Shop" };

        // Debounce for the scenario hardware-click advance fallback.
        private float _scenarioFallbackUntil;
        // Script position at the last press in a scene that shows nothing
        private string _lastSilentScenarioStep;

        // Tab-aware rescan: after clicking a tab button, force rescan
        private float _tabRescanDelay = -1f;
        // Speech line of an NPC guide overlay (DDGuide) scanned past; read
        // once on entry. _lastOverlayText stops a rescan from repeating it.
        private string _overlayText;
        private string _lastOverlayText;
        // Item to keep focus on across the next rescan (an accordion header
        // that just expanded / collapsed its group in place).
        private GameObject _refocusGo;
        // Late-button pickup on Htjson pages: seconds left in the window and
        // time to the next check (login-bonus NEXT activates after the scan).
        private float _lateButtonWindow = -1f;
        private float _lateButtonTimer;
        private const float LateButtonWindowSeconds = 6f;
        private const float LateButtonCheckInterval = 1f;

        // True while the current HtjsonPage is the Chronicle "Special
        // Processing" customization page. Its category tabs (Card Selection,
        // Rim Color, Name Color, Stamp, Set) are Htjson btn widgets — not
        // YgomTabButtons — and swap the option list in place with no VC change,
        // so activating one must schedule a rescan to surface the new options
        // without a manual Space (2026-08-10 tester note).
        private bool _isChroniclePage;

        // Resume-gap detection: while DialogHandler is active, Main returns
        // before our Update() runs, so we never see VC changes or resets.
        // A scenario cutscene can start playing underneath a dialog without
        // any VC change — stale pre-dialog state then persists (no scan, no
        // dialogue announcements; 2026-07-16 Mai Valentine unlock log).
        private float _lastUpdateAt = -1f;

        // Text-mode poll debounce: scenario dialogue renders with a
        // typewriter effect, so only announce once the text stops changing.
        private string _pendingPollText = "";
        private float _pendingPollStableTime;

        /// <summary>
        /// Screens that this handler should NOT process.
        /// Dialog is handled by DialogHandler; Duel will get its own handler.
        /// </summary>
        private static readonly HashSet<GameScreen> _excludedScreens = new()
        {
            GameScreen.Unknown,
            GameScreen.Dialog,
            GameScreen.Duel,
        };

        #endregion

        #region Types

        private enum ItemType { Button, Slider, MapObject, Text }

        private class ScreenItem
        {
            public GameObject Go;
            public string Label;
            public ItemType Type;
            public Slider SliderComponent;
            // Card shown by this item (side-pane reward / pack lists), 0 if none.
            public int CardMrk;
            // Tab without a Selectable (Gate level tabs), null if none.
            public Il2CppYgomSystem.UI.YgomTabButton Tab;
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Whether this handler is currently active (processing a screen).
        /// </summary>
        public bool IsActive => !_excludedScreens.Contains(GameStateTracker.CurrentScreen)
            && (_items.Count > 0 || _textMode);

        /// <summary>
        /// Returns the label of the first item whose GO is <paramref name="root"/> or a
        /// descendant of it, or null if no such item is in the current scan.
        /// Used by Main to get the live (post-dedup) label for a tutorial arrow's
        /// ipclick target — the SBH child item may carry a more up-to-date label
        /// than the parent ipclick GO's own text (e.g. SeriesLogo "MAX" vs SeriesButton "ステージ").
        /// </summary>
        public string GetLabelForDescendant(GameObject root)
        {
            if (root == null) return null;
            var rootT = root.transform;
            foreach (var item in _items)
            {
                if (item.Go == null) continue;
                var t = item.Go.transform;
                while (t != null)
                {
                    if (t == rootT) return item.Label;
                    t = t.parent;
                }
            }
            return null;
        }

        /// <summary>
        /// Called every frame by Main.UpdateHandlers().
        /// </summary>
        public void Update()
        {
            var screen = GameStateTracker.CurrentScreen;

            // Don't handle excluded screens
            if (_excludedScreens.Contains(screen))
            {
                if (_lastVcName != "")
                    Reset();
                return;
            }

            string currentVc = GameStateTracker.LastViewControllerName;

            // Resuming after a blocked period (a dialog owned the update
            // chain): if the underlying screen is a scenario root, force a
            // rescan even though the VC name is unchanged — the cutscene
            // started (or advanced) while we were blocked and our scan state
            // is stale.
            float now = Time.unscaledTime;
            bool scenarioResume = _lastUpdateAt >= 0f
                && now - _lastUpdateAt > 1f
                && currentVc == _lastVcName
                && currentVc.Contains("Scenario");
            // Resuming after a dialog closed over the same, still-live, already
            // scanned screen (e.g. a reward popup over a campaign page): the
            // screen-change announcement fires again but nothing said where
            // focus is. Re-read the focused item; scan state is left untouched.
            bool listResume = _lastUpdateAt >= 0f
                && now - _lastUpdateAt > 1f
                && currentVc == _lastVcName
                && !currentVc.Contains("Scenario")
                && _scanned && !_textMode && _items.Count > 0
                && LabelExtractor.IsAlive(_screenRoot);
            _lastUpdateAt = now;
            if (listResume)
            {
                int idx = Math.Min(Math.Max(_focusIndex, 0), _items.Count - 1);
                if (!LabelExtractor.IsAlive(_items[idx].Go))
                {
                    // The page rebuilt its rows while blocked (gift box after
                    // a receive): the cached items are dead — scan again.
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Resumed after blocked period, rows rebuilt — rescanning");
                    ForceRowRescan();
                }
                else if (_screenRoot.name == "Gate")
                {
                    // Gate dialogs (duelist list, reward multiplier) change
                    // the duelist, level or cost in place: rescan, keep focus.
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Resumed over Gate — rescanning in place");
                    _refocusGo = _items[idx].Go;
                    _gateRefreshPending = true;
                    _tabRescanDelay = 0.3f;
                }
                else
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Resumed over scanned screen after blocked period — re-reading focus");
                    AnnounceCurrentItem(queued: true);
                }
            }
            // Stale-root recovery: the underlying screen GameObject can be
            // destroyed and rebuilt while the content VC name stays the same
            // — e.g. a reward dialog closes and the campaign HtjsonPage
            // rebuilds beneath it (2026-08-10 log: a campaign advance froze
            // all input). Our cached _screenRoot then wraps a destroyed
            // IL2CPP object, so every .name access throws a
            // NullReferenceException out of OnUpdate and blocks input. Probe
            // the root with ReferenceEquals (a pure managed null check that
            // bypasses Unity's overloaded == so a destroyed wrapper is still
            // seen as non-null) plus IsAlive, and force a fresh scan when the
            // native object is gone.
            bool rootDestroyed = !ReferenceEquals(_screenRoot, null)
                && !LabelExtractor.IsAlive(_screenRoot);

            // An Htjson page pushed over (or popped back to) another one: the
            // VC name stays "HtjsonPage", so only the instance tells
            // (Player Info -> Items opened a page the list never noticed).
            bool pageSwapped = !rootDestroyed && IsOtherHtjsonPageOnTop();

            // New screen or VC changed — start scan
            if (currentVc != _lastVcName || scenarioResume || rootDestroyed || pageSwapped)
            {
                if (pageSwapped)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Another HtjsonPage is on top — rescanning");
                    string title = GameStateTracker.ContentPageTitle();
                    if (!string.IsNullOrEmpty(title)) ScreenReader.Say(title);
                }
                if (scenarioResume)
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Resumed over scenario root after blocked period — forcing rescan");
                else if (rootDestroyed)
                    MelonLogger.Msg(
                        "[ScreenBtn] Screen root destroyed while VC name unchanged " +
                        $"('{currentVc}') — forcing rescan to recover input");
                _lastVcName = currentVc;
                _downloadStartAnnounced = false;
                _scanned = false;
                _scanDelay = 0.5f;
                _scanAttempts = 0;
                _textMode = false;
                // Keep _lastReadText on a scenario resume so an unchanged
                // dialogue line is not announced a second time — the rescan
                // exists to catch NEW content, not to repeat what was read.
                if (!scenarioResume)
                    _lastReadText = "";
                _pendingPollText = "";
                _pendingPollStableTime = 0f;
                _items.Clear();
                _screenRoot = null;
                ResetResultPage();
                _tabRescanDelay = -1f;
                _lateButtonWindow = -1f;
            }

            if (!_scanned)
            {
                _scanDelay -= Time.deltaTime;
                if (_scanDelay <= 0f)
                {
                    _scanAttempts++;
                    ScanScreen();

                    // Shop pack lineup (ShopLineup) is an Htjson page whose
                    // pack cells load asynchronously — the scan on entry often
                    // catches only the static Back button, so ShouldRetry
                    // (itemCount==0) stops too early and the packs never
                    // surface. Keep rescanning (fast cadence, capped) while
                    // only trivial nav items are present (2026-07-19 tester
                    // log: Found 1 item = Back, tutorial "select Main Box"
                    // step unreachable).
                    bool awaitingLineup = (IsAsyncListScreen()
                        && HasOnlyTrivialItems() && _scanAttempts < 12)
                        || IsAwaitingPvpBanners() || IsAwaitingFriendPanel();

                    if (LateContentRetryPolicy.ShouldRetry(
                        _items.Count, _textMode, false) || awaitingLineup)
                    {
                        if (GameStateTracker.CurrentScreen == GameScreen.Title)
                        {
                            // Title buttons (initiate link, account options,
                            // ...) activate several seconds into the LWF intro
                            // animation, and the VC name never changes to
                            // trigger a rescan. Keep the fast 1-second cadence
                            // instead of the policy's 5-second slow retry.
                            if (_scanAttempts == 3)
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    "Title screen still empty — rescanning until buttons activate");
                            _scanDelay = 1.0f;
                        }
                        else if (awaitingLineup)
                        {
                            // Always-on: the next tester log should show the
                            // packs arriving (or not) over these retries.
                            MelonLogger.Msg(
                                $"[ScreenBtn] {_screenRoot?.name} awaiting async list " +
                                $"(attempt {_scanAttempts}, items={_items.Count})");
                            _scanDelay = 0.5f;
                        }
                        else
                        {
                            _scanDelay = LateContentRetryPolicy.GetDelay(
                                _scanAttempts, 1.0f, 5.0f);
                            if (_scanAttempts <= 3)
                            {
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    $"No items or text found, retrying (attempt {_scanAttempts})");
                            }
                        }
                    }
                    else
                    {
                        _scanned = true;
                        if (!_textMode && IsHtjsonPageRoot())
                        {
                            _lateButtonWindow = LateButtonWindowSeconds;
                            _lateButtonTimer = LateButtonCheckInterval;
                        }
                    }
                }
            }

            // In text mode, poll for text changes to auto-read new dialogue
            if (_textMode && !IsResultPage(_screenRoot))
                PollTextChanges();

            // First-run data download: announce when the START button appears.
            // The download screen sits under a ScenarioPlayerPart demo.
            // Data Redownload shows a quiz in button mode while it downloads,
            // so poll there too (root GO "Download").
            if (_textMode || (_screenRoot != null && _screenRoot.name == "Download"))
                PollFirstDownload();

            // Result pages animate and swap content in place
            // (ScreenButtonHandler.Result.cs)
            PollResultPage();

            // Tab-aware rescan: after clicking a tab button, rescan content
            if (_tabRescanDelay >= 0f)
            {
                _tabRescanDelay -= Time.deltaTime;
                if (_tabRescanDelay <= 0f)
                {
                    _tabRescanDelay = -1f;
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Tab rescan: refreshing content");
                    _scanned = false;
                    _scanDelay = 0.1f;
                    _scanAttempts = 0;
                }
            }

            if (_lateButtonWindow > 0f)
            {
                _lateButtonWindow -= Time.deltaTime;
                _lateButtonTimer -= Time.deltaTime;
                if (_lateButtonTimer <= 0f)
                {
                    _lateButtonTimer = LateButtonCheckInterval;
                    if (_scanned && !_textMode && LabelExtractor.IsAlive(_screenRoot))
                        AddLateButtons();
                }
            }

            ProcessInput();
        }

        #endregion

        #region Scanning

        /// <summary>
        /// True when the scanned root is an Htjson page (login bonus sheets,
        /// campaign notices, gift box, shop lineup).
        /// </summary>
        private bool IsHtjsonPageRoot()
        {
            try
            {
                return _screenRoot != null
                    && _screenRoot.GetComponent<Il2CppYgomGame.Htjson.HtjsonPageViewController>() != null;
            }
            catch { return false; }
        }

        /// <summary>
        /// Appends buttons that became interactable after the scan (Htjson
        /// pages enable NEXT / OK at the end of their intro animation) without
        /// disturbing the current focus, and says what appeared.
        /// </summary>
        private void AddLateButtons()
        {
            int before = _items.Count;
            FindButtons(_screenRoot);
            if (_items.Count == before) return;

            bool scenarioRoot = _screenRoot.name.Contains("Scenario");
            for (int i = _items.Count - 1; i >= before; i--)
            {
                if (ShouldFilter(_items[i], scenarioRoot) || IsInsideEarlierItem(i, before))
                {
                    _items.RemoveAt(i);
                    continue;
                }
                // A rebuilt button (Player Profile footer after returning from
                // Friends): take over the dead entry with the same label in
                // place instead of listing it twice.
                string label = _items[i].Label;
                int dead = _items.FindIndex(0, before, it => it.Label == label && !LabelExtractor.IsAlive(it.Go));
                if (dead >= 0)
                {
                    _items[dead] = _items[i];
                    _items.RemoveAt(i);
                }
            }

            int added = _items.Count - before;
            if (added <= 0) return;

            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                $"Late buttons: {added} added after scan");
            ScreenReader.SayQueued(added == 1
                ? Loc.Get("dialog_button_enabled", _items[before].Label)
                : Loc.Get("screen_items_added", added));
        }

        /// <summary>
        /// Forces a fresh scan + re-announcement on the next Update, even if the
        /// content VC hasn't changed. Used when another handler (CardCatalog)
        /// hands control back to the shared header/menu on a screen this handler
        /// had previously scanned — without this, the unchanged VC name would
        /// suppress the rescan and leave the menu silent and stale.
        /// </summary>
        public void ForceRescan() => Reset();

        private void Reset()
        {
            _lastVcName = "";
            _scanned = false;
            _textMode = false;
            _lastReadText = "";
            _pendingPollText = "";
            _pendingPollStableTime = 0f;
            _items.Clear();
            _screenRoot = null;
        }

        /// <summary>
        /// True when the screen being scanned is the shop pack lineup — an
        /// Htjson page whose pack cells load asynchronously after the VC
        /// appears, so the scan on entry often catches only the Back button.
        /// </summary>
        private bool IsAsyncLineupScreen()
        {
            return _screenRoot != null && _screenRoot.name == "ShopLineup";
        }

        /// <summary>
        /// Screens whose list arrives after the VC opens: the shop lineup,
        /// banner menus (ListMenuViewController — Duel Studio), deck select
        /// and Customization, which show only Back on the first scan.
        /// </summary>
        private bool IsAsyncListScreen()
        {
            if (IsAsyncLineupScreen()) return true;
            try
            {
                return _screenRoot != null
                    && (_screenRoot.GetComponent<Il2CppYgomGame.Menu.ListMenuViewController>() != null
                        || _screenRoot.GetComponent<Il2CppYgomGame.Deck.DeckSelectViewController>() != null
                        || _screenRoot.GetComponent<Il2CppYgomGame.Menu.CustomizeViewController>() != null);
            }
            catch { return false; }
        }

        /// <summary>
        /// True when the late item at <paramref name="index"/> sits inside one
        /// of the first <paramref name="count"/> items (a reward cell inside
        /// a merged Duel Trials row): the row already reads it.
        /// </summary>
        private bool IsInsideEarlierItem(int index, int count)
        {
            var go = _items[index].Go;
            if (go == null) return false;
            for (int i = 0; i < count && i < _items.Count; i++)
            {
                var owner = _items[i].Go;
                if (owner != null && owner != go && go.transform.IsChildOf(owner.transform)) return true;
            }
            return false;
        }

        /// <summary>
        /// True when the current item list holds nothing but trivial
        /// navigation (a lone Back / Home button) — i.e. real content has not
        /// populated yet.
        /// </summary>
        private bool HasOnlyTrivialItems()
        {
            if (_items.Count == 0) return true;
            foreach (var it in _items)
            {
                string goName = it.Go != null ? it.Go.name : "";
                bool trivial = goName == "BackButton" || goName == "HomeButton"
                    || it.Label == "Back";
                if (!trivial) return false;
            }
            return true;
        }

        private void ScanScreen()
        {
            _items.Clear();
            _focusIndex = 0;
            _textMode = false;
            _isChroniclePage = false;

            try
            {
                _screenRoot = GetActiveScreenRoot();
                if (_screenRoot == null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "No screen root found");
                    return;
                }

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Scanning: {_screenRoot.name}");

                // Log VC type for diagnostics (helps identify unknown screens)
                try
                {
                    var namedMgr = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                    if (namedMgr != null)
                    {
                        Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                        if (namedMgr.TryGetValue("content", out contentMgr))
                        {
                            var vc = contentMgr?.GetStackTopViewController();
                            if (vc != null)
                            {
                                MelonLoader.MelonLogger.Msg(
                                    $"[ScreenBtn][Type] {_screenRoot.name} -> VC type: {vc.GetType()?.Name}");

                                // Identify the Chronicle "Special Processing"
                                // page so its Htjson category tabs can trigger a
                                // content rescan on activation (see _isChroniclePage).
                                if (_screenRoot.name == "HtjsonPage" && vc.Args != null)
                                {
                                    try
                                    {
                                        Il2CppSystem.Object tObj;
                                        if (vc.Args.TryGetValue("target", out tObj) && tObj != null
                                            && tObj.ToString().Contains("Chronicle"))
                                        {
                                            _isChroniclePage = true;
                                        }
                                    }
                                    catch { }
                                }

                                // Dump VC Args for Htjson screens in debug mode
                                if (Main.DebugMode && vc.Args != null)
                                {
                                    string goName = _screenRoot.name;
                                    if (goName == "GiftTicket" || goName.Contains("Shop")
                                        || goName == "HtjsonPage")
                                    {
                                        DumpArgsToLog(goName, vc.Args);
                                    }
                                }
                            }
                        }
                    }
                }
                catch { }

                // Find sliders first
                FindSliders(_screenRoot);

                // Find clickable buttons
                FindButtons(_screenRoot);

                // Also scan the header/footer area (separate from content VC)
                var headerRoot = GetHeaderRoot();
                if (headerRoot != null && headerRoot != _screenRoot)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"Also scanning header: {headerRoot.name}");
                    FindSliders(headerRoot);
                    FindButtons(headerRoot);
                }

                // Post-process: remove duplicates and junk
                DeduplicateItems();
                FilterItems();

                // On the Home/Duel World screen, also scan 3D map objects (NPCs, events, etc.)
                if (GameStateTracker.CurrentScreen == GameScreen.Home)
                    FindMapObjects();

                // On the Deck screen, scan DeckSelectItem components (not standard Selectables)
                if (GameStateTracker.CurrentScreen == GameScreen.Deck)
                    FindDeckItems(_screenRoot);

                // Gate: name the icon buttons, add the level tabs and the
                // key cost (see ScreenButtonHandler.Gate.cs)
                if (_screenRoot.name == "Gate")
                    RefineGateItems(_screenRoot);

                // PvP Arena: deck button cleanup, Deck Info pane summary
                if (_screenRoot.name == "PvpMainMenu")
                    RefinePvpItems();

                // Player Profile: statistics rows (ScreenButtonHandler.Profile.cs)
                if (IsProfilePage(_screenRoot))
                    AddProfileItems(_screenRoot);

                // Item entries under a title bar (Player Info -> Items)
                if (_screenRoot.name == "HtjsonPage")
                    PrefixItemTitleBars();

                // Friends: footer tabs and panel text (ScreenButtonHandler.Friend.cs)
                if (_screenRoot.name == "Friend")
                    AddFriendItems(_screenRoot);

                // Duel Trials rows and the guide character's message
                // (ScreenButtonHandler.Trials.cs)
                if (IsDuelTrialsPage(_screenRoot))
                    RefineDuelTrialsItems();
                if (_screenRoot.name == "HtjsonPage")
                    AddGuideCharaItem(_screenRoot);

                // PC side pane card list (Gate rewards, pack contents)
                AddRewardPaneItems();

                // Result screens: replace the generic button scan with
                // structured text extraction; PollResultPage reads it out
                bool isResultScreen = IsResultPage(_screenRoot);
                if (isResultScreen)
                    ScanResultScreen(_screenRoot);

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Found {_items.Count} items");

                bool refocused = _refocusGo != null;
                bool refocusFound = false;
                if (refocused)
                {
                    var keep = _refocusGo;
                    _refocusGo = null;
                    int idx = _items.FindIndex(it => it.Go == keep);
                    if (idx >= 0) _focusIndex = idx;
                    refocusFound = idx >= 0;
                }

                // Always-on shop-lineup instrumentation: dump the label list
                // so the next tester log shows exactly what the pack scan
                // yields (only Back, or the packs once they load async).
                if (IsAsyncLineupScreen())
                {
                    var lineupLabels = new List<string>();
                    foreach (var it in _items) lineupLabels.Add(it.Label);
                    MelonLogger.Msg(
                        $"[ScreenBtn] ShopLineup scan: {_items.Count} items: " +
                        string.Join(" | ", lineupLabels));
                }

                // While the shop lineup's async packs are still loading (only
                // the Back button present), stay silent — the retry loop
                // re-scans and announces once the packs populate, so we don't
                // repeat "1 item" every half second.
                bool suppressLineupAnnounce = (IsAsyncListScreen()
                    && HasOnlyTrivialItems() && _scanAttempts < 12)
                    || IsAwaitingPvpBanners() || IsAwaitingFriendPanel();

                if (_items.Count > 0 && !isResultScreen && !suppressLineupAnnounce)
                {
                    // Result screens handle their own announcement in ScanResultScreen
                    ScreenReader.SayQueued(
                        Loc.Get("screen_buttons", _items.Count));

                    // Htjson pages often have explanatory text alongside buttons
                    // (e.g. Duel Trials quiz descriptions, hint text). Capture it
                    // so T can re-read it, and announce on entry.
                    // Download: the redownload quiz question ("What is the
                    // name of this card?"); ReadScreenText drops the counter.
                    // Not after an in-place accordion rescan: the page didn't change.
                    if (!refocused && (_screenRoot.name == "HtjsonPage" || _screenRoot.name == "TutorialArrowPart"
                        || _screenRoot.name == "Download"))
                    {
                        string pageText = ReadPageTextBesideItems(_screenRoot);
                        // Only the page title again ("Your Item List"): already said
                        if (pageText == GameStateTracker.ContentPageTitle())
                            pageText = null;
                        if (!string.IsNullOrEmpty(pageText))
                        {
                            _lastReadText = pageText;
                            ScreenReader.SayQueued(pageText);
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"Htjson page text ({pageText.Length} chars)");
                        }
                    }

                    // PvP sub-menu description ("You can create, enter, or
                    // spectate a room.")
                    var pvpSubmenu = refocusFound ? null : GetPvpSubmenu();
                    if (pvpSubmenu != null
                        && pvpSubmenu.GetComponent<Il2CppYgomGame.Menu.PvpMenuHtjson>() != null)
                    {
                        string menuText = ReadPvpSubmenuText(pvpSubmenu);
                        if (!string.IsNullOrEmpty(menuText))
                        {
                            _lastReadText = menuText;
                            ScreenReader.SayQueued(menuText);
                        }
                    }

                    // NPC guide line over the page (DDGuide), once per text.
                    if (!string.IsNullOrEmpty(_overlayText) && _overlayText != _lastOverlayText)
                    {
                        _lastOverlayText = _overlayText;
                        ScreenReader.SayQueued(_overlayText);
                    }

                    AnnounceCurrentItem(queued: true);
                }
                // Result page whose button is not there yet: PollResultPage
                // reads it; text mode only keeps Enter working meanwhile
                else if (isResultScreen)
                {
                    _textMode = _items.Count == 0;
                }
                // While async content loads (suppressed), the retry rescans:
                // reading the partial screen as text would leak stray lines.
                else if (!suppressLineupAnnounce || _items.Count == 0)
                {
                    // No buttons — try text mode for scenario/dialogue screens.
                    // Scenario roots: prefer the ADV message windows read via
                    // ScenarioPlayViewController — the dialogue may live outside
                    // the scanned subtree, and generic root text would pick up
                    // menu labels instead of the spoken line.
                    string text = ReadScenarioMessageText(_screenRoot);
                    if (string.IsNullOrEmpty(text))
                        text = ReadScreenText(_screenRoot);
                    if (!string.IsNullOrEmpty(text))
                    {
                        _textMode = true;
                        // Stay silent for: unchanged text (scenario resume
                        // rescan — already read before the interruption) and
                        // text mirrored from a dialog DialogHandler just
                        // announced (scenario windows mirror TutorialDuelMessage
                        // content — re-reading it duplicates the line).
                        if (text != _lastReadText)
                        {
                            _lastReadText = text;
                            if (IsMirroredDialogText(text))
                            {
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    "Text mode: suppressed dialog-mirrored text");
                            }
                            else
                            {
                                ScreenReader.Say(text);
                                if (_screenRoot.name.Contains("Scenario"))
                                    LastScenarioTextNormalized =
                                        LabelExtractor.NormalizeWhitespace(text);
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    $"Text mode: {text.Substring(0, Math.Min(100, text.Length))}");
                            }
                        }
                    }
                    else if (_screenRoot.name.Contains("Scenario"))
                    {
                        // ScenarioPlayerPart with no visible text — cutscene/transition.
                        // Enter text mode so Enter/Space advances via OnPointerClick,
                        // and PollTextChanges detects when dialogue text appears.
                        _textMode = true;
                        _lastReadText = "";
                        ScreenReader.Say(Loc.Get("screen_cutscene"));
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            "Cutscene mode: ScenarioPlayerPart with no visible text");
                        // Debug: dump the scenario state so remote logs show
                        // where the dialogue text actually lives if the poll
                        // never picks anything up.
                        if (Main.DebugMode)
                            DumpScenarioState(_screenRoot);
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Scan error: {ex.Message}");
            }
        }

        /// <summary>
        /// Gets the header/footer root GameObject from the "base" manager.
        /// Footer navigation buttons live here, separate from the content VC.
        /// </summary>
        private GameObject GetHeaderRoot()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return null;

                return GetTopViewGameObject(namedManager, "base");
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Removes duplicate items where a child GO shares a label with a parent GO.
        /// Keeps the child (more specific) since it typically has the actual click handler.
        /// Parent containers often have bare Selectables for visual state only.
        /// </summary>
        private void DeduplicateItems()
        {
            var toRemove = new HashSet<int>();

            for (int i = 0; i < _items.Count; i++)
            {
                if (toRemove.Contains(i)) continue;
                for (int j = i + 1; j < _items.Count; j++)
                {
                    if (toRemove.Contains(j)) continue;
                    if (_items[i].Label != _items[j].Label) continue;

                    try
                    {
                        // If j is a child of i, remove the PARENT (i)
                        if (_items[j].Go.transform.IsChildOf(_items[i].Go.transform))
                        {
                            toRemove.Add(i);
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"Dedup: removing parent \"{_items[i].Label}\" ({_items[i].Go.name}), keeping child ({_items[j].Go.name})");
                            break;
                        }
                        // If i is a child of j, remove the PARENT (j)
                        else if (_items[i].Go.transform.IsChildOf(_items[j].Go.transform))
                        {
                            toRemove.Add(j);
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"Dedup: removing parent \"{_items[j].Label}\" ({_items[j].Go.name}), keeping child ({_items[i].Go.name})");
                        }
                    }
                    catch { }
                }
            }

            if (toRemove.Count > 0)
            {
                for (int i = _items.Count - 1; i >= 0; i--)
                {
                    if (toRemove.Contains(i))
                        _items.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// Removes items that are likely notification badges, decorative elements,
        /// or other non-functional UI clutter.
        /// </summary>
        // Scenario playback controls (▶ auto, ▶▶ fast forward, ⏭ skip). They
        // appear some time after a scene starts; when a scan catches them the
        // scene lands in button mode (labeled with the speaker's name) instead
        // of text mode, so the dialogue is never read.
        private static readonly HashSet<string> _scenarioControlNames = new()
        {
            "AutoButton(Clone)", "FastForwardButton(Clone)", "SkipButton(Clone)"
        };

        private void FilterItems()
        {
            bool scenarioRoot = _screenRoot != null && _screenRoot.name.Contains("Scenario");
            _items.RemoveAll(item => ShouldFilter(item, scenarioRoot));
        }

        private bool ShouldFilter(ScreenItem item, bool scenarioRoot)
        {
            // Scenario playback controls: keep scenes in text mode
            if (scenarioRoot && item.Go != null && _scenarioControlNames.Contains(item.Go.name))
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Filter: removing scenario control {item.Go.name}");
                return true;
            }
            // Remove purely numeric labels (notification badges like "99", "1")
            if (item.Type == ItemType.Button && item.Label.All(char.IsDigit))
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Filter: removing numeric \"{item.Label}\" ({item.Go.name})");
                return true;
            }

            // Remove Htjson TextArea elements with placeholder text ("ああああ...")
            if (item.Go.name == "TextArea" && LabelExtractor.IsPlaceholderText(item.Label))
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Filter: removing placeholder TextArea");
                return true;
            }

            return false;
        }

        /// <summary>
        /// Replaces the generic button scan for ResultBasePage and ReplayResult screens.
        /// Extracts meaningful text (level, EXP, score, campaign info, player names/skills)
        /// and creates structured items with NEXT/OK/END buttons for navigation.
        /// The level-up rewards scrollable list is excluded (just "Lvl: N" milestone markers).
        /// Returns the texts worth reading, in order; speaking is up to the caller.
        /// </summary>
        private List<string> ScanResultScreen(GameObject root)
        {
            var textParts = new List<string>();
            var focused = _focusIndex >= 0 && _focusIndex < _items.Count
                ? _items[_focusIndex].Go : null;
            _items.Clear();

            try
            {
                var texts = root.GetComponentsInChildren<Text>(true);
                if (texts == null) return textParts;

                // Collect meaningful text, filtering out level-up milestone spam
                bool inLevelUpSection = false;
                const string levelUpHeading = "Character Level-Up Rewards";

                foreach (var text in texts)
                {
                    if (text == null || text.gameObject == null) continue;
                    if (!text.gameObject.activeInHierarchy) continue;
                    string val = LabelExtractor.StripRichText(text.text);
                    if (string.IsNullOrWhiteSpace(val)) continue;

                    // Skip placeholder text
                    if (val.StartsWith("\u3042\u3042\u3042")) continue;
                    if (val == "0" && text.gameObject.name == "CardNum") continue;

                    // Level-up rewards list. The heading is written with
                    // non-breaking spaces.
                    if (LabelExtractor.NormalizeWhitespace(val) == levelUpHeading)
                        inLevelUpSection = true;

                    // Skip level-up milestone entries: "Lvl: N", "Next" marker,
                    // and standalone numbers (EXP thresholds like 10, 15, 25...)
                    if (inLevelUpSection)
                    {
                        if (val.StartsWith("Lvl:")) continue;
                        if (val == "Next") continue;
                        if (val.All(char.IsDigit)) continue;

                        // End the section on known page 2 headers or button text
                        if (val == "[Duel Assessment]" || val == "NEXT"
                            || val == "SCORE" || val == "REWARDS")
                            inLevelUpSection = false;
                        else
                            continue; // Still in the section, skip
                    }

                    // Skip button labels (handled separately below). Match the
                    // same case-insensitive set used by FindResultButtons.
                    string valUpper = val.ToUpperInvariant();
                    if (valUpper == "NEXT" || valUpper == "OK" || valUpper == "END"
                        || valUpper == "WATCH AGAIN" || valUpper == "RATE")
                        continue;

                    // Skip duplicate numbers that are just reward quantities
                    // (stray "1", "10" from reward item counts)
                    if (val.All(char.IsDigit) && val.Length <= 2
                        && textParts.Count > 0)
                    {
                        // Keep only the first few numbers (level, EXP)
                        string lastPart = textParts[textParts.Count - 1];
                        if (lastPart == "SCORE" || lastPart == "REWARDS")
                        {
                            // These are meaningful: score value, reward count
                            textParts.Add(val);
                            continue;
                        }
                        // Skip stray small numbers in reward sections
                        if (textParts.Contains("REWARDS")) continue;
                    }

                    textParts.Add(val);
                }

                // Build and read duel stats from Args if available
                string argsSummary = ReadResultArgs(dump: false);
                if (!string.IsNullOrEmpty(argsSummary))
                    textParts.Insert(0, argsSummary);

                // Find the actionable buttons (NEXT, OK, END, WATCH AGAIN, Rate)
                FindResultButtons(root, texts);

                string rewards = AddResultRewards(root);
                if (rewards != null) textParts.Add(rewards);

                int index = focused != null ? _items.FindIndex(it => it.Go == focused) : -1;
                _focusIndex = Math.Max(0, index);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Result screen scan error: {ex.Message}");
            }
            return textParts;
        }

        /// <summary>
        /// Finds NEXT/OK/END/WATCH AGAIN/Rate buttons in the result screen.
        /// </summary>
        private void FindResultButtons(GameObject root, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Text> texts)
        {
            foreach (var text in texts)
            {
                if (text == null || text.gameObject == null) continue;
                if (!text.gameObject.activeInHierarchy) continue;

                string val = text.text?.Trim();
                if (string.IsNullOrEmpty(val)) continue;

                // Case-insensitive match — game v10.7.0 displays "Next" (Title
                // case) on the post-duel Character Level page; older versions
                // used "NEXT" (all caps) and the exact match missed v10.7.0's
                // button text, leaving the screen stuck in text mode.
                string upper = val.ToUpperInvariant();
                if (upper != "NEXT" && upper != "OK" && upper != "END"
                    && upper != "WATCH AGAIN" && upper != "RATE") continue;

                // Find the parent button GO (Label → btn)
                var btnGo = text.transform.parent?.gameObject;
                if (btnGo == null) continue;

                var selectable = btnGo.GetComponent<Selectable>();
                if (selectable == null) continue;

                // Avoid duplicates
                if (_items.Any(i => i.Go == btnGo)) continue;

                _items.Add(new ScreenItem
                {
                    Go = btnGo,
                    Label = val,
                    Type = ItemType.Button
                });
            }
        }

        /// <summary>
        /// Reads duel stats from the ResultBasePage VC Args dictionary.
        /// Unboxes IL2CPP values to extract result, turn count, LP, and score.
        /// Returns a formatted summary string, or null if not available.
        /// </summary>
        private string ReadResultArgs(bool dump)
        {
            try
            {
                var namedMgr = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedMgr == null) return null;

                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (!namedMgr.TryGetValue("content", out contentMgr)) return null;

                var vc = contentMgr?.GetStackTopViewController();
                if (vc == null) return null;

                var args = vc.Args;
                if (args == null) return null;

                // Dump all keys for diagnostics (debug mode only)
                if (dump)
                    DumpArgsToLog(vc.gameObject.name, args);

                // Unbox scalar values
                int res = UnboxInt(args, "res", -1);
                int turn = UnboxInt(args, "turn", -1);
                int lp = UnboxInt(args, "lp", -1);
                int lp2 = UnboxInt(args, "lp2", -1);
                int finish = UnboxInt(args, "finish", -1);
                int finisher = UnboxInt(args, "finisher", 0);

                // Try to dump list values for reward data discovery
                if (dump)
                {
                    DumpArgsList(args, "v32", "card IDs (32-bit)");
                    DumpArgsList(args, "v16", "card IDs (16-bit)");
                    DumpArgsList(args, "counts", "reward counts");
                    DumpArgsList(args, "rare", "rarities");
                    DumpArgsList(args, "grave", "graveyard cards");
                    DumpArgsList(args, "brkcard", "destroyed cards");
                    DumpArgsList(args, "activate", "activated cards");
                    DumpArgsUintArray(args, "dat", "raw result data");
                }

                // Build summary from what we extracted
                var parts = new List<string>();

                if (res >= 0)
                {
                    // res: 1=Win, 2=Loss, 3=Draw (based on DuelEndMessage.resultType pattern)
                    string result = res switch
                    {
                        1 => Loc.Get("duel_result_win"),
                        2 => Loc.Get("duel_result_lose"),
                        3 => Loc.Get("duel_result_draw"),
                        _ => $"Result {res}"
                    };
                    parts.Add(result);
                }

                if (turn > 0)
                    parts.Add(Loc.Get("duel_result_turns", turn));

                if (lp >= 0 && lp2 >= 0)
                    parts.Add(Loc.Get("duel_result_lp", lp, lp2));

                if (finisher > 0)
                {
                    try
                    {
                        var content = Il2CppYgomGame.Card.Content.Instance;
                        string cardName = content?.GetName(finisher);
                        if (!string.IsNullOrEmpty(cardName))
                            parts.Add(Loc.Get("duel_result_finisher", cardName));
                    }
                    catch { }
                }

                return parts.Count > 0 ? string.Join(". ", parts) : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"ReadResultArgs error: {ex.Message}");
                return null;
            }
        }

        /// <summary>Unboxes an IL2CPP boxed int from the Args dictionary.</summary>
        private static int UnboxInt(Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> args, string key, int defaultValue)
        {
            try
            {
                Il2CppSystem.Object obj;
                if (!args.TryGetValue(key, out obj) || obj == null) return defaultValue;
                return obj.Unbox<int>();
            }
            catch { return defaultValue; }
        }

        /// <summary>Dumps an Args list value to the debug log for discovery.</summary>
        private static void DumpArgsList(Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> args, string key, string label)
        {
            try
            {
                Il2CppSystem.Object obj;
                if (!args.TryGetValue(key, out obj) || obj == null) return;

                var list = obj.TryCast<Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object>>();
                if (list == null) return;

                var vals = new List<string>();
                for (int i = 0; i < Math.Min(list.Count, 20); i++)
                {
                    try
                    {
                        var item = list[i];
                        if (item == null) { vals.Add("null"); continue; }
                        try { vals.Add(item.Unbox<int>().ToString()); }
                        catch
                        {
                            try { vals.Add(item.Unbox<long>().ToString()); }
                            catch { vals.Add(item.ToString()); }
                        }
                    }
                    catch { vals.Add("?"); }
                }

                string suffix = list.Count > 20 ? $"... ({list.Count} total)" : "";
                MelonLogger.Msg($"[ResultArgs] {key} ({label}): [{string.Join(", ", vals)}{suffix}]");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ResultArgs] {key} dump error: {ex.Message}");
            }
        }

        /// <summary>Dumps a UInt32[] Args value to the debug log.</summary>
        private static void DumpArgsUintArray(Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> args, string key, string label)
        {
            try
            {
                Il2CppSystem.Object obj;
                if (!args.TryGetValue(key, out obj) || obj == null) return;

                var arr = obj.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<uint>>();
                if (arr == null) return;

                var vals = new List<string>();
                for (int i = 0; i < Math.Min(arr.Length, 40); i++)
                    vals.Add(arr[i].ToString());

                string suffix = arr.Length > 40 ? $"... ({arr.Length} total)" : "";
                MelonLogger.Msg($"[ResultArgs] {key} ({label}) [{arr.Length}]: [{string.Join(", ", vals)}{suffix}]");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ResultArgs] {key} dump error: {ex.Message}");
            }
        }

        /// <summary>Dumps all Args keys/values to the debug log.</summary>
        private static void DumpArgsToLog(string vcName, Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> args)
        {
            try
            {
                MelonLogger.Msg($"[ResultArgs] === Args for {vcName} ({args.Count} keys) ===");
                foreach (var entry in args)
                {
                    string key = entry.Key;
                    var val = entry.Value;
                    string valStr = "(null)";
                    if (val != null)
                    {
                        // Try unboxing as int first
                        try
                        {
                            int intVal = val.Unbox<int>();
                            valStr = intVal.ToString();
                        }
                        catch
                        {
                            try { valStr = val.ToString(); }
                            catch { valStr = $"({val.GetType()?.Name})"; }
                            if (valStr == val.GetType()?.FullName || valStr.Length > 200)
                                valStr = $"[{val.GetType()?.Name}]";
                        }
                    }
                    MelonLogger.Msg($"[ResultArgs]   {key} = {valStr}");
                }
                MelonLogger.Msg("[ResultArgs] === End Args ===");
            }
            catch { }
        }

        /// <summary>
        /// Diagnostic: dumps the full UI tree of a result/reward screen.
        /// Logs every GameObject with its depth, name, and any Text component values.
        /// This helps us understand where reward data (card names, quantities) lives.
        /// </summary>
        private void DumpResultScreenTree(GameObject root)
        {
            try
            {
                MelonLogger.Msg($"[ResultDiag] === UI Tree for {root.name} ===");
                DumpTransformTree(root.transform, 0);

                // Also scan siblings (e.g. TIM_LvUp_ItemGet is a sibling, not a child)
                var parent = root.transform.parent;
                if (parent != null)
                {
                    for (int i = 0; i < parent.childCount; i++)
                    {
                        var sibling = parent.GetChild(i);
                        if (sibling != null && sibling.gameObject != root
                            && sibling.gameObject.activeSelf)
                        {
                            MelonLogger.Msg($"[ResultDiag] --- Sibling: {sibling.gameObject.name} ---");
                            DumpTransformTree(sibling, 0);
                        }
                    }
                }

                MelonLogger.Msg($"[ResultDiag] === End UI Tree ===");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ResultDiag] Dump error: {ex.Message}");
            }
        }

        private void DumpTransformTree(Transform t, int depth)
        {
            if (t == null) return;

            string indent = new string(' ', depth * 2);
            string goName = t.gameObject.name;
            bool active = t.gameObject.activeSelf;

            // Collect component info
            var parts = new List<string>();

            // Text component
            try
            {
                var text = t.GetComponent<Text>();
                if (text != null && !string.IsNullOrWhiteSpace(text.text))
                {
                    string val = text.text.Replace("\n", "\\n");
                    if (val.Length > 80) val = val.Substring(0, 80) + "...";
                    parts.Add($"Text=\"{val}\"");
                }
            }
            catch { }

            // Image component (note sprite name for card identification)
            try
            {
                var img = t.GetComponent<UnityEngine.UI.Image>();
                if (img != null && img.sprite != null)
                {
                    string spriteName = img.sprite.name;
                    if (!string.IsNullOrEmpty(spriteName) && spriteName != goName)
                        parts.Add($"Sprite={spriteName}");
                }
            }
            catch { }

            // Button/Selectable
            try
            {
                var btn = t.GetComponent<UnityEngine.UI.Selectable>();
                if (btn != null)
                    parts.Add($"Selectable({btn.GetType().Name})");
            }
            catch { }

            string info = parts.Count > 0 ? " [" + string.Join(", ", parts) + "]" : "";
            string activeStr = active ? "" : " (INACTIVE)";

            // Only log if active or has meaningful info, to reduce noise
            if (active || parts.Count > 0)
                MelonLogger.Msg($"[ResultDiag] {indent}{goName}{activeStr}{info}");

            // Recurse children (limit depth to avoid excessive output)
            if (depth < 16)
            {
                for (int i = 0; i < t.childCount; i++)
                {
                    try { DumpTransformTree(t.GetChild(i), depth + 1); }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Polls for text changes on the current screen root.
        /// When text changes (new dialogue line), auto-reads it.
        /// </summary>
        private void PollTextChanges()
        {
            if (_screenRoot == null) return;

            try
            {
                string currentText = ReadScenarioMessageText(_screenRoot);
                if (string.IsNullOrEmpty(currentText))
                    currentText = ReadScreenText(_screenRoot);
                if (string.IsNullOrEmpty(currentText)) return;

                if (currentText == _lastReadText) return;

                // Scenario dialogue renders with a typewriter effect — wait
                // until the text stops changing before announcing, so whole
                // lines are read instead of per-frame fragments.
                if (currentText != _pendingPollText)
                {
                    _pendingPollText = currentText;
                    _pendingPollStableTime = 0f;
                    return;
                }

                _pendingPollStableTime += Time.unscaledDeltaTime;
                if (_pendingPollStableTime < 0.2f) return;

                // First-run download screen: the quiz/credits content swaps in
                // place under the same VC. Rescan instead of reading the raw
                // text so quiz answers become navigable buttons.
                if (_screenRoot.name == "Download")
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Download screen content changed — rescanning");
                    _scanned = false;
                    _scanDelay = 0.1f;
                    _scanAttempts = 0;
                    _textMode = false;
                    return;
                }
                // Scenario windows mirror TutorialDuelMessage content — skip
                // text DialogHandler just announced, or the user hears the
                // same line twice (unlock scenes, 2026-07-16 report).
                if (IsMirroredDialogText(currentText))
                {
                    _lastReadText = currentText;
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Poll: suppressed dialog-mirrored text");
                    return;
                }

                // If a new part was appended to already-read text (speaker
                // name window fills first, dialogue line arrives after),
                // announce only the appended part — re-reading the combined
                // string sounds like the line repeating. Queued so it follows
                // the part already being spoken. Any other change (new line,
                // typewriter continuation) replaces the old text entirely.
                string speak = currentText;
                bool appended = !string.IsNullOrEmpty(_lastReadText)
                    && currentText.StartsWith(_lastReadText + ". ",
                        StringComparison.Ordinal);
                if (appended)
                    speak = currentText.Substring(_lastReadText.Length + 2);

                _lastReadText = currentText;
                if (appended)
                    ScreenReader.SayQueued(speak);
                else
                    ScreenReader.Say(speak);
                if (_screenRoot.name.Contains("Scenario"))
                    LastScenarioTextNormalized =
                        LabelExtractor.NormalizeWhitespace(currentText);
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Text changed{(appended ? " (append)" : "")}: " +
                    $"{speak.Substring(0, Math.Min(100, speak.Length))}");
            }
            catch { }
        }

        /// <summary>
        /// Reads all visible text from a screen hierarchy.
        /// Returns combined text from all active Text/YgomTextAccessor components.
        /// </summary>
        private string ReadScreenText(GameObject root)
        {
            var parts = new List<string>();
            CollectTextParts(root, parts);

            // Download screen: drop the live file counter ("363/1487") so
            // every tick isn't treated as new text and re-read.
            if (root != null && root.name == "Download")
            {
                try
                {
                    var counter = root.GetComponent<Il2CppYgomGame.Menu.DownloadViewController>()?.countText?.text;
                    if (!string.IsNullOrEmpty(counter))
                        parts.RemoveAll(p => p.Trim() == counter.Trim());
                }
                catch (Exception ex)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn", $"Download counter strip failed: {ex.Message}");
                }
            }

            return LabelExtractor.JoinSentences(parts);
        }

        /// <summary>
        /// Page text for the entry announcement, without the parts the item
        /// list already reads (KC Report: every report title is both page
        /// text and a row label, and was read twice as one long block).
        /// </summary>
        private string ReadPageTextBesideItems(GameObject root)
        {
            var parts = new List<string>();
            CollectTextParts(root, parts);
            if (root != null && root.name == "Download") return ReadScreenText(root);
            parts.RemoveAll(p => _items.Exists(it => it.Label != null && it.Label.Contains(p)));
            return LabelExtractor.JoinSentences(parts);
        }

        /// <summary>
        /// Collects the visible text parts under <paramref name="root"/> into
        /// <paramref name="parts"/>, skipping parts already in the list.
        /// The shared list matters: overlapping windows (scenario npcMessage
        /// contains messageText) must contribute each part only once.
        /// YgomTextAccessor is preferred; Unity Text is the fallback when
        /// this root has no YTA text at all.
        /// </summary>
        private void CollectTextParts(GameObject root, List<string> parts)
        {
            bool anyYta = false;

            try
            {
                var ytas = root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(true);
                if (ytas != null)
                {
                    foreach (var yta in ytas)
                    {
                        if (yta == null) continue;
                        if (yta.gameObject == null || !yta.gameObject.activeInHierarchy) continue;
                        if (IsItemOwnedText(yta.gameObject)) continue;
                        string t = LabelExtractor.StripRichText(yta.text);
                        if (string.IsNullOrWhiteSpace(t) || t.Length < 2) continue;
                        if (t.All(char.IsDigit)) continue;
                        anyYta = true;
                        if (!parts.Contains(t))
                            parts.Add(t);
                    }
                }
            }
            catch { }

            // Fall back to Unity Text if this root had no YTA text
            if (!anyYta)
            {
                try
                {
                    var texts = root.GetComponentsInChildren<Text>(true);
                    if (texts != null)
                    {
                        foreach (var text in texts)
                        {
                            if (text == null) continue;
                            if (text.gameObject == null || !text.gameObject.activeInHierarchy) continue;
                            if (IsItemOwnedText(text.gameObject)) continue;
                            string t = LabelExtractor.StripRichText(text.text);
                            if (string.IsNullOrWhiteSpace(t) || t.Length < 2) continue;
                            if (t.All(char.IsDigit)) continue;
                            if (!parts.Contains(t))
                                parts.Add(t);
                        }
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Text already spoken as part of a list item, so the page reading
        /// skips it: Htjson button labels (category tabs) and captions sitting
        /// beside a card (Popularity Ranking's "Rank: 1" × 50 read as one
        /// long sentence on entry).
        /// </summary>
        private static bool IsItemOwnedText(GameObject go)
        {
            try
            {
                if (go.GetComponentInParent<Il2CppYgomSystem.Htjson.ButtonWidget>() != null) return true;
                // Caption: a sibling is the card or directly holds it.
                var parent = go.transform.parent;
                if (parent == null) return false;
                for (int i = 0; i < parent.childCount; i++)
                {
                    var sib = parent.GetChild(i);
                    if (sib == go.transform) continue;
                    if (sib.GetComponent<Il2CppYgomGame.Htjson.CardWidget>() != null) return true;
                    for (int j = 0; j < sib.childCount; j++)
                        if (sib.GetChild(j).GetComponent<Il2CppYgomGame.Htjson.CardWidget>() != null)
                            return true;
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>
        /// True when the current screen is a scenario root and the given text
        /// matches (or contains / is contained in) the dialog text
        /// DialogHandler most recently announced. Scenario message windows
        /// mirror TutorialDuelMessage content, so announcing it again from
        /// the text poll duplicates the line the user just heard.
        /// </summary>
        private bool IsMirroredDialogText(string text)
        {
            if (_screenRoot == null || !_screenRoot.name.Contains("Scenario"))
                return false;

            return LabelExtractor.NormalizedOverlap(
                LabelExtractor.NormalizeWhitespace(text),
                DialogHandler.LastAnnouncedTextNormalized);
        }

        /// <summary>
        /// Normalized copy of the most recently announced scenario text, for
        /// the reverse dedupe direction: the scenario poll can speak a line
        /// BEFORE DialogHandler's delayed scan announces the same line from
        /// a TutorialDuelMessage popup — DialogHandler checks this to skip
        /// the second read (double-speak, 2026-07-17 report).
        /// </summary>
        internal static string LastScenarioTextNormalized { get; private set; } = "";

        /// <summary>
        /// Reads the current ADV dialogue (speaker name + spoken line) from a
        /// scenario root's ScenarioPlayViewController message windows.
        /// Returns null when the root is not a scenario root or no dialogue
        /// is currently displayed.
        /// </summary>
        private string ReadScenarioMessageText(GameObject root)
        {
            if (root == null || !root.name.Contains("Scenario")) return null;

            try
            {
                var vc = root.GetComponent<Il2CppYgomGame.Scenario.ScenarioPlayViewController>();
                if (vc == null)
                    vc = root.GetComponentInChildren<Il2CppYgomGame.Scenario.ScenarioPlayViewController>(true);
                if (vc == null) return null;

                var parts = new List<string>();
                AppendWindowText(vc.npcMessage, parts);   // speaker name window
                AppendWindowText(vc.messageText, parts);  // dialogue text window
                return parts.Count > 0 ? string.Join(". ", parts) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Appends the visible text under a scenario message window GameObject
        /// to <paramref name="parts"/>, skipping inactive windows. Collects
        /// individual parts (not the joined window string): npcMessage
        /// CONTAINS messageText in the scenario prefab, so window-level
        /// strings overlap without being equal — comparing whole windows
        /// spoke the dialogue line twice ("Emma. [line]. [line]",
        /// 2026-07-17 tester log).
        /// </summary>
        private void AppendWindowText(GameObject window, List<string> parts)
        {
            if (window == null || !window.activeInHierarchy) return;

            CollectTextParts(window, parts);
        }

        /// <summary>
        /// Gets the root GameObject of the currently active screen.
        /// Checks content and base managers (not dialog — that's DialogHandler's domain).
        /// </summary>
        private GameObject GetActiveScreenRoot()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return null;

                // Try content manager first (main game screens)
                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (namedManager.TryGetValue("content", out contentMgr) && contentMgr != null)
                {
                    var topVc = contentMgr.GetStackTopViewController();
                    if (topVc?.gameObject != null)
                    {
                        string topName = topVc.gameObject.name;

                        // TutorialArrowPart is a tutorial overlay pushed on top of
                        // the actual content page (e.g. Duel Trials HtjsonPage).
                        // Scan the page underneath instead of the empty arrow.
                        // DDGuide is the NPC speech bubble (Roland on KC
                        // Report) pushed over the real page; the page stays
                        // usable. Its line is read once via _overlayText.
                        bool guide = topName == "DDGuide";
                        _overlayText = null;
                        if (guide)
                        {
                            // GetTextAll: the whole line, even mid-typewriter.
                            var ddg = topVc.TryCast<Il2CppYgomGame.Single.DDGuideViewController>();
                            string line = LabelExtractor.StripRichText(ddg?.GetTextAll())?.Trim();
                            _overlayText = string.IsNullOrEmpty(line) ? ReadScreenText(topVc.gameObject) : line;
                        }
                        if (topName == "TutorialArrowPart" || topName == "TutorialArrow" || guide)
                        {
                            int count = contentMgr.GetStackCount();
                            if (count >= 2)
                            {
                                var belowVc = contentMgr.GetStackViewController(count - 2);
                                if (belowVc?.gameObject != null)
                                {
                                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                        $"Skipping {topName}, scanning {belowVc.gameObject.name} underneath");
                                    return belowVc.gameObject;
                                }
                            }
                        }

                        return topVc.gameObject;
                    }
                }

                // Fall back to base manager
                var root = GetTopViewGameObject(namedManager, "base");
                if (root != null) return root;

                return null;
            }
            catch
            {
                return null;
            }
        }

        private GameObject GetTopViewGameObject(
            Il2CppSystem.Collections.Generic.Dictionary<string,
                Il2CppYgomSystem.UI.ViewControllerManager> managers,
            string managerName)
        {
            try
            {
                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!managers.TryGetValue(managerName, out mgr)) return null;
                if (mgr == null) return null;

                var topVc = mgr.GetStackTopViewController();
                if (topVc == null) return null;

                return topVc.gameObject;
            }
            catch
            {
                return null;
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
                    _items.Add(new ScreenItem
                    {
                        Go = go,
                        Label = label,
                        Type = ItemType.Slider,
                        SliderComponent = slider
                    });

                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"Slider: \"{label}\" value={slider.value}");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] FindSliders error: {ex.Message}");
            }
        }

        /// <summary>
        /// Finds 3D map objects (NPCs, events, gifts) on the Duel World screen.
        /// These are MapObjectBase components on GameObjects in the scene,
        /// not UI selectables, so they require a separate scan.
        /// </summary>
        private void FindMapObjects()
        {
            try
            {
                var mapObjects = SceneFinder.FindAll<
                    Il2CppYgomGame.Single.MapObjectBase>();

                foreach (var mapObj in mapObjects)
                {
                    if (mapObj == null) continue;
                    var go = mapObj.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;

                    // Log every map object before filtering, to catch special types
                    bool isSchool = false;
                    try
                    {
                        isSchool = mapObj.TryCast<Il2CppYgomGame.Single.SchoolObject>() != null;
                    }
                    catch { }

                    var data = mapObj.mapObjectData;
                    if (data == null)
                    {
                        if (isSchool)
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"SchoolObject FOUND but mapObjectData is null. GO={go.name}");
                        continue;
                    }

                    // Skip non-tappable or hidden objects
                    try
                    {
                        if (data.notTap || data.hidden)
                        {
                            if (isSchool)
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    $"SchoolObject FOUND but filtered: notTap={data.notTap} hidden={data.hidden} GO={go.name}");
                            continue;
                        }
                    }
                    catch { continue; }

                    // Build a label from the object type and GO name
                    string typeName;
                    try
                    {
                        var objType = data.type;
                        typeName = objType switch
                        {
                            Il2CppYgomGame.Single.MapObjectType.NPCChallenge => Loc.Get("map_npc_challenge"),
                            Il2CppYgomGame.Single.MapObjectType.NPCMob => Loc.Get("map_npc_standard"),
                            Il2CppYgomGame.Single.MapObjectType.NPCOrigin => Loc.Get("map_npc_legendary"),
                            Il2CppYgomGame.Single.MapObjectType.FoundGift => Loc.Get("map_gift"),
                            Il2CppYgomGame.Single.MapObjectType.CardTrader => Loc.Get("map_card_trader"),
                            Il2CppYgomGame.Single.MapObjectType.NPCTrainer => Loc.Get("map_npc_trainer"),
                            Il2CppYgomGame.Single.MapObjectType.BonusDuelist => Loc.Get("map_npc_bonus"),
                            _ => go.name
                        };
                    }
                    catch
                    {
                        typeName = go.name;
                    }

                    // Identify special map objects by IL2CPP type
                    try
                    {
                        var school = mapObj.TryCast<Il2CppYgomGame.Single.SchoolObject>();
                        if (school != null)
                            typeName = Loc.Get("map_school");
                    }
                    catch { }

                    _items.Add(new ScreenItem
                    {
                        Go = go,
                        Label = typeName,
                        Type = ItemType.MapObject
                    });

                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"MapObject: \"{typeName}\" GO={go.name}");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] FindMapObjects error: {ex.Message}");
            }
        }

        /// <summary>
        /// Finds deck slots on deck screens. Deck slots are grouped under
        /// per-character DeckListCharaNode headers, and a slot BELONGS to
        /// that character — building a deck in another character's slot
        /// silently binds it to them, and saving asks to SWITCH characters
        /// (2026-07-18 tester: Slifer deck landed in a Joey slot while
        /// playing Yami Yugi). So the walk goes node by node: one header
        /// item per character (activation taps the chara icon like a
        /// sighted tap), then that character's slots labeled
        /// "character: deck". DeckSelectItem is a MonoBehaviour (not a
        /// Selectable) activated via OnClicked().
        /// </summary>
        private void FindDeckItems(GameObject root)
        {
            try
            {
                var seen = new HashSet<int>();

                // The generic Selectable scan already picked up the deck
                // slots (with the game's ellipsized "Starter De…" text) and
                // the character icons ("Lvl: 3"). Drop them; the walk below
                // re-adds every slot with its full name, grouped per owner.
                _items.RemoveAll(it => it.Go != null
                    && (it.Go.GetComponentInParent<Il2CppYgomGame.Deck.DeckSelectItem>() != null
                        || it.Go.GetComponentInParent<Il2CppYgomGame.Deck.DeckListCharaNode>() != null));

                // Keep the header / footer buttons (Copy Deck, Home, Back)
                // after the decks instead of between the filters and them.
                int headerAt = _items.FindIndex(it => it.Go != null
                    && it.Go.GetComponentInParent<Il2CppYgomGame.Menu.HeaderViewController>() != null);
                var tail = new List<ScreenItem>();
                if (headerAt >= 0)
                {
                    tail.AddRange(_items.GetRange(headerAt, _items.Count - headerAt));
                    _items.RemoveRange(headerAt, _items.Count - headerAt);
                }

                var nodes = root.GetComponentsInChildren<
                    Il2CppYgomGame.Deck.DeckListCharaNode>(true);
                if (nodes != null)
                {
                    foreach (var node in nodes)
                    {
                        if (node == null) continue;
                        var nodeGo = node.gameObject;
                        if (nodeGo == null || !nodeGo.activeInHierarchy) continue;

                        string chara = null;
                        bool structure = false;
                        try
                        {
                            structure = node.GetChara()
                                == Il2CppYgomGame.Deck.DeckListCharaNode.STRUCTURE_CHARA_ID;
                            chara = structure
                                ? Loc.Get("deck_structure_group")
                                : LabelExtractor.ResolveCharaName(node.GetChara());
                        }
                        catch { }

                        if (!string.IsNullOrWhiteSpace(chara))
                        {
                            string header = structure ? chara : Loc.Get("deck_chara_group", chara);
                            string level = null;
                            try
                            {
                                if (node.charaLvl != null && node.charaLvl.activeInHierarchy)
                                    level = LabelExtractor.StripRichText(node.charaLvlText?.text)?.Trim();
                            }
                            catch { }
                            if (!string.IsNullOrEmpty(level))
                                header = $"{header}, {level}";

                            _items.Add(new ScreenItem
                            {
                                Go = nodeGo,
                                Label = header,
                                Type = ItemType.Button
                            });
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"DeckCharaNode: \"{chara}\" GO={nodeGo.name}");
                        }

                        AddDeckItemsUnder(nodeGo, chara, seen);
                    }
                }

                // Deck items outside any chara node (other deck screens).
                AddDeckItemsUnder(root, null, seen);
                _items.AddRange(tail);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] FindDeckItems error: {ex.Message}");
            }
        }

        /// <summary>
        /// Adds every active DeckSelectItem under scope, prefixed with the
        /// owning character when known. Blank slots have empty name text —
        /// they are the "new deck" targets, not junk, so they get an
        /// "Empty deck slot" label instead of being skipped.
        /// </summary>
        private void AddDeckItemsUnder(GameObject scope, string chara, HashSet<int> seen)
        {
            var deckItems = scope.GetComponentsInChildren<
                Il2CppYgomGame.Deck.DeckSelectItem>(true);
            if (deckItems == null) return;

            foreach (var deckItem in deckItems)
            {
                if (deckItem == null) continue;
                var go = deckItem.gameObject;
                if (go == null || !go.activeInHierarchy) continue;
                if (!seen.Add(go.GetInstanceID())) continue;

                string label = BuildDeckSlotLabel(deckItem);
                if (!string.IsNullOrWhiteSpace(chara))
                    label = Loc.Get("deck_slot_owner", chara, label);

                _items.Add(new ScreenItem
                {
                    Go = go,
                    Label = label,
                    Type = ItemType.Button
                });

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"DeckItem: \"{label}\" GO={go.name}");
            }
        }

        /// <summary>
        /// Label for one deck-select slot: the full deck name from its
        /// DeckInfo (the on-screen text is ellipsized), then state tags —
        /// Character Deck, in use, can't be used, locked, favorite. The "+"
        /// slot reads as "New deck".
        /// </summary>
        private static string BuildDeckSlotLabel(Il2CppYgomGame.Deck.DeckSelectItem deckItem)
        {
            var mode = deckItem.Mode;
            var info = deckItem.Info;
            bool empty = info == null || info.IsEmpty();

            if (Main.DebugMode)
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"[DeckSlot] go={deckItem.gameObject.name} mode={mode} cid={deckItem.CharaID} " +
                    $"info={(info != null)} name='{info?.Name}' empty={empty} " +
                    $"chara={(info != null && info.IsCharacterDeck())} valid={info?.IsValid} " +
                    $"set={info?.IsSet} locked={info?.IsLocked} " +
                    $"text='{deckItem.deckNameText?.text}'");

            if (mode == Il2CppYgomGame.Deck.DeckSelectItem.MODE.Purchase)
                return Loc.Get("deck_slot_new");

            string name = info?.Name;
            if (string.IsNullOrWhiteSpace(name) || LabelExtractor.ContainsJapanese(name))
                name = LabelExtractor.StripRichText(deckItem.deckNameText?.text);
            if (string.IsNullOrWhiteSpace(name) || LabelExtractor.ContainsJapanese(name))
                name = Loc.Get("deck_slot_empty");

            var parts = new List<string> { name.Trim() };
            if (mode == Il2CppYgomGame.Deck.DeckSelectItem.MODE.Structure)
            {
                // Structure decks read locked + invalid until bought; tapping
                // one offers the shop.
                if (info != null && info.IsLocked) parts.Add(Loc.Get("deck_tag_not_owned"));
            }
            // IsEmpty() is true for every deck here (cards are not loaded on
            // deck select), so it cannot gate the tags.
            else if (info != null)
            {
                if (info.IsCharacterDeck()) parts.Add(Loc.Get("deck_tag_chara_deck"));
                if (info.IsSet) parts.Add(Loc.Get("deck_tag_in_use"));
                bool invalid = !info.IsValid
                    || (deckItem.invalidIcon != null && deckItem.invalidIcon.gameObject.activeInHierarchy)
                    || (deckItem.invalidIconNew != null && deckItem.invalidIconNew.gameObject.activeInHierarchy);
                if (invalid) parts.Add(Loc.Get("deck_tag_invalid"));
                if (info.IsLocked) parts.Add(Loc.Get("deck_tag_locked"));
                bool favorite = (deckItem.favoriteIcon != null && deckItem.favoriteIcon.activeInHierarchy)
                    || (deckItem.favoriteIconNew != null && deckItem.favoriteIconNew.activeInHierarchy);
                if (favorite) parts.Add(Loc.Get("deck_tag_favorite"));
            }
            return string.Join(", ", parts);
        }

        private void FindButtons(GameObject root)
        {
            try
            {
                // Find all Selectables (Button, YgomButton, Toggle, etc.)
                var selectables = root.GetComponentsInChildren<Selectable>(true);
                if (selectables == null) return;

                var processed = new HashSet<GameObject>();
                // One entry per Htjson ItemWidget row: its text area and its
                // icon frame are both buttons and would read identically.
                var itemWidgets = new HashSet<int>();
                foreach (var item in _items)
                {
                    processed.Add(item.Go);
                    var owner = ItemWidgetRegistry.FindOwningWidget(item.Go);
                    if (owner != null) itemWidgets.Add(owner.GetInstanceID());
                }

                foreach (var selectable in selectables)
                {
                    if (selectable == null) continue;

                    var go = selectable.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    if (processed.Contains(go)) continue;

                    // The game disables the current Htjson category tab
                    // (shop Must-buy / Special ...). Keep it, marked selected,
                    // so the tab bar reads complete.
                    bool selectedTab = !selectable.interactable && IsSelectedHtjsonTab(go);
                    if (!selectable.interactable && !selectedTab) continue;

                    // Skip slider sub-elements (already found as Sliders)
                    if (go.GetComponent<Slider>() != null) continue;
                    if (IsChildOfSlider(go, root)) continue;

                    // Scrollbars only mirror the list position
                    if (go.GetComponent<Scrollbar>() != null) continue;

                    // Htjson hides an inactive category panel by moving it
                    // off-screen with an InvisibleElement, not by disabling it
                    // (shop: the previous tab's packs stay "active").
                    if (IsUnderInvisibleElement(go)) continue;

                    // Skip common layout/background elements — except Htjson
                    // panels drawn as buttons (shop pack entries)
                    string goName = go.name.ToLower();
                    if (IsLayoutElement(goName) && !IsHtjsonButtonPanel(go)) continue;

                    // Skip Htjson noise elements (decorative icons, promo banners)
                    if (IsJunkHtjsonElement(go.name)) continue;

                    var itemWidget = ItemWidgetRegistry.FindOwningWidget(go);
                    if (itemWidget != null && !itemWidgets.Add(itemWidget.GetInstanceID())) continue;

                    string label = LabelExtractor.GetLabel(go);
                    if (selectedTab) label = Loc.Get("screen_tab_selected", label);

                    // Annotate tab buttons so users can distinguish tabs from content
                    try
                    {
                        var ygomTab = go.GetComponent<Il2CppYgomSystem.UI.YgomTabButton>();
                        if (ygomTab == null)
                            ygomTab = go.GetComponentInParent<Il2CppYgomSystem.UI.YgomTabButton>();
                        if (ygomTab != null)
                            label += ygomTab.isSelected ? ", selected tab" : ", tab";
                    }
                    catch { }

                    processed.Add(go);
                    _items.Add(new ScreenItem
                    {
                        Go = go,
                        Label = label,
                        Type = ItemType.Button
                    });

                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"Button: \"{label}\" ({go.name})");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] FindButtons error: {ex.Message}");
            }
        }

        private static bool NextSiblingIsAccordion(Transform t)
        {
            var parent = t?.parent;
            if (parent == null) return false;
            int next = t.GetSiblingIndex() + 1;
            return next < parent.childCount
                && parent.GetChild(next).GetComponent<Il2CppYgomSystem.UI.AccordionLayoutElement>() != null;
        }

        /// <summary>
        /// True for the disabled entry of an Htjson tab bar: a ButtonWidget
        /// "btn" with an HtjsonParam whose parent holds other such buttons.
        /// The game disables exactly the selected tab.
        /// </summary>
        private static bool IsSelectedHtjsonTab(GameObject go)
        {
            try
            {
                if (go.name != "btn") return false;
                if (go.GetComponent<Il2CppYgomSystem.Htjson.ButtonWidget>() == null) return false;
                if (go.GetComponent<Il2CppYgomSystem.Htjson.HtjsonParam>() == null) return false;

                var parent = go.transform.parent;
                if (parent == null) return false;

                // Accordion headers (Scene Album groups) also sit side by side
                // as btns; a disabled one is a locked group, not a tab.
                if (NextSiblingIsAccordion(go.transform)) return false;

                int tabs = 0;
                for (int i = 0; i < parent.childCount; i++)
                {
                    var c = parent.GetChild(i);
                    if (c.name == "btn" && c.gameObject.activeInHierarchy
                        && c.GetComponent<Il2CppYgomSystem.Htjson.ButtonWidget>() != null)
                        tabs++;
                }
                return tabs >= 3;
            }
            catch { return false; }
        }

        /// <summary>
        /// True when an enabled Htjson InvisibleElement sits on the object or
        /// an ancestor: the game parked that subtree off-screen.
        /// </summary>
        private static bool IsUnderInvisibleElement(GameObject go)
        {
            try
            {
                var inv = go.GetComponentInParent<Il2CppYgomSystem.Htjson.InvisibleElement>();
                return inv != null && inv.enabled;
            }
            catch { return false; }
        }

        /// <summary>
        /// Htjson "vl"/"hl" panels that are real buttons (a YgomButton on an
        /// HtjsonNode drawn with a GUI_T_ComButton sprite — shop pack
        /// entries — or a GUI_T_MenuBtnInfoWindow one — KC Report rows).
        /// Plain layout containers use window sprites instead.
        /// </summary>
        private static bool IsHtjsonButtonPanel(GameObject go)
        {
            try
            {
                if (go.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>() == null) return false;
                if (go.GetComponent<Il2CppYgomSystem.UI.YgomButton>() == null) return false;
                string sprite = go.GetComponent<Image>()?.sprite?.name;
                // GUI_T_MenuBtnInfoWindow: KC Report rows.
                return sprite != null && (sprite.StartsWith("GUI_T_ComButton")
                    || sprite.StartsWith("GUI_T_MenuBtnInfoWindow"));
            }
            catch { return false; }
        }

        private static bool IsLayoutElement(string goName)
        {
            return goName == "vl" || goName == "hl" || goName == "background"
                || goName == "mask" || goName == "fillbg" || goName == "fill"
                || goName == "fillmask" || goName == "handle"
                || goName == "handleslidearea" || goName == "fillarea"
                || goName == "slidingarea" || goName == "frame"
                || goName == "bgcover" || goName == "titleset";
        }

        /// <summary>
        /// Filters out Htjson noise elements that clutter the scan without adding value.
        /// "Icon" elements are decorative images next to ButtonSet items.
        /// "Crst" is the crystal store promotional banner in screen headers.
        /// </summary>
        private static bool IsJunkHtjsonElement(string goName)
        {
            return goName == "Icon" || goName == "Crst";
        }

        private bool IsChildOfSlider(GameObject go, GameObject root)
        {
            try
            {
                var sliders = root.GetComponentsInChildren<Slider>(true);
                if (sliders == null) return false;

                foreach (var slider in sliders)
                {
                    if (slider == null) continue;
                    if (go.transform.IsChildOf(slider.transform))
                        return true;
                }
            }
            catch { }
            return false;
        }

        #endregion

        #region Input

        private void ProcessInput()
        {
            if (_textMode)
            {
                ProcessTextModeInput();
                return;
            }

            if (_items.Count == 0)
            {
                if (InputManager.TryConsumeKeyDown(KeyCode.Space))
                {
                    if (IsTutorialArrowActive())
                        DismissTutorialArrow();
                    else
                    {
                        _scanned = false;
                        _scanDelay = 0.1f;
                        _scanAttempts = 0;
                        ScreenReader.Say(Loc.Get("screen_rescan"));
                    }
                }
                else if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                    || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
                {
                    GoBack();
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
                if (GameStateTracker.CurrentScreen == GameScreen.Home)
                    CycleMapArea(-1);
                else
                    AdjustSlider(-1);
            }
            else if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.RightArrow))
            {
                if (GameStateTracker.CurrentScreen == GameScreen.Home)
                    CycleMapArea(1);
                else
                    AdjustSlider(1);
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                // START on the download screen is pressed through its own
                // wiring (not a generic click) — see TryPressDownloadStart.
                if (_focusIndex >= 0 && _focusIndex < _items.Count
                    && _items[_focusIndex].Go != null
                    && _items[_focusIndex].Go == GetDownloadStartButton()
                    && TryPressDownloadStart())
                    return;
                ActivateCurrentItem();
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                AnnounceCurrentItem();
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.V))
            {
                // Card details for a card item (side-pane reward / pack lists)
                AnnounceCardDetails();
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.T))
            {
                // Re-read page text (Htjson pages with explanatory content)
                if (!string.IsNullOrEmpty(_lastReadText))
                    ScreenReader.Say(_lastReadText);
                else
                    ScreenReader.Say(Loc.Get("screen_no_text"));
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                // If a click-to-continue TutorialArrow is active, dismiss it
                // instead of rescanning. Pointer arrows (UI or world target)
                // must be advanced via their target — a screen-center dismiss
                // can strand the tutorial gate with no guidance (v10.9.0 GX
                // Series-unlock log, 2026-07-09) — so those fall through to
                // the normal rescan.
                if (IsTutorialArrowActive() && IsArrowClickToContinue())
                {
                    MelonLogger.Msg(
                        "[ScreenBtn] Space consumed to dismiss click-to-continue arrow");
                    DismissTutorialArrow();
                    return;
                }
                // Always-on: diagnoses "pressed Space, nothing happened" —
                // shows Space reached SBH, on which screen, with the arrow state.
                MelonLogger.Msg(
                    $"[ScreenBtn] Space rescan on '{_screenRoot?.name}' " +
                    $"(items were {_items.Count}, arrowActive={IsTutorialArrowActive()})");
                _scanned = false;
                _scanDelay = 0.3f;
                _scanAttempts = 0;
                ScreenReader.Say(Loc.Get("screen_rescan"));
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Escape))
            {
                // PvP Arena reads Escape itself; backing out too would skip a level
                if (!TryLeaveEscapeToPvp())
                    GoBack();
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Backspace))
            {
                GoBack();
            }
        }

        /// <summary>
        /// Input processing for text-only screens (scenarios, tutorials).
        /// Enter/Space to advance, Tab to re-read.
        /// </summary>
        private void ProcessTextModeInput()
        {
            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                || InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                // Download finished: Enter presses START instead of advancing
                // the demo. Leaves the scenario advance path untouched otherwise.
                if (TryPressDownloadStart()) return;
                AdvanceScreen();
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                // Re-read current text
                if (!string.IsNullOrEmpty(_lastReadText))
                    ScreenReader.Say(_lastReadText);
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
            {
                GoBack();
            }
        }

        #endregion

        #region Actions

        // Placeholder labels that mean "real text hasn't resolved yet": a bare
        // GO name gets cleaned to one of these, and Htjson cells fall back to a
        // date badge ("Today") or an image-cell name ("card").
        private static readonly HashSet<string> _weakLabels =
            new HashSet<string> { "Today", "card", "Button" };

        // Debug: cells whose subtree has already been dumped this session.
        private static readonly HashSet<int> _weakLabelDumped = new();

        /// <summary>
        /// Debug only: logs the item's own subtree (active state, texts, image
        /// sprites, Htjson nodes; capped at 40 lines) when its label never
        /// resolved, so the real content source can be found.
        /// </summary>
        private static void DumpWeakLabelTree(GameObject root)
        {
            try
            {
                MelonLogger.Msg($"[WeakLabel] Dump for {root.name} (parent {root.transform.parent?.name})");
                var top = root.transform;
                int lines = 0;
                foreach (var tr in top.GetComponentsInChildren<Transform>(true))
                {
                    if (++lines > 40) { MelonLogger.Msg("[WeakLabel] ... (truncated)"); break; }
                    var go = tr.gameObject;
                    var sb = new System.Text.StringBuilder();
                    int depth = 0;
                    for (var x = tr; x != null && x != top; x = x.parent) depth++;
                    sb.Append(new string(' ', depth * 2)).Append(go.name);
                    if (!go.activeInHierarchy) sb.Append(" [inactive]");
                    var txt = go.GetComponent<Text>();
                    if (txt != null) sb.Append($" text=\"{txt.text}\"");
                    var img = go.GetComponent<Image>();
                    if (img != null && img.sprite != null) sb.Append($" sprite={img.sprite.name}");
                    var raw = go.GetComponent<RawImage>();
                    if (raw != null && raw.texture != null) sb.Append($" tex={raw.texture.name}");
                    var node = go.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>();
                    if (node != null) sb.Append(" [HtjsonNode]");
                    MelonLogger.Msg("[WeakLabel] " + sb);
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[WeakLabel] dump error: {ex.Message}");
            }
        }
        /// <summary>
        /// True when a label is a placeholder rather than resolved content —
        /// a known weak token, or nothing more than the cleaned GameObject name.
        /// Used to decide whether to re-resolve the label live on navigation.
        /// </summary>
        private static bool IsWeakLabel(string label, GameObject go)
        {
            if (string.IsNullOrEmpty(label)) return true;
            if (_weakLabels.Contains(label)) return true;
            if (go != null && label == LabelExtractor.CleanGoName(go.name)) return true;
            return false;
        }

        /// <summary>
        /// True when the scanned root is a live HtjsonPage but the content
        /// stack's top is a different HtjsonPage.
        /// </summary>
        private bool IsOtherHtjsonPageOnTop()
        {
            if (ReferenceEquals(_screenRoot, null) || !LabelExtractor.IsAlive(_screenRoot)
                || _screenRoot.name != "HtjsonPage") return false;
            var top = GetTopVc("content")?.gameObject;
            return top != null && top.name == "HtjsonPage" && top != _screenRoot;
        }

        /// <summary>
        /// Rescans the same screen after its rows were rebuilt underneath
        /// the cached item list (the root itself survived).
        /// </summary>
        private void ForceRowRescan()
        {
            _items.Clear();
            _focusIndex = 0;
            _scanned = false;
            _scanDelay = 0.3f;
            _scanAttempts = 0;
        }

        private void AnnounceCurrentItem(bool queued = false)
        {
            if (_focusIndex < 0 || _focusIndex >= _items.Count) return;

            var item = _items[_focusIndex];

            // Guard: button may have been destroyed since scan. Drop it and
            // read the next live item; when nothing live is left the page
            // rebuilt itself, so scan again rather than going silent.
            if (!LabelExtractor.IsAlive(item.Go))
            {
                _items.RemoveAt(_focusIndex);
                if (_focusIndex >= _items.Count) _focusIndex = Math.Max(0, _items.Count - 1);
                if (_items.Exists(i => LabelExtractor.IsAlive(i.Go)))
                    AnnounceCurrentItem(queued);
                else
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "All cached items destroyed — rescanning");
                    ForceRowRescan();
                }
                return;
            }

            // Some Htjson list rows (login-bonus reward cells, promo cards) load
            // their real text asynchronously after the one-shot scan, leaving a
            // weak placeholder label ("Today", "card", or a bare GO name). When
            // the cached label still looks like a placeholder, re-resolve it live
            // off the current GameObject so a headline that has since loaded is
            // read instead of the stale placeholder.
            if (IsWeakLabel(item.Label, item.Go))
            {
                try
                {
                    string fresh = LabelExtractor.GetLabel(item.Go);
                    if (!string.IsNullOrEmpty(fresh) && fresh != item.Label
                        && !IsWeakLabel(fresh, item.Go))
                    {
                        item.Label = fresh;
                    }
                }
                catch { }
            }
            if (Main.DebugMode && IsWeakLabel(item.Label, item.Go) && item.Go != null
                && _weakLabelDumped.Add(item.Go.GetInstanceID()))
                DumpWeakLabelTree(item.Go);
            int pos = _focusIndex + 1;
            int total = _items.Count;

            string msg;
            if (item.Type == ItemType.Slider && item.SliderComponent != null)
            {
                int val = Mathf.RoundToInt(item.SliderComponent.value);
                int min = Mathf.RoundToInt(item.SliderComponent.minValue);
                int max = Mathf.RoundToInt(item.SliderComponent.maxValue);
                msg = Loc.Get("screen_slider_item", pos, total, item.Label, val, min, max);
            }
            else
            {
                msg = Loc.Get("screen_button_item", pos, total, item.Label);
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
        }

        /// <summary>
        /// Cycles between Duel World map areas by calling SingleViewController.StartmapRotation(int).
        /// </summary>
        private void CycleMapArea(int direction)
        {
            _currentMapArea += direction;
            if (_currentMapArea < 0) _currentMapArea = _mapAreaNames.Length - 1;
            if (_currentMapArea >= _mapAreaNames.Length) _currentMapArea = 0;

            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("content", out mgr) || mgr == null) return;

                var topVc = mgr.GetStackTopViewController();
                if (topVc == null) return;

                var singleVcType = FindVcType("Single");
                if (singleVcType == null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "SingleViewController type not found");
                    return;
                }

                var method = singleVcType.GetMethod("StartmapRotation",
                    BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(int) }, null);
                if (method == null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "StartmapRotation(int) not found");
                    return;
                }

                var ctor = singleVcType.GetConstructor(new[] { typeof(IntPtr) });
                if (ctor == null) return;

                var castVc = ctor.Invoke(new object[] { topVc.Pointer });
                method.Invoke(castVc, new object[] { _currentMapArea });

                string areaName = Loc.Get($"map_area_{_mapAreaNames[_currentMapArea].ToLower()}");
                ScreenReader.Say(areaName);

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Map area changed to {_mapAreaNames[_currentMapArea]} ({_currentMapArea})");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] CycleMapArea error: {ex.Message}");
            }
        }

        /// <summary>
        /// Activates a 3D map object by calling MapObjectBase.TapObject(ViewControllerManager).
        /// </summary>
        private void ActivateMapObject(ScreenItem item)
        {
            try
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Tapping map object: {item.Label} ({item.Go.name})");

                var mapObj = item.Go.GetComponent<Il2CppYgomGame.Single.MapObjectBase>();
                if (mapObj == null)
                {
                    ScreenReader.Say(Loc.Get("screen_click_error"));
                    return;
                }

                // Get the content ViewControllerManager to pass to TapObject
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null)
                {
                    ScreenReader.Say(Loc.Get("screen_click_error"));
                    return;
                }

                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (!namedManager.TryGetValue("content", out contentMgr) || contentMgr == null)
                {
                    ScreenReader.Say(Loc.Get("screen_click_error"));
                    return;
                }

                mapObj.TapObject(contentMgr);
                ScreenReader.Say(item.Label);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] ActivateMapObject error: {ex.Message}");
                ScreenReader.Say(Loc.Get("screen_click_error"));
            }
        }

        private void ActivateCurrentItem()
        {
            if (_focusIndex < 0 || _focusIndex >= _items.Count) return;

            var item = _items[_focusIndex];

            // Guard: button may have been destroyed since scan
            if (!LabelExtractor.IsAlive(item.Go))
            {
                ScreenReader.Say(Loc.Get("screen_click_error"));
                _items.RemoveAt(_focusIndex);
                if (_focusIndex >= _items.Count) _focusIndex = Math.Max(0, _items.Count - 1);
                return;
            }

            // Map objects: call TapObject on the MapObjectBase component
            if (item.Type == ItemType.MapObject)
            {
                ActivateMapObject(item);
                return;
            }

            // Side-pane cards and Selectable-less tabs (ScreenButtonHandler.Gate.cs)
            if (TryActivateSidePaneItem(item))
                return;

            // Header Back button: use GoBack() directly (SendBack on content VC).
            // The BackButton has no onClick listener and TryCallVcMethod only checks
            // the content VC, not the header VC where BackButton lives.
            if (item.Go.name == "BackButton")
            {
                GoBack();
                return;
            }

            // Deck panel (pre-duel screen): opens Deck Select
            try
            {
                var deckPanel = item.Go.GetComponentInParent<Il2CppYgomGame.Menu.HomeDeckPanel>();
                if (deckPanel != null)
                {
                    deckPanel.OnDeck();
                    ScreenReader.Say(item.Label);
                    return;
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Deck panel error: {ex.Message}");
            }

            // Deck items: call OnClicked() directly (DeckSelectItem is not a Selectable)
            try
            {
                var deckItem = item.Go.GetComponent<Il2CppYgomGame.Deck.DeckSelectItem>();
                if (deckItem != null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"Activating deck item: {item.Label}");
                    deckItem.OnClicked();
                    ScreenReader.Say(item.Label);
                    return;
                }
            }
            catch { }

            // Deck character group header: tap the chara icon the way a
            // sighted tap does (expands/selects that character's group).
            try
            {
                var charaNode = item.Go.GetComponent<
                    Il2CppYgomGame.Deck.DeckListCharaNode>();
                if (charaNode != null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"Activating deck chara group: {item.Label}");
                    charaNode.CharaIconClicked();
                    ScreenReader.Say(item.Label);
                    // Group expand/collapse changes which slots exist —
                    // reuse the tab-rescan delay for a full content rescan.
                    _tabRescanDelay = 0.8f;
                    return;
                }
            }
            catch { }

            // Route through TutorialArrow ipclick if present — direct clicks
            // don't satisfy the tutorial condition (documented in game-api.md)
            if (IsTutorialArrowActive() && ActivateViaTutorialArrow(item.Label, item.Go))
                return;

            try
            {
                // PvP Arena: banners and sub-menu buttons swap the menu in place
                SchedulePvpRescan(item.Go);

                // Detect tab button activation — schedule content rescan
                try
                {
                    var tabBtn = item.Go.GetComponent<Il2CppYgomSystem.UI.YgomTabButton>();
                    if (tabBtn == null)
                        tabBtn = item.Go.GetComponentInParent<Il2CppYgomSystem.UI.YgomTabButton>();
                    if (tabBtn != null)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            "Tab button activated, scheduling content rescan");
                        _tabRescanDelay = 1.0f;
                    }
                }
                catch { }

                // Chronicle "Special Processing" category tabs (Card Selection,
                // Rim Color, …) are Htjson btn widgets, not YgomTabButtons, so
                // they miss the detection above. Activating one swaps the option
                // list in place with no VC change — schedule a rescan so the new
                // options are announced without a manual Space. The shop lineup's
                // category tabs (Must-buy, BOXes, Decks, Items, Special) are the
                // same kind of Htjson btn and swap the pack list the same way.
                if ((_isChroniclePage || IsAsyncLineupScreen())
                    && _tabRescanDelay < 0f && item.Go.name == "btn")
                {
                    try
                    {
                        var bw = item.Go.GetComponentInParent<Il2CppYgomSystem.Htjson.ButtonWidget>();
                        if (bw != null)
                        {
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                "Htjson category tab activated, scheduling content rescan");
                            _tabRescanDelay = 0.8f;
                        }
                    }
                    catch { }
                }

                // Htjson accordion header (Scene Album groups, the Filter
                // panel): an AccordionLayoutElement right after the button (or
                // after its row), or inside it, opens / closes in place.
                // Rescan so its rows appear, keeping focus on the header.
                try
                {
                    var tr = item.Go.transform;
                    bool accordion = NextSiblingIsAccordion(tr) || NextSiblingIsAccordion(tr.parent);
                    for (int c = 0; !accordion && c < tr.childCount; c++)
                        accordion = tr.GetChild(c).GetComponent<Il2CppYgomSystem.UI.AccordionLayoutElement>() != null;
                    if (accordion)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            "Accordion header activated, scheduling rescan");
                        _tabRescanDelay = 0.6f;
                        _refocusGo = item.Go;
                    }
                }
                catch { }

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"Activating: {item.Label} ({item.Go.name})");

                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);

                // Strategy 1: Htjson ButtonWidget — get its YgomButton and fire
                // the full click cycle so the Htjson dispatch chain fires properly.
                bool handled = false;
                var buttonWidget = item.Go.GetComponentInParent<Il2CppYgomSystem.Htjson.ButtonWidget>();
                if (buttonWidget != null)
                {
                    var ygomBtn = buttonWidget.button;
                    if (ygomBtn != null && ygomBtn.gameObject != null)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Htjson ButtonWidget found, clicking YgomButton on {ygomBtn.gameObject.name}");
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
                        handled = true;
                    }
                }

                // Strategy 1b: Htjson CheckBoxWidget — extends Button directly,
                // OnPointerClick dispatches to its HtjsonReceiver.
                if (!handled)
                {
                    var checkBox = item.Go.GetComponent<Il2CppYgomSystem.Htjson.CheckBoxWidget>();
                    if (checkBox != null)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Htjson CheckBoxWidget found on {item.Go.name}");
                        checkBox.OnPointerClick(eventData);
                        handled = true;
                    }
                }

                // Strategy 2: Full click cycle via ExecuteEvents (standard Unity buttons).
                // Uses pointerDown → pointerUp → pointerClick to better simulate real
                // touch input. Some UI elements need the full cycle to trigger properly.
                if (!handled)
                {
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        item.Go, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        item.Go, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                    handled = UnityEngine.EventSystems.ExecuteEvents.Execute(
                        item.Go, eventData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                }

                // Strategy 3: Try On{GoName}Button() on the content ViewController.
                // Many game screens wire world/map buttons to VC methods by convention.
                // Always attempt this even if ExecuteEvents returned true — world buttons
                // (Gate, Shop, Labo) have YgomButton children whose OnPointerClick only
                // plays a sound effect without navigating. The actual navigation is done
                // by the VC method (OnShopButton, OnGateButton, etc.).
                if (!handled)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"ExecuteEvents found no handler on {item.Go.name}, trying VC method");
                }
                if (TryCallVcMethod(item.Go))
                    handled = true;

                // Strategy 4: Htjson ButtonSet / div — ExecuteEvents on these only
                // fires YgomButton's sound effect (IPointerClickHandler), not the
                // Button.onClick listeners where the Htjson link/expand handler is
                // registered. Fire onClick.Invoke() directly on the item and its
                // parents to trigger the actual handler.
                if (item.Go.name == "ButtonSet" || item.Go.name == "div")
                {
                    try
                    {
                        // Try onClick.Invoke on the item itself
                        var btn = item.Go.GetComponent<Button>();
                        if (btn != null && btn.onClick != null)
                        {
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"ButtonSet onClick.Invoke on {item.Go.name}");
                            btn.onClick.Invoke();
                            handled = true;
                        }

                        // Also walk up parents and fire onClick on any Button found.
                        // The expand/link handler is often on the container parent.
                        var parent = item.Go.transform.parent;
                        int depth = 0;
                        while (parent != null && depth < 4)
                        {
                            var parentBtn = parent.GetComponent<Button>();
                            if (parentBtn != null && parentBtn.onClick != null)
                            {
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    $"ButtonSet parent onClick.Invoke on {parent.gameObject.name}");
                                parentBtn.onClick.Invoke();
                                handled = true;
                                break;
                            }
                            parent = parent.parent;
                            depth++;
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"ButtonSet onClick failed: {ex.Message}");
                    }
                }

                // Strategy 4b: TextArea with sibling ButtonSet — Htjson link handler.
                // SetButtonLink binds webapi URLs as runtime onClick listeners on
                // the ButtonSet, not the TextArea. Check siblings when on a TextArea.
                if (!handled && item.Go.name == "TextArea")
                {
                    var itemParent = item.Go.transform.parent;
                    if (itemParent != null)
                    {
                        var siblingBtnSet = itemParent.Find("ButtonSet");
                        if (siblingBtnSet != null)
                        {
                            var btnSetBtn = siblingBtnSet.GetComponent<Button>();
                            if (btnSetBtn != null && btnSetBtn.onClick != null)
                            {
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    $"TextArea -> sibling ButtonSet onClick.Invoke");
                                btnSetBtn.onClick.Invoke();
                                handled = true;
                            }
                        }
                    }
                }

                // Strategy 5: onClick.Invoke as last resort
                if (!handled)
                {
                    var button = item.Go.GetComponent<Button>();
                    if (button != null)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Trying onClick.Invoke on {item.Go.name}");
                        button.onClick.Invoke();
                        handled = true;
                    }
                }

                if (handled)
                    ScreenReader.Say(item.Label);
                else
                    ScreenReader.Say(Loc.Get("screen_click_error"));
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Activate error: {ex.Message}");
                ScreenReader.Say(Loc.Get("screen_click_error"));
            }
        }

        /// <summary>
        /// Tries to call a matching method on the content ViewController for a button.
        /// Searches for On{GoName}Button() or On{GoName}() on the VC via reflection.
        /// This is the generic pattern used by many game screens (e.g. SingleViewController
        /// has OnGateButton, OnShopButton, OnLaboButton, OnColosseumButton).
        ///
        /// If the initial GO name doesn't match, walks up the parent hierarchy to find
        /// a meaningful name. This handles dedup'd buttons where the child "YgomButton"
        /// was kept but the parent "Gate"/"Shop"/"Labo" has the name the VC method expects.
        ///
        /// IL2CPP note: GetStackTopViewController() returns the base ViewController type.
        /// We must find the actual derived type (e.g. SingleViewController) by searching
        /// loaded assemblies, then create a properly-typed wrapper around the same pointer.
        /// </summary>
        private bool TryCallVcMethod(GameObject buttonGo)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("content", out mgr) || mgr == null)
                    return false;

                var topVc = mgr.GetStackTopViewController();
                if (topVc == null || topVc.gameObject == null) return false;

                string vcGoName = topVc.gameObject.name;
                var actualType = FindVcType(vcGoName);
                if (actualType == null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"No VC type found for GO '{vcGoName}'");
                    return false;
                }

                // Try the button's GO name, then walk up parents to find a match.
                // World buttons have a parent hierarchy like Gate > YgomButton,
                // and the VC method is OnGateButton(), not OnYgomButtonButton().
                var current = buttonGo.transform;
                int maxDepth = 4;
                while (current != null && maxDepth-- > 0)
                {
                    string cleanName = current.gameObject.name.Replace("(Clone)", "").Trim();

                    string[] methodNames = {
                        $"On{cleanName}Button",
                        $"On{cleanName}"
                    };

                    foreach (var methodName in methodNames)
                    {
                        var method = actualType.GetMethod(methodName,
                            BindingFlags.Public | BindingFlags.Instance,
                            null, Type.EmptyTypes, null);

                        if (method != null)
                        {
                            var ctor = actualType.GetConstructor(new[] { typeof(IntPtr) });
                            if (ctor == null) continue;

                            var castVc = ctor.Invoke(new object[] { topVc.Pointer });
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                $"Calling {actualType.Name}.{methodName}()");
                            method.Invoke(castVc, null);
                            return true;
                        }
                    }

                    current = current.parent;
                }

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"No matching VC method for {buttonGo.name} (checked parents)");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] VC method error: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Cache of VC GO name → actual managed Type for derived ViewControllers.
        /// </summary>
        private static readonly Dictionary<string, Type> _vcTypeCache = new();

        /// <summary>
        /// Finds the actual derived ViewController type for a given GO name.
        /// Searches loaded assemblies for {GoName}ViewController with an IntPtr constructor
        /// (the standard IL2CPP interop wrapper pattern).
        /// </summary>
        private static Type FindVcType(string vcGoName)
        {
            if (_vcTypeCache.TryGetValue(vcGoName, out var cached))
                return cached;

            string targetName = vcGoName + "ViewController";

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    foreach (var type in asm.GetTypes())
                    {
                        if (type.Name != targetName) continue;
                        if (type.GetConstructor(new[] { typeof(IntPtr) }) == null) continue;

                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Found VC type: {type.FullName} for GO '{vcGoName}'");
                        _vcTypeCache[vcGoName] = type;
                        return type;
                    }
                }
                catch { }
            }

            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                $"No VC type found matching '{targetName}'");
            _vcTypeCache[vcGoName] = null;
            return null;
        }

        /// <summary>
        /// Resolves a managed ViewController Type by its exact runtime type
        /// name (from GetIl2CppType().Name), rather than guessing it from the
        /// GameObject name. Needed when the GO name differs from the class —
        /// e.g. GO "CardCenterMainMenu" is class CardCenterViewController, so
        /// the {GoName}ViewController guess mis-resolves and back navigation
        /// dead-ends (2026-07-19 tester stuck on the Duel Studio menu).
        /// </summary>
        private static Type FindVcTypeByName(string typeName)
        {
            if (string.IsNullOrEmpty(typeName)) return null;
            string cacheKey = "#type:" + typeName;
            if (_vcTypeCache.TryGetValue(cacheKey, out var cached))
                return cached;

            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    foreach (var type in asm.GetTypes())
                    {
                        if (type.Name != typeName) continue;
                        if (type.GetConstructor(new[] { typeof(IntPtr) }) == null) continue;
                        _vcTypeCache[cacheKey] = type;
                        return type;
                    }
                }
                catch { }
            }
            _vcTypeCache[cacheKey] = null;
            return null;
        }

        #region First-run download

        // Cached reference to the first-run download screen (null when absent).
        private Il2CppYgomGame.Menu.DownloadViewController _downloadVc;
        private float _downloadPollTimer;
        private bool _downloadStartAnnounced;

        private static readonly string[] DownloadSearchManagers =
            { "content", "sub", "subcontent", "base", "root", "overlay" };

        /// <summary>
        /// Finds the first-run DownloadViewController on any manager stack.
        /// It sits beneath the ScenarioPlayerPart demo that plays while the
        /// game data downloads.
        /// </summary>
        private static Il2CppYgomGame.Menu.DownloadViewController FindDownloadVc()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                foreach (var name in DownloadSearchManagers)
                {
                    Il2CppYgomSystem.UI.ViewControllerManager mgr;
                    if (!named.TryGetValue(name, out mgr) || mgr == null) continue;
                    int count = mgr.GetStackCount();
                    for (int i = 0; i < count; i++)
                    {
                        var vc = mgr.GetStackViewController(i)
                            ?.TryCast<Il2CppYgomGame.Menu.DownloadViewController>();
                        if (vc != null) return vc;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn", $"FindDownloadVc error: {ex.Message}");
            }
            return null;
        }

        /// <summary>
        /// Returns the START button when the download has finished and the
        /// button is showing, otherwise null.
        /// </summary>
        private GameObject GetDownloadStartButton()
        {
            if (_downloadVc == null || !LabelExtractor.IsAlive(_downloadVc.gameObject))
                _downloadVc = FindDownloadVc();
            if (_downloadVc == null) return null;
            try
            {
                if (!_downloadVc.finishDownload) return null;
                var btn = _downloadVc.skipButton;
                if (btn == null || !btn.activeInHierarchy) return null;
                return btn;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn", $"Download state read error: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Twice a second while a text-mode screen or the Download screen is up, announces once when
        /// the first-run download completes and START becomes available.
        /// </summary>
        private void PollFirstDownload()
        {
            if (_downloadStartAnnounced) return;
            _downloadPollTimer -= Time.unscaledDeltaTime;
            if (_downloadPollTimer > 0f) return;
            _downloadPollTimer = 0.5f;

            var btn = GetDownloadStartButton();
            if (btn == null) return;

            _downloadStartAnnounced = true;
            string label = LabelExtractor.GetLabel(btn);
            if (string.IsNullOrEmpty(label)) label = btn.name;
            MelonLogger.Msg($"[ScreenBtn] First download complete, start button \"{label}\" ({btn.name}) success={_downloadVc.successDownload}");
            ScreenReader.Say(Loc.Get("screen_download_complete", label));

            // Button mode (the redownload quiz): put START first in the list
            // and focus it, so Enter presses it.
            if (!_textMode && _scanned)
            {
                _items.RemoveAll(i => i.Go == btn);
                _items.Insert(0, new ScreenItem { Go = btn, Label = label, Type = ItemType.Button });
                _focusIndex = 0;
            }
        }

        /// <summary>
        /// Presses the download screen's START button through its own click
        /// wiring. Returns false (leaving Enter to the scenario) when the
        /// download is not finished.
        /// </summary>
        private bool TryPressDownloadStart()
        {
            var btn = GetDownloadStartButton();
            if (btn == null) return false;
            try
            {
                var uiButton = btn.GetComponent<Button>();
                if (uiButton != null && uiButton.interactable)
                {
                    MelonLogger.Msg("[ScreenBtn] Download START: Button.onClick.Invoke()");
                    uiButton.onClick.Invoke();
                }
                else
                {
                    MelonLogger.Msg($"[ScreenBtn] Download START: no usable Button (found={uiButton != null}), calling OnSkip()");
                    _downloadVc.OnSkip();
                }
                return true;
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Download START failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("dialog_click_error"));
                return true;
            }
        }

        #endregion
        /// <summary>
        /// Advances a text-mode screen by simulating a pointer click on the root.
        /// This triggers OnPointerClick on scenario/dialogue screens.
        /// </summary>
        private void AdvanceScreen()
        {
            if (_screenRoot == null) return;

            try
            {
                // ScenarioPlayerPart: advance the scenario text via click events.
                // Always try direct ExecuteEvents first — TutorialArrow ipclick may
                // point to an unrelated UI element (e.g., DuelButton) rather than
                // the scenario advancement control.
                if (_screenRoot.name.Contains("Scenario"))
                {
                    var scenarioVc = _screenRoot.GetComponent<Il2CppYgomGame.Scenario.ScenarioPlayViewController>();
                    if (scenarioVc != null)
                    {
                        // Capture the pre-click scene text so the fallback below
                        // can tell whether the synthetic click actually advanced.
                        string preText = ReadScenarioMessageText(_screenRoot);

                        var go = scenarioVc.gameObject;
                        var eventData = new UnityEngine.EventSystems.PointerEventData(
                            UnityEngine.EventSystems.EventSystem.current);
                        eventData.position = new Vector2(
                            Screen.width / 2f, Screen.height / 2f);
                        eventData.button = UnityEngine.EventSystems.PointerEventData.InputButton.Left;
                        eventData.clickCount = 1;

                        // Populate raycast data so OnPointerClick sees a valid hit.
                        // Some scenarios reject clicks with empty raycast info
                        // (stage-up animations, transition screens).
                        var rayResult = new UnityEngine.EventSystems.RaycastResult();
                        rayResult.gameObject = go;
                        eventData.pointerCurrentRaycast = rayResult;
                        eventData.pointerPressRaycast = rayResult;
                        eventData.pointerPress = go;
                        eventData.pressPosition = eventData.position;

                        // Full click cycle: down → up → click
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            go, eventData, UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            go, eventData, UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                        bool handled = UnityEngine.EventSystems.ExecuteEvents.Execute(
                            go, eventData, UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);

                        // Fallback: call OnPointerClick directly on the VC instance.
                        // ExecuteEvents may fail if the VC's IPointerClickHandler
                        // isn't found via interface lookup on this GO.
                        if (!handled)
                            scenarioVc.OnPointerClick(eventData);

                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Advancing ScenarioPlayerPart (ExecuteEvents={handled})");
                        // Transition / stage-up scenes (e.g. "You completed all
                        // missions! Stage 3") accept the synthetic click
                        // (handled=True) but do not advance from it — the same
                        // limitation as 3D world colliders. Fall back to a real
                        // hardware click if the scene is unchanged shortly after.
                        MelonCoroutines.Start(ScenarioAdvanceFallback(preText));
                        return;
                    }
                }

                // For non-scenario screens, try TutorialArrow ipclick if one is
                // on the dialog stack (the arrow may be the advancement mechanism).
                if (AdvanceViaTutorialArrow())
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "Advancing via TutorialArrow ipclick (dialog stack had arrow)");
                    return;
                }

                // Final fallback before clicking the root: many text-mode
                // screens (ResultBasePage post-duel in particular) start with
                // their NEXT/OK button INACTIVE — SBH's initial scan finds
                // zero items and enters text mode; once the page animation
                // finishes the button activates but we don't re-scan. Look
                // for a Selectable named NEXT/OK in the children and click it
                // before falling back to the no-op root click. Confirmed
                // failure on the post-duel "Character Level" screen where
                // Enter did nothing and only Escape/GoBack worked.
                var advanceTarget = FindAdvanceButtonInChildren(_screenRoot);
                if (advanceTarget != null)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"Advancing via late-activated button: {advanceTarget.name}");

                    // Htjson buttons hang their handler on Button.onClick (the
                    // unityEvent), and ExecuteEvents.pointerClickHandler may
                    // not fire those listeners — that's the same trap we hit
                    // for Htjson ButtonSet activation in 2026-04-05. Always
                    // try Button.onClick.Invoke() first; fall back to the
                    // pointer-event sequence for native Selectables that don't
                    // have an onClick listener.
                    bool fired = false;
                    try
                    {
                        var btn = advanceTarget.GetComponent<UnityEngine.UI.Button>();
                        if (btn != null && btn.onClick != null)
                        {
                            btn.onClick.Invoke();
                            fired = true;
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                "Advance: fired Button.onClick.Invoke()");
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Advance onClick.Invoke error: {ex.Message}");
                    }

                    if (!fired)
                    {
                        var data = new UnityEngine.EventSystems.PointerEventData(
                            UnityEngine.EventSystems.EventSystem.current);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            advanceTarget, data,
                            UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            advanceTarget, data,
                            UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                        UnityEngine.EventSystems.ExecuteEvents.Execute(
                            advanceTarget, data,
                            UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                    }

                    // PollResultPage picks up the next result page
                    return;
                }

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    "Advancing screen (click)");
                ClickGameObject(_screenRoot);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Advance error: {ex.Message}");
            }
        }

        /// <summary>
        /// Searches the screen root's descendants for a "next" / "ok" advance
        /// button by GO name. Used by AdvanceScreen as a last resort when the
        /// screen entered text mode because its buttons were inactive at scan
        /// time, OR when the screen renders the advance control as a non-Text-
        /// labeled element that <see cref="FindResultButtons"/> can't pick up
        /// (the post-duel ResultBasePage in game v10.7.0 has no "Next"/"NEXT"
        /// Text component near the button; the button is just a GO named
        /// "NextButton0" on a Htjson page).
        /// Walks every Transform (not just Selectables) so we still find the
        /// button when it's wired up via Htjson onClick handlers rather than
        /// a Unity Selectable. Returns the first matching GameObject, or null.
        /// </summary>
        private static GameObject FindAdvanceButtonInChildren(GameObject root)
        {
            if (root == null) return null;
            try
            {
                // GetComponentsInChildren<Transform>(true) walks every GO in the
                // tree (including inactive ones). We *do* filter for active in
                // the hierarchy — clicking a deactivated GO is a no-op.
                var transforms = root.GetComponentsInChildren<Transform>(true);
                if (transforms == null) return null;
                foreach (var t in transforms)
                {
                    if (t == null || t.gameObject == null) continue;
                    if (!t.gameObject.activeInHierarchy) continue;

                    string n = t.gameObject.name;
                    if (string.IsNullOrEmpty(n)) continue;

                    string lower = n.ToLowerInvariant();
                    if (!(lower == "next" || lower == "ok"
                        || lower.StartsWith("nextbutton")
                        || lower.StartsWith("okbutton")
                        || lower.StartsWith("btnnext")
                        || lower.StartsWith("btnok")))
                        continue;

                    // For Selectables, also require interactable. For non-
                    // Selectable Htjson buttons we can't check interactable so
                    // we trust activeInHierarchy.
                    var sel = t.gameObject.GetComponent<Selectable>();
                    if (sel != null && !sel.interactable) continue;

                    return t.gameObject;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Routes a click through the TutorialArrowPart's ipclick handlers.
        /// The game requires scenario clicks to go through the arrow — direct
        /// OnPointerClick on ScenarioPlayViewController doesn't advance the text
        /// while the arrow is on the dialog stack.
        /// </summary>
        private bool AdvanceViaTutorialArrow()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;

                if (!GameStateTracker.TryFindArrowAcrossManagers(
                        namedManager,
                        out var arrowVc,
                        out _,
                        out string _))
                {
                    return false;
                }

                // Delegate to Main.InvokeArrowIpclickDirect — same direct
                // interface call (handler.OnPointerClick) that worked at
                // pre-alpha2 a5044b5 for the boot tutorial Shop/Gate steps.
                // The previous local implementation here used
                // ExecuteEvents.Execute on the handler GO, which is
                // unreliable in IL2CPP and silently misses the SVC handler.
                return Main.InvokeArrowIpclickDirect(arrowVc);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// If a synthetic scenario click did not advance the scene within a
        /// short window (still on the scenario with the same text), fires a
        /// real hardware mouse click at screen center. Transition / stage-up
        /// scenes accept the synthetic click (ExecuteEvents=True) but only
        /// advance on real input — the same limitation as 3D world colliders.
        /// Debounced so rapid Enter presses don't stack hardware clicks.
        /// </summary>
        private System.Collections.IEnumerator ScenarioAdvanceFallback(string preText)
        {
            if (Time.unscaledTime < _scenarioFallbackUntil)
                yield break;
            _scenarioFallbackUntil = Time.unscaledTime + 1.0f;

            yield return new WaitForSeconds(0.5f);

            GameObject root = null;
            try { root = GetActiveScreenRoot(); } catch { }
            if (root == null || !root.name.Contains("Scenario"))
                yield break;   // advanced away — synthetic click worked

            string nowText = null;
            try { nowText = ReadScenarioMessageText(root); } catch { }
            if (nowText != preText)
                yield break;   // text changed — the scene advanced

            var center = new Vector2(Screen.width / 2f, Screen.height / 2f);
            bool sent = false;
            try { sent = Main.ClickViaHardwareMouse(center, "scenario advance"); }
            catch { }
            MelonLogger.Msg(
                "[ScreenBtn] Scenario did not advance on synthetic click — " +
                $"hardware click sent={sent}");

            // Still nothing on screen after the real click: the script waits
            // for something a tap does not provide. Say so instead of leaving
            // the user with a silent "cutscene", and log the step it is at.
            if (!string.IsNullOrEmpty(nowText)) yield break;
            yield return new WaitForSeconds(2f);
            try
            {
                root = GetActiveScreenRoot();
                if (root == null || !root.name.Contains("Scenario")
                    || !string.IsNullOrEmpty(ReadScenarioMessageText(root)))
                    yield break;
            }
            catch { yield break; }
            string step = DescribeScenarioStep(root);
            MelonLogger.Msg($"[ScreenBtn] Scenario without text: {step}");
            // Silent scenes move through their script by themselves; only a
            // step that did not change since the last press is stuck.
            if (step == _lastSilentScenarioStep)
                ScreenReader.SayQueued(Loc.Get("scenario_no_reaction"));
            _lastSilentScenarioStep = step;
        }

        /// <summary>Where the scenario script currently is, for the log.</summary>
        private static string DescribeScenarioStep(GameObject root)
        {
            try
            {
                var vc = root.GetComponentInChildren<
                    Il2CppYgomGame.Scenario.ScenarioPlayViewController>(true);
                var script = vc?.sc;
                if (script == null) return $"no script, step={vc?.step}";

                var behavior = script.GetActiveScenarioBehavior();
                string parameters = "";
                var list = behavior?.GetParamList();
                for (int i = 0; list != null && i < list.Count; i++)
                    parameters += (i > 0 ? ", " : "") + (list[i]?.ToString() ?? "null");
                return $"script={script.work?.scenarioName}, player step={vc.step}, "
                    + $"command {script.activeIndex} of {script.list?.Count}, "
                    + $"{behavior?.GetIl2CppType()?.Name ?? "none"} step={behavior?.step} "
                    + $"({parameters})";
            }
            catch (Exception ex) { return $"unknown: {ex.Message}"; }
        }

        /// <summary>
        /// Simulates a pointer click on a GameObject via ExecuteEvents.
        /// </summary>
        private void ClickGameObject(GameObject target)
        {
            var eventData = new UnityEngine.EventSystems.PointerEventData(
                UnityEngine.EventSystems.EventSystem.current);
            UnityEngine.EventSystems.ExecuteEvents.Execute(
                target, eventData,
                UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
        }

        /// <summary>
        /// Triggers back navigation via HeaderViewController.OnBackButton().
        /// This is what the game's actual back button calls, so it handles
        /// TutorialArrow and other blockers correctly.
        /// Falls back to SendBack() on the content VC if no header is found.
        /// </summary>
        private void GoBack()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return;

                // PvP Arena sub-menu (Duel Room, ...): close just the sub-menu
                if (TryPvpSubmenuBack()) return;

                // Capture content VC name before attempting back navigation
                // so we can detect if OnBackButton actually navigated.
                string vcNameBefore = null;
                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (namedManager.TryGetValue("content", out contentMgr) && contentMgr != null)
                {
                    var contentVc = contentMgr.GetStackTopViewController();
                    if (contentVc?.gameObject != null)
                        vcNameBefore = contentVc.gameObject.name;
                }

                // Try HeaderViewController.OnBackButton() first — this is the game's
                // native back button handler and works even with TutorialArrow active.
                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (namedManager.TryGetValue("base", out mgr) && mgr != null)
                {
                    var topVc = mgr.GetStackTopViewController();
                    if (topVc != null)
                    {
                        var header = topVc.TryCast<Il2CppYgomGame.Menu.HeaderViewController>();
                        if (header != null)
                        {
                            // Some screens set lockOnBack to block the back button.
                            // Clear it so our accessibility back navigation always works.
                            bool wasLocked = header.lockOnBack;
                            if (wasLocked)
                            {
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    "GoBack: clearing lockOnBack");
                                header.lockOnBack = false;
                            }
                            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                "GoBack via HeaderViewController.OnBackButton()");
                            header.OnBackButton();

                            // Check if the content VC actually changed.
                            // Some screens (e.g. DeckSelect from pre-duel menu)
                            // don't respond to OnBackButton — try their own OnBack().
                            string vcNameAfter = null;
                            if (contentMgr != null)
                            {
                                var afterVc = contentMgr.GetStackTopViewController();
                                if (afterVc?.gameObject != null)
                                    vcNameAfter = afterVc.gameObject.name;
                            }

                            if (vcNameBefore != null && vcNameBefore == vcNameAfter)
                            {
                                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                                    $"OnBackButton did not navigate, trying content VC OnBack()");
                                if (TryCallVcOnBack())
                                {
                                    ScreenReader.Say(Loc.Get("screen_back"));
                                    return;
                                }
                            }

                            ScreenReader.Say(Loc.Get("screen_back"));
                            return;
                        }
                    }
                }

                // Fallback: content VC OnBack, then SendBack
                if (TryCallVcOnBack())
                {
                    ScreenReader.Say(Loc.Get("screen_back"));
                    return;
                }

                if (contentMgr != null)
                {
                    var topVc = contentMgr.GetStackTopViewController();
                    if (topVc != null)
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            "GoBack via content VC SendBack()");
                        topVc.SendBack();
                        ScreenReader.Say(Loc.Get("screen_back"));
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"GoBack error: {ex.Message}");
            }
        }

        /// <summary>
        /// Tries to pop the content VC when OnBackButton didn't navigate.
        /// First tries SendBack() on the content VC (base ViewController method),
        /// then tries popVC() on the derived type (e.g. DeckSelectViewController).
        /// </summary>
        private bool TryCallVcOnBack()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;

                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!namedManager.TryGetValue("content", out mgr) || mgr == null)
                    return false;

                var topVc = mgr.GetStackTopViewController();
                if (topVc?.gameObject == null) return false;

                // Try SendBack first — standard VC back navigation
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    "GoBack fallback: trying content VC SendBack()");
                topVc.SendBack();

                // Check if SendBack worked
                var afterVc = mgr.GetStackTopViewController();
                string afterName = afterVc?.gameObject?.name;
                if (afterName != topVc.gameObject.name)
                    return true;

                // SendBack didn't navigate — try popVC() on the derived type.
                // Resolve by the VC's ACTUAL runtime type first (the GO name
                // may not match the class: "CardCenterMainMenu" is class
                // CardCenterViewController), falling back to the name guess.
                string vcGoName = topVc.gameObject.name;
                string vcTypeName = null;
                try { vcTypeName = topVc.GetIl2CppType()?.Name; } catch { }
                var actualType = FindVcTypeByName(vcTypeName)
                    ?? FindVcType(vcGoName);
                if (actualType == null)
                {
                    MelonLogger.Msg(
                        $"[ScreenBtn] GoBack: no VC type for GO '{vcGoName}' " +
                        $"(runtime type '{vcTypeName}')");
                    return false;
                }

                var method = actualType.GetMethod("popVC",
                    BindingFlags.Public | BindingFlags.Instance,
                    null, Type.EmptyTypes, null);
                if (method == null) return false;

                var ctor = actualType.GetConstructor(new[] { typeof(IntPtr) });
                if (ctor == null) return false;

                var castVc = ctor.Invoke(new object[] { topVc.Pointer });
                method.Invoke(castVc, null);

                // Verify the pop actually navigated — tutorial gates can
                // re-block it, and we need to know from the log whether it took.
                var postVc = mgr.GetStackTopViewController();
                bool moved = postVc?.gameObject?.name != vcGoName;
                MelonLogger.Msg(
                    $"[ScreenBtn] GoBack fallback: {actualType.Name}.popVC() " +
                    $"on '{vcGoName}' moved={moved}");
                return moved;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"TryCallVcOnBack error: {ex.Message}");
                return false;
            }
        }

        #endregion

        #region TutorialArrow

        /// <summary>
        /// Checks if TutorialArrow is the top VC on the dialog stack.
        /// TutorialArrow overlays block navigation until dismissed.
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

                string name = topVc.gameObject.name;
                return name == "TutorialArrow" || name == "TutorialArrowPart";
            }
            catch { return false; }
        }

        /// <summary>
        /// Returns true if the current TutorialArrow (any manager) is a
        /// click-to-continue arrow — the only shape that is safe to dismiss
        /// with a generic click. Returns false when no arrow is found.
        /// </summary>
        private static bool IsArrowClickToContinue()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;
                if (!GameStateTracker.TryFindArrowAcrossManagers(
                        namedManager, out var arrowVc, out _, out _))
                    return false;
                return Main.ClassifyArrowShape(arrowVc)
                    == TutorialArrowShape.ClickToContinue;
            }
            catch { return false; }
        }

        /// <summary>
        /// Handles TutorialArrow overlay when activating a button.
        /// For click-to-continue arrows (no ipclick): dismisses and returns true.
        /// For pointing arrows: taps the arrow at the physicTarget's screen position
        /// so the arrow VC recognizes it as a click on its target. This is how the
        /// tutorial system expects interaction — it checks the click position against
        /// the target collider. Using screen center silently fails.
        /// After the arrow tap, also falls through to TryCallVcMethod (returns false)
        /// in case the tutorial system blocks navigation.
        /// </summary>
        private bool ActivateViaTutorialArrow(string label, GameObject itemGo)
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;

                // Walk every named manager — game versions / tutorial steps
                // sometimes push arrows into managers we didn't anticipate.
                if (!GameStateTracker.TryFindArrowAcrossManagers(
                        namedManager,
                        out var arrowVc,
                        out _,
                        out string mgrKey))
                {
                    return false;
                }

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"ActivateViaTutorialArrow: found arrow in {mgrKey} manager");

                var ipclick = arrowVc.ipclick;
                if (ipclick == null || ipclick.Length == 0)
                {
                    // No ipclick handlers — click-to-continue arrow, dismiss it
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "TutorialArrow has no ipclick, dismissing via OnPointerClick");
                    var dismissData = new UnityEngine.EventSystems.PointerEventData(
                        UnityEngine.EventSystems.EventSystem.current);
                    arrowVc.OnPointerClick(dismissData);
                    ScreenReader.Say(label);
                    return true;
                }

                // Classify the arrow shape — Shape C (3D world Collider) needs
                // the ipclick + hardware-mouse pair from game-api.md:543, not
                // the OnPointerClick path which silently fails for world
                // colliders. Shape A/B keep the existing OnPointerClick path.
                var shape = Main.ClassifyArrowShape(arrowVc);
                var physicTarget = arrowVc.physicTarget;

                // Shape B (UISelectablePointer): ipclick set, physicTarget null.
                // arrowVc.OnPointerClick at screen center is a no-op — the arrow's
                // position check finds no target.
                if (shape == TutorialArrowShape.UISelectablePointer)
                {
                    // If the item being activated IS the arrow's ipclick
                    // target (or a parent/child of it — dedup can keep a
                    // child like SeriesLogo under the ipclick'd SeriesButton),
                    // activate it exactly like F11: direct ipclick dispatch
                    // for the tutorial gate PLUS a hardware mouse click
                    // through the real input pipeline. Direct OnPointerClick
                    // alone silently no-ops for YgomButton ipclick handlers
                    // (v10.9.0 GX Series-unlock arrow, user log 2026-07-09).
                    var ipclickGo = Main.GetIpclickGO(arrowVc);
                    if (ipclickGo != null && itemGo != null
                        && (itemGo == ipclickGo
                            || itemGo.transform.IsChildOf(ipclickGo.transform)
                            || ipclickGo.transform.IsChildOf(itemGo.transform)))
                    {
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"UISelectablePointer: item {itemGo.name} matches " +
                            $"ipclick target {ipclickGo.name}, firing ipclick " +
                            $"+ hardware click");
                        Main.InvokeArrowIpclickDirect(arrowVc);
                        if (Main.TryGetUiScreenPos(ipclickGo, out Vector2 uiPos))
                            Main.ClickViaHardwareMouse(uiPos, "ScreenBtn-ArrowUI");
                        ScreenReader.Say(label);
                        // The hardware click is the real activation; skip the
                        // synthetic click strategies so they can't double-fire
                        // the button in the same frame.
                        return true;
                    }

                    // Unrelated item: let normal activation handle the button;
                    // announcing here AND in normal activation would produce a
                    // double-announcement on every key press.
                    return false;
                }

                if (shape == TutorialArrowShape.WorldColliderPointer)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"WorldColliderPointer: invoking ipclick + hardware mouse " +
                        $"for {physicTarget?.gameObject?.name ?? "?"}");

                    Main.InvokeArrowIpclickDirect(arrowVc);

                    if (physicTarget != null)
                    {
                        var cam = arrowVc.targetCamera;
                        if (cam == null) cam = Camera.main;
                        if (cam != null)
                        {
                            Vector3 worldScreen = cam.WorldToScreenPoint(
                                physicTarget.transform.position);
                            Main.ClickViaHardwareMouse(
                                new Vector2(worldScreen.x, worldScreen.y),
                                "ScreenBtn-Activate");
                        }
                    }

                    ScreenReader.Say(label);
                    // Return false so ActivateCurrentItem's later strategies
                    // ALSO run — most importantly TryCallVcMethod which calls
                    // On{Name}Button() (e.g. OnGateButton, OnShopButton).
                    // World buttons' YgomButton OnPointerClick only plays a
                    // sound; the actual navigation lives in the VC method
                    // (ScreenButtonHandler.cs:1696-1698). When the boot
                    // tutorial gates navigation, the VC method is silently
                    // blocked and our ipclick advances the tutorial. When
                    // the tutorial isn't gating (e.g. stage-mission arrows
                    // pointing at the Gate), ipclick alone only fires the
                    // sound and the VC method is what actually navigates.
                    // Firing both is universally safe.
                    return false;
                }

                // Shape A/B: existing OnPointerClick path. Pointing arrow:
                // click at the physicTarget's screen position. The arrow VC
                // checks if the click position overlaps with the target
                // collider — screen center doesn't hit it.
                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);

                if (physicTarget != null)
                {
                    // Use the arrow's own targetCamera — Camera.main is wrong
                    // for 3D world targets like Collider_Cardshop
                    var cam = arrowVc.targetCamera;
                    if (cam == null) cam = Camera.main;

                    if (cam != null)
                    {
                        Vector3 screenPos = cam.WorldToScreenPoint(
                            physicTarget.transform.position);
                        eventData.position = new Vector2(screenPos.x, screenPos.y);
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"Clicking TutorialArrow at physicTarget " +
                            $"({screenPos.x:F0}, {screenPos.y:F0}) via " +
                            $"{cam.name} for {physicTarget.gameObject?.name}");
                    }
                    else
                    {
                        eventData.position = new Vector2(
                            Screen.width / 2f, Screen.height / 2f);
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            "No camera for physicTarget, using screen center");
                    }
                }
                else
                {
                    eventData.position = new Vector2(Screen.width / 2f, Screen.height / 2f);
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "No physicTarget, using screen center");
                }

                // RegistPointerCurrentRaycast populates raycast data that
                // IsCollider needs — without it, OnPointerClick silently fails.
                try { arrowVc.RegistPointerCurrentRaycast(eventData); }
                catch (System.Exception ex)
                {
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        $"RegistPointerCurrentRaycast error: {ex.Message}");
                }

                arrowVc.OnPointerClick(eventData);
                ScreenReader.Say(label);

                // Return false so ActivateCurrentItem also tries TryCallVcMethod
                // as a backup in case the tutorial system blocks navigation.
                return false;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"ActivateViaTutorialArrow error: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Dismisses the TutorialArrow by calling OnPointerClick on the
        /// TutorialArrowViewController at the screen center.
        /// </summary>
        private static void DismissTutorialArrow()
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
                    // Fallback: generic pointer click
                    var fallbackData = new UnityEngine.EventSystems.PointerEventData(
                        UnityEngine.EventSystems.EventSystem.current);
                    UnityEngine.EventSystems.ExecuteEvents.Execute(
                        topVc.gameObject, fallbackData,
                        UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                    DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                        "TutorialArrow dismissed via fallback click");
                    return;
                }

                var eventData = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);
                eventData.position = new Vector2(
                    Screen.width / 2f, Screen.height / 2f);

                arrowVc.OnPointerClick(eventData);
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    "TutorialArrow dismissed via OnPointerClick");
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"DismissTutorialArrow error: {ex.Message}");
            }
        }

        #endregion

        #region Diagnostics

        /// <summary>
        /// Dumps diagnostic info when ScenarioPlayerPart appears with no readable content.
        /// Logs all text components, dialog manager state, and VC hierarchy to help
        /// figure out how to read and dismiss this screen.
        /// </summary>
        private void DumpScenarioState(GameObject root)
        {
            MelonLogger.Msg("[ScenarioDiag] === ScenarioPlayerPart diagnostic dump ===");
            MelonLogger.Msg($"[ScenarioDiag] Root GO: {root.name}, active: {root.activeInHierarchy}");

            // Dump all Text components (including inactive)
            try
            {
                var texts = root.GetComponentsInChildren<Text>(true);
                MelonLogger.Msg($"[ScenarioDiag] Unity Text components: {texts?.Length ?? 0}");
                if (texts != null)
                {
                    foreach (var t in texts)
                    {
                        if (t == null) continue;
                        string content = t.text ?? "(null)";
                        if (content.Length > 100) content = content.Substring(0, 100) + "...";
                        MelonLogger.Msg($"[ScenarioDiag]   Text: \"{content}\" active={t.gameObject?.activeInHierarchy} go={t.gameObject?.name}");
                    }
                }
            }
            catch (Exception ex) { MelonLogger.Msg($"[ScenarioDiag] Text scan error: {ex.Message}"); }

            // Dump all YgomTextAccessor components
            try
            {
                var ytas = root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(true);
                MelonLogger.Msg($"[ScenarioDiag] YgomTextAccessor components: {ytas?.Length ?? 0}");
                if (ytas != null)
                {
                    foreach (var yta in ytas)
                    {
                        if (yta == null) continue;
                        string content = yta.text ?? "(null)";
                        if (content.Length > 100) content = content.Substring(0, 100) + "...";
                        MelonLogger.Msg($"[ScenarioDiag]   YTA: \"{content}\" active={yta.gameObject?.activeInHierarchy} go={yta.gameObject?.name}");
                    }
                }
            }
            catch (Exception ex) { MelonLogger.Msg($"[ScenarioDiag] YTA scan error: {ex.Message}"); }

            // Dump child hierarchy (first 3 levels)
            try
            {
                MelonLogger.Msg("[ScenarioDiag] Child hierarchy:");
                DumpChildren(root.transform, 0, 3);
            }
            catch (Exception ex) { MelonLogger.Msg($"[ScenarioDiag] Hierarchy error: {ex.Message}"); }

            // Check dialog manager for TutorialArrow state
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager != null)
                {
                    Il2CppYgomSystem.UI.ViewControllerManager dialogMgr;
                    if (namedManager.TryGetValue("dialog", out dialogMgr) && dialogMgr != null)
                    {
                        var topVc = dialogMgr.GetStackTopViewController();
                        if (topVc?.gameObject != null)
                        {
                            MelonLogger.Msg($"[ScenarioDiag] Dialog top VC: {topVc.gameObject.name}");
                            var arrowVc = topVc.TryCast<Il2CppYgomGame.Menu.TutorialArrowViewController>();
                            if (arrowVc != null)
                            {
                                var ipclick = arrowVc.ipclick;
                                MelonLogger.Msg($"[ScenarioDiag] TutorialArrow ipclick: {ipclick?.Length ?? 0} handler(s)");
                                MelonLogger.Msg($"[ScenarioDiag] TutorialArrow physicTarget: {arrowVc.physicTarget?.name ?? "(null)"}");
                                MelonLogger.Msg($"[ScenarioDiag] TutorialArrow dispTarget: {arrowVc.dispTarget?.name ?? "(null)"}");
                            }
                        }
                        else
                        {
                            MelonLogger.Msg("[ScenarioDiag] Dialog top VC: (none)");
                        }
                    }
                }
            }
            catch (Exception ex) { MelonLogger.Msg($"[ScenarioDiag] Dialog check error: {ex.Message}"); }

            // Try to get ScenarioPlayViewController from the root
            try
            {
                var scenarioVc = root.GetComponent<Il2CppYgomGame.Scenario.ScenarioPlayViewController>();
                if (scenarioVc != null)
                {
                    MelonLogger.Msg($"[ScenarioDiag] ScenarioPlayVC found! messageText GO: {scenarioVc.messageText?.name ?? "(null)"}, active: {scenarioVc.messageText?.activeInHierarchy}");
                    MelonLogger.Msg($"[ScenarioDiag] npcMessage GO: {scenarioVc.npcMessage?.name ?? "(null)"}, active: {scenarioVc.npcMessage?.activeInHierarchy}");

                    // Try reading text from messageText GO
                    if (scenarioVc.messageText != null)
                    {
                        var msgText = scenarioVc.messageText.GetComponentInChildren<Text>(true);
                        if (msgText != null)
                            MelonLogger.Msg($"[ScenarioDiag] messageText.Text: \"{msgText.text}\"");
                        var msgYta = scenarioVc.messageText.GetComponentInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(true);
                        if (msgYta != null)
                            MelonLogger.Msg($"[ScenarioDiag] messageText.YTA: \"{msgYta.text}\"");
                    }
                }
                else
                {
                    MelonLogger.Msg("[ScenarioDiag] No ScenarioPlayVC on root — checking children");
                    var childVc = root.GetComponentInChildren<Il2CppYgomGame.Scenario.ScenarioPlayViewController>(true);
                    MelonLogger.Msg($"[ScenarioDiag] ScenarioPlayVC in children: {(childVc != null ? "found" : "not found")}");
                }
            }
            catch (Exception ex) { MelonLogger.Msg($"[ScenarioDiag] ScenarioVC error: {ex.Message}"); }
        }

        private void DumpChildren(Transform parent, int depth, int maxDepth)
        {
            if (depth >= maxDepth) return;
            string indent = new string(' ', depth * 2);
            for (int i = 0; i < parent.childCount; i++)
            {
                try
                {
                    var child = parent.GetChild(i);
                    if (child == null) continue;
                    var go = child.gameObject;
                    if (go == null) continue;
                    MelonLogger.Msg($"[ScenarioDiag] {indent}- {go.name} (active={go.activeSelf})");
                    DumpChildren(child, depth + 1, maxDepth);
                }
                catch { }
            }
        }

        #endregion
    }
}
