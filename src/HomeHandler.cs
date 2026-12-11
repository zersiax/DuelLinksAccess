using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;
using Il2CppYgomGame.Menu;
using Il2CppYgomGame.Single;
using Il2CppYgomGame.Utility;
using Il2CppYgomSystem.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Curated keyboard navigation for the Duel World / Home screen.
    /// Replaces the generic ScreenButtonHandler 40+ item Selectable scan with
    /// an explicit list of named destinations resolved by transform path and
    /// typed component queries, then filtered to active items only.
    ///
    /// Two view modes:
    ///   1. World map (SingleViewController) — area selector, map NPCs, footer
    ///      buttons, header buttons, missions.
    ///   2. Character panel (HomeViewController) — character selector,
    ///      exp-up prompt, deck, change-series.
    ///
    /// Controls while active:
    ///   Up / Down   — navigate items
    ///   Enter       — activate
    ///   Left / Right — change area (selector row) or character (chara panel)
    ///   Space       — rescan
    ///   Tab         — re-read current item
    ///   G           — gem / crystal balance
    ///   B           — toggle to "browse all" mode (hands the screen back to
    ///                 ScreenButtonHandler so the user can reach raw items not
    ///                 in the curated list). Press B again to return.
    /// </summary>
    public partial class HomeHandler
    {
        #region Types

        private sealed class HomeItem
        {
            public string Label;

            /// <summary>
            /// Optional label read at announce time, for items whose state
            /// changes while the list stays built (Standard Duelist gauge).
            /// </summary>
            public Func<string> LiveLabel;
            public Action Activate;
            public bool IsAreaSelector;
            public bool IsCharaSelector;

            /// <summary>
            /// Character, event or building on the map. The game destroys and
            /// recreates these while the map stays open, so Go can go stale.
            /// </summary>
            public bool IsMapObject;

            /// <summary>Whether the map object behind this item is gone.</summary>
            public bool IsStale => IsMapObject && Go == null;

            /// <summary>
            /// Underlying scene GameObject for this item (the Button GO, the
            /// MapObject GO, the panel GO). Used by ActivateCurrent to detect
            /// when a TutorialArrow's ipclick handler targets this item, so
            /// the arrow's tutorial-observed click channel fires alongside
            /// Button.onClick. Null for synthetic items (area / chara
            /// selectors) which never participate in tutorials.
            /// </summary>
            public GameObject Go;
        }

        #endregion

        #region Fields

        private readonly List<HomeItem> _items = new();
        private int _focusIndex;

        private string _lastVcName = "";
        private bool _seriesPanelOpening;
        // When to rebuild after map objects were destroyed, or <= 0
        private float _mapRefreshAt = -1f;

        // Map / character selector tracking
        private int _mapAreaIndex;
        private int _charaListIndex;
        private List<int> _unlockedCharas;

        // Delayed initial scan — SingleViewController content loads async
        private bool _scanDone;
        private float _scanDelay;

        // Cooldown between activations to avoid double-click on Enter spam
        private float _operationCooldown;
        private const float OperationCooldownTime = 0.35f;

        // Browse-all fallback mode: when true, HomeHandler steps aside and
        // ScreenButtonHandler takes over until the user toggles back or leaves
        // the Home screen.
        private bool _sbhFallback;
        private bool _wasActive;

        // Series-change (world switch) panel. The game moved this to the newer
        // SingleOverLap system: the live panel is Il2CppYgomGame.Single.OverLap
        // .SeriesChangePanel (object "SeriesChangePanel(Clone)"), NOT the old
        // Il2CppYgomGame.Single.SerieseChangePanel the mod used to look for —
        // which is why the switch stopped working (2026-08-13 log). The new
        // class exposes a static `panel` singleton and static Close(). It opens
        // and closes without a VC change, so its active state is polled and the
        // curated list rebuilt on flips.
        private bool _seriesPanelWasOpen;
        private float _seriesPanelPollAt;
        private bool _seriesPanelDumped;

        // Quiet rebuild after a Left/Right character change — the panel's
        // per-character widgets (deck, exp-up, style switcher) repopulate
        // async, so the curated list is rebuilt without re-announcing.
        private float _quietRebuildAt = -1f;

        // Area watch after an activation on the World map. The footer tabs
        // (Gate / PvP Arena / Shop / Duel Studio) only move the camera when
        // their area is not the current one, with no VC change — the list
        // must be rebuilt for the new area's objects.
        private float _areaWatchUntil = -1f;
        private MapArea _areaWatchFrom = MapArea.None;
        private const float AreaWatchSeconds = 2.5f;

        // Billboards (NPCs, event pins) spawn a few seconds after the
        // World map opens after login, so the first list can have none.
        // Retry quietly until they appear. _mapObjectCount is -1 when the
        // last build was not the World map list. Counts billboards only.
        private int _mapObjectCount = -1;
        private float _mapRetryAt = -1f;
        private int _mapRetries;
        private const int MapRetryMax = 8;

        // Unmapped billboards already logged this session, keyed per object
        // (GO name + no + res). Keying on type + npcID collapsed all four
        // street event objects (type=7, npcID=0) into one log line in the
        // 2026-07-17 mapping run.
        private readonly HashSet<string> _loggedUnmappedBillboards = new();

        #endregion

        #region Properties

        /// <summary>
        /// True while the curated home screen is the active input handler.
        /// False during browse-all fallback or when no items are built yet.
        /// Main.UpdateHandlers uses this to gate ScreenButtonHandler.
        /// </summary>
        public bool IsActive { get; private set; }

        // Deadline for the pending-activation window opened by StartScan.
        private float _pendingUntil;
        private const float PendingActivationSeconds = 2f;

        /// <summary>
        /// True for a short, bounded window after the curated scan starts and
        /// before it activates. Main.UpdateHandlers holds ScreenButtonHandler
        /// back during it, otherwise SBH's faster scan announces a raw
        /// "N items" list just before the curated "Home screen" list.
        /// </summary>
        public bool IsPendingActivation =>
            !IsActive && !_sbhFallback && !_scanDone
            && GameStateTracker.CurrentScreen == GameScreen.Home
            && Time.unscaledTime < _pendingUntil;

        #endregion

        #region Update

        /// <summary>Called every frame by Main.UpdateHandlers().</summary>
        public void Update()
        {
            if (_operationCooldown > 0f)
                _operationCooldown -= Time.deltaTime;

            if (GameStateTracker.CurrentScreen != GameScreen.Home)
            {
                if (_wasActive) Deactivate();
                return;
            }

            // Tutorial-arrow policy. In the character panel
            // (HomeViewController) the curated list now exposes every
            // documented arrow target (Cambiar estilo, alternate styles,
            // deck, change-series, mission, character selector), so the
            // user can just navigate to the target and press Enter — no
            // F11 or "complete tutorial" hotkey needed. On the World map
            // (SingleViewController) we still suspend, because tutorials
            // there can point at MapObjects or other GOs the curated list
            // does not cover, and ScreenButtonHandler's raw scan is the
            // safety net.
            if (IsTutorialArrowActive())
            {
                // The world-switch panel and the button that opens it are
                // curated too, so tutorials about them keep the list.
                bool inCharaPanel = FindActiveViewController<HomeViewController>() != null;
                if (!inCharaPanel && !IsSeriesPanelOpen() && !ArrowTargetsWorldSwitch())
                {
                    if (_wasActive || IsActive || _items.Count > 0)
                    {
                        IsActive = false;
                        _wasActive = false;
                        _items.Clear();
                        _scanDone = false;
                        _lastVcName = "";
                        _pendingUntil = 0f;
                        DebugLogger.Log(LogCategory.Handler, "Home",
                            "Tutorial arrow on World map — suspending curated mode");
                    }
                    return;
                }
                // Chara panel: fall through and keep curating.
            }

            // VC changed — rebuild list (e.g. transitioning between SingleVc
            // and HomeVc, or returning from a duel)
            string vcName = GameStateTracker.LastViewControllerName;
            if (vcName != _lastVcName)
            {
                _lastVcName = vcName;
                StartScan();
            }

            // The series-change panel opens and closes WITHOUT a VC change,
            // so poll its active state and rebuild the list on flips.
            if (Time.unscaledTime >= _seriesPanelPollAt)
            {
                _seriesPanelPollAt = Time.unscaledTime + 0.25f;
                bool open = IsSeriesPanelOpen();
                if (open != _seriesPanelWasOpen)
                {
                    _seriesPanelWasOpen = open;
                    DebugLogger.Log(LogCategory.Handler, "Home",
                        $"Series panel {(open ? "opened" : "closed")} — rebuilding");
                    StartScan();
                }
            }

            // Quiet rebuild after a character change: refresh per-character
            // items (deck, exp-up, style switcher) without re-announcing.
            if (_quietRebuildAt > 0f && Time.unscaledTime >= _quietRebuildAt)
            {
                _quietRebuildAt = -1f;
                int keepFocus = _focusIndex;
                if (IsActive && TryBuildItems())
                {
                    _focusIndex = Mathf.Clamp(keepFocus, 0, _items.Count - 1);
                    DebugLogger.Log(LogCategory.Handler, "Home",
                        $"Quiet rebuild after chara change: {_items.Count} items");
                }
            }

            if (_areaWatchUntil > 0f)
                CheckAreaWatch();

            if (_mapRetryAt > 0f && Time.unscaledTime >= _mapRetryAt)
                RetryMapObjects();

            RefreshStaleMapObjects();

            // Delayed scan — keep retrying until the view supplies content.
            if (!_scanDone)
            {
                _scanDelay -= Time.deltaTime;
                if (_scanDelay <= 0f)
                {
                    if (TryBuildItems())
                    {
                        _scanDone = true;
                        if (!_sbhFallback) Activate();
                    }
                    else
                    {
                        _scanDelay = 0.5f;
                    }
                }
                return;
            }

            // B toggles between curated and browse-all mode at any time.
            // Consume early so SBH never sees it while we're curating.
            if (InputManager.TryConsumeKeyDown(KeyCode.B))
            {
                ToggleSbhFallback();
                return;
            }

            if (_sbhFallback) return;

            if (!IsActive) return;

            ProcessInput();
        }

        #endregion

        #region Activation

        private void StartScan()
        {
            _items.Clear();
            _focusIndex = 0;
            _scanDone = false;
            _scanDelay = 0.6f;
            _pendingUntil = Time.unscaledTime + PendingActivationSeconds;
        }

        private void Activate()
        {
            IsActive = true;
            _wasActive = true;
            AnnounceList();
            DebugLogger.Log(LogCategory.Handler, "Home",
                $"Activated curated mode with {_items.Count} items");

            _mapRetries = 0;
            _mapRetryAt = _mapObjectCount == 0 ? Time.unscaledTime + 1f : -1f;
        }

        /// <summary>
        /// Rebuilds the World map list while it has no map objects yet,
        /// keeping focus on the same item, and says how many items the list
        /// has once they appear.
        /// </summary>
        private void RetryMapObjects()
        {
            _mapRetryAt = -1f;
            if (!IsActive || _items.Count == 0) return;

            if (!RebuildKeepingFocus(out _)) return;

            if (_mapObjectCount > 0)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"Map objects appeared after {_mapRetries + 1} retries: {_mapObjectCount}");
                ScreenReader.SayQueued(Loc.Get("home_map_loaded", _items.Count));
                return;
            }
            if (_mapObjectCount == 0 && ++_mapRetries < MapRetryMax)
                _mapRetryAt = Time.unscaledTime + 1f;
        }

        /// <summary>
        /// Rebuilds the list after the game replaced its map objects (it does
        /// so when duelists or events change, also behind a dialog). Waits a
        /// moment first, because the new ones load asynchronously.
        /// </summary>
        private void RefreshStaleMapObjects()
        {
            const float reloadTime = 1f;
            if (!IsActive || !_scanDone) return;
            if (_mapRefreshAt <= 0f)
            {
                if (_items.Exists(i => i.IsStale)) _mapRefreshAt = Time.unscaledTime + reloadTime;
                return;
            }
            if (Time.unscaledTime < _mapRefreshAt) return;

            _mapRefreshAt = -1f;
            if (!RebuildKeepingFocus(out bool focusKept))
            {
                StartScan();
                return;
            }
            DebugLogger.Log(LogCategory.Handler, "Home",
                $"Map objects were replaced: {_items.Count} items, focus kept={focusKept}");
            if (_mapObjectCount == 0)
            {
                _mapRetries = 0;
                _mapRetryAt = Time.unscaledTime + reloadTime;
            }
            // Enter would act on something else than what was last read
            if (!focusKept) ScreenReader.SayQueued(_items[_focusIndex].Label);
        }

        /// <summary>
        /// Rebuilds the list and stays on the item with the same label, or at
        /// the same place when it is gone. False when nothing was found.
        /// </summary>
        private bool RebuildKeepingFocus(out bool focusKept)
        {
            int oldIndex = _focusIndex;
            string oldLabel = oldIndex < _items.Count ? _items[oldIndex].Label : null;
            focusKept = false;
            if (!TryBuildItems()) return false;

            int index = _items.FindIndex(i => i.Label == oldLabel);
            focusKept = index >= 0;
            _focusIndex = focusKept ? index : Mathf.Clamp(oldIndex, 0, _items.Count - 1);
            return true;
        }

        private void Deactivate()
        {
            _mapRefreshAt = -1f;
            IsActive = false;
            _wasActive = false;
            _sbhFallback = false;
            _items.Clear();
            _lastVcName = "";
            _scanDone = false;
            _seriesPanelWasOpen = false;
            _seriesPanelDumped = false;
            _quietRebuildAt = -1f;
            _areaWatchUntil = -1f;
            _mapRetryAt = -1f;
            DebugLogger.Log(LogCategory.Handler, "Home", "Deactivated");
        }

        private void ToggleSbhFallback()
        {
            _sbhFallback = !_sbhFallback;
            if (_sbhFallback)
            {
                IsActive = false;
                ScreenReader.Say(Loc.Get("home_browse_all"));
                DebugLogger.Log(LogCategory.Handler, "Home", "Switched to browse-all (SBH fallback)");
            }
            else
            {
                ScreenReader.Say(Loc.Get("home_curated"));
                DebugLogger.Log(LogCategory.Handler, "Home", "Switched back to curated mode");
                StartScan();
            }
        }

        #endregion

        #region Input

        private void ProcessInput()
        {
            if (HandleEventsPaneKeys()) return;

            if (InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                ScreenReader.Say(Loc.Get("screen_rescan"));
                StartScan();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                AnnounceCurrentItem();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.G))
            {
                AnnounceGemBalance();
                return;
            }

            if (_items.Count == 0) return;

            var item = _items[_focusIndex];

            if (InputManager.TryConsumeKeyDown(KeyCode.UpArrow))
            {
                _focusIndex = (_focusIndex - 1 + _items.Count) % _items.Count;
                AnnounceCurrentItem();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.DownArrow))
            {
                _focusIndex = (_focusIndex + 1) % _items.Count;
                AnnounceCurrentItem();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.LeftArrow))
            {
                if (item.IsAreaSelector) TryMoveArea(-1);
                else if (item.IsCharaSelector) TryMoveChara(-1);
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.RightArrow))
            {
                if (item.IsAreaSelector) TryMoveArea(1);
                else if (item.IsCharaSelector) TryMoveChara(1);
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                if (_operationCooldown > 0f) return;
                ActivateCurrent(item);
                return;
            }
        }

        private void ActivateCurrent(HomeItem item)
        {
            if (item.IsAreaSelector)
            {
                ScreenReader.Say(Loc.Get("home_area_changed", GetAreaLabel()));
                return;
            }

            if (item.Activate == null) return;

            _operationCooldown = OperationCooldownTime;
            if (item.IsStale)
            {
                // Replaced since the list was built: act on its successor
                string label = item.Label;
                bool rebuilt = RebuildKeepingFocus(out bool found);
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"'{label}' was replaced by the game, found again={found}");
                if (!found || _items[_focusIndex].IsStale)
                {
                    ScreenReader.Say(Loc.Get("home_map_object_gone", label));
                    if (!rebuilt) StartScan();
                    return;
                }
                item = _items[_focusIndex];
            }
            ScreenReader.Say(item.Label);

            // Tutorial-arrow routing. If a TutorialArrow has its ipclick
            // handler registered on this item's GO (or any ancestor /
            // descendant), the tutorial system observes that specific
            // OnPointerClick channel — Button.onClick.Invoke alone does
            // NOT satisfy the tutorial condition (game-api.md:1010-1014).
            // Dispatching ipclick first + the normal click action after is
            // explicitly safe (game-api.md:815, "always firing both is
            // universally safe"). Empirically validated by the Yami-Yugi
            // style tutorial: onClick fires the style swap but the arrow
            // never advances unless ipclick also fires.
            TryFireArrowIpclickFor(item);

            StartAreaWatch();
            try { item.Activate(); }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"Activate failed for '{item.Label}': {ex.Message}");
            }
        }

        /// <summary>
        /// If an active TutorialArrow has an ipclick handler whose GO is
        /// the item's GO, an ancestor, or a descendant (generous match —
        /// some buttons attach the IPointerClickHandler to a child like a
        /// Frame / Icon GO), dispatch the arrow's ipclick. No-op when no
        /// arrow is up or no handler matches.
        /// </summary>
        private static void TryFireArrowIpclickFor(HomeItem item)
        {
            if (item?.Go == null) return;
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return;

                if (!GameStateTracker.TryFindArrowAcrossManagers(
                        namedManager, out var arrowVc, out _, out _))
                {
                    return;
                }

                var ipclick = arrowVc?.ipclick;
                if (ipclick == null || ipclick.Length == 0) return;

                bool matches = false;
                for (int i = 0; i < ipclick.Length; i++)
                {
                    var mb = ipclick[i]?.TryCast<MonoBehaviour>();
                    var handlerGo = mb?.gameObject;
                    if (handlerGo == null) continue;
                    if (IsSameOrRelated(handlerGo, item.Go))
                    {
                        matches = true;
                        break;
                    }
                }

                if (!matches) return;

                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"TutorialArrow targets '{item.Label}' " +
                    $"({item.Go.name}) — dispatching ipclick");
                Main.InvokeArrowIpclickDirect(arrowVc);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"TryFireArrowIpclickFor error: {ex.Message}");
            }
        }

        /// <summary>
        /// Label of the curated item a tutorial target belongs to, or null
        /// when the list is not active or has no such item.
        /// </summary>
        public string GetLabelForTarget(GameObject target)
        {
            if (!IsActive || target == null) return null;
            foreach (var item in _items)
                if (IsSameOrRelated(target, item.Go)) return item.Label;
            return null;
        }

        /// <summary>Whether the tutorial arrow points at the map's world-switch button.</summary>
        private static bool ArrowTargetsWorldSwitch()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                return namedManager != null
                    && GameStateTracker.TryFindArrowAcrossManagers(
                        namedManager, out var arrowVc, out _, out _)
                    && Main.GetIpclickGO(arrowVc)?.name == "SeriesButton";
            }
            catch { return false; }
        }

        /// <summary>
        /// Returns true if <paramref name="a"/> is the same GO as
        /// <paramref name="b"/>, an ancestor, or a descendant. Used to
        /// match a TutorialArrow's ipclick handler GO against a curated
        /// item's GO when the relationship may be slightly off (handler
        /// on a child Frame, or curated item on the wrapper).
        /// </summary>
        private static bool IsSameOrRelated(GameObject a, GameObject b)
        {
            if (a == null || b == null) return false;
            if (a == b) return true;

            // a is ancestor of b
            var t = b.transform.parent;
            while (t != null)
            {
                if (t.gameObject == a) return true;
                t = t.parent;
            }

            // b is ancestor of a
            t = a.transform.parent;
            while (t != null)
            {
                if (t.gameObject == b) return true;
                t = t.parent;
            }

            return false;
        }

        #endregion

        #region Item Building

        private bool TryBuildItems()
        {
            _items.Clear();
            _focusIndex = 0;
            _mapObjectCount = -1;

            // Character detail panel takes priority over world map when both exist
            var homeVc = FindActiveViewController<HomeViewController>();
            if (homeVc != null)
            {
                BuildHomeViewItems(homeVc);
                return _items.Count > 0;
            }

            var singleVc = FindActiveViewController<SingleViewController>();
            if (singleVc?.gameObject == null) return false;

            BuildSingleViewItems(singleVc);
            return _items.Count > 0;
        }

        // ── World map (SingleViewController) ─────────────────────────────────

        private void BuildSingleViewItems(SingleViewController view)
        {
            // The series-change panel is modal — while it's open, curate its
            // world options only (v10.9.0 user request: "it will improve once
            // that screen exposes its controls properly").
            if (IsSeriesPanelOpen())
            {
                BuildSeriesPanelItems();
                if (_items.Count > 0) return;
                // Panel yielded nothing usable — fall through to the map list.
            }

            // Events side pane opened from the Events button.
            if (_eventsPaneOpen)
            {
                BuildEventsPaneItems();
                if (_items.Count > 0) return;
                _eventsPaneOpen = false;
            }

            SyncMapAreaIndex();

            _items.Add(new HomeItem
            {
                Label = Loc.Get("home_area_selector", GetAreaLabel()),
                IsAreaSelector = true
            });

            AddMapObjectItems();

            // Footer destination buttons. Try the known path first, then a
            // typed-name fallback within the SingleVC subtree — survives layer
            // renames between game patches.
            bool gateOnMap = HasActiveMapObjectOfType<GateTouchObject>()
                || HasActiveMapObjectOfType<GateTouchObjectDSOD>();
            if (!gateOnMap)
                AddButton(view.gameObject,
                    "Layer4/SingleFooter/AreaButtons/Gate/YgomButton",
                    "Gate", Loc.Get("home_gate"));

            AddButton(view.gameObject,
                "Layer4/SingleFooter/AreaButtons/Colosseum/YgomButton",
                "Colosseum", Loc.Get("home_colosseum"));
            AddButton(view.gameObject,
                "Layer4/SingleFooter/AreaButtons/Shop/YgomButton",
                "Shop", Loc.Get("home_shop"));
            AddButton(view.gameObject,
                "Layer4/SingleFooter/AreaButtons/Labo/YgomButton",
                "Labo", Loc.Get("home_labo"));

            // Quick-duel shortcuts on the home sidebar (DuelShortcut0..3).
            // Two of them are typically duplicates of the other two (one
            // visible per side); NumberDuplicateLabels disambiguates if
            // labels collide. Uses the rendered text directly.
            AddButtonByName(view.gameObject, "DuelShortcut0", Loc.Get("home_duel_shortcut"));
            AddButtonByName(view.gameObject, "DuelShortcut1", Loc.Get("home_duel_shortcut"));
            AddButtonByName(view.gameObject, "DuelShortcut2", Loc.Get("home_duel_shortcut"));
            AddButtonByName(view.gameObject, "DuelShortcut3", Loc.Get("home_duel_shortcut"));

            // Area arrows go through TryMoveArea (same as Left/Right on the
            // area selector) so the area is announced and the list rebuilt
            // for the new area's characters — a bare click moved the camera
            // but left the old area's list in place.
            AddAreaArrowButton(view.ArrowLButton, Loc.Get("home_area_left"), -1);
            AddAreaArrowButton(view.ArrowRButton, Loc.Get("home_area_right"), 1);

            // Header buttons. Events button shows a badge count when active
            // events / notices are present.
            string eventsLabel = Loc.Get("home_events");
            string eventsBadge = ReadChildBadge(view.generalInfomationButton);
            if (!string.IsNullOrEmpty(eventsBadge))
                eventsLabel = $"{eventsLabel} ({eventsBadge})";
            int beforeEvents = _items.Count;
            AddButton(view.gameObject,
                "Layer4/SingleHeaderBG/GeneralInfomationButton/YgomButton",
                "GeneralInfomationButton", eventsLabel);
            // On PC the events list is the side pane, always shown; the
            // button opens it as its own list (HomeHandler.Events.cs).
            // The pane is pushed some time after the map list is first
            // built, so look for it on Enter, not here.
            if (_items.Count > beforeEvents)
            {
                var gameClick = _items[_items.Count - 1].Activate;
                _items[_items.Count - 1].Activate = () =>
                {
                    if (GetEventsPane() != null) OpenEventsPane();
                    else gameClick?.Invoke();
                };
            }
            AddButton(view.gameObject,
                "Layer4/SingleHeaderBG/HeaderButtons/PresentButton",
                "PresentButton", Loc.Get("home_gifts"));
            AddButton(view.gameObject,
                "Layer4/SingleHeaderBG/HeaderButtons/InfoButton",
                "InfoButton", Loc.Get("home_info"));
            AddButton(view.gameObject,
                "Layer4/SingleHeaderBG/HeaderButtons/UserInfoButton",
                "UserInfoButton", Loc.Get("home_user_info"));
            AddButton(view.gameObject,
                "Layer4/SingleHeaderBG/HeaderButtons/OptionButton",
                "OptionButton", Loc.Get("home_option"));
            // NeuronCode is the Standard Duelist gauge (lit icons = duelists
            // on the map); tapping it opens the Items dialog (Duel Orb,
            // Vagrant, Bonus Duelist, Master Gate Key).
            AddButton(view.gameObject,
                "Layer4/SingleHeaderBG/NeuronCode(Clone)",
                "NeuronCode", Loc.Get("home_neuron_code"));
            if (_items.Count > 0 && _items[_items.Count - 1].Go?.name == "NeuronCode(Clone)")
            {
                var gauge = _items[_items.Count - 1].Go.GetComponent<Il2CppYgomGame.Single.NeuronCode>();
                if (gauge != null) _items[_items.Count - 1].LiveLabel = () => DuelistGaugeLabel(gauge);
            }

            // Menu / shortcut / settings cluster — opens secondary panels.
            // ShortCut surfaces Card Trader EX, Replay, Card List, Card
            // Chronicle, Skill List, Ranking, current Event.
            AddButtonByName(view.gameObject, "ShortCutButton", Loc.Get("home_shortcut"));
            AddButtonByName(view.gameObject, "MenuSettingsButton", Loc.Get("home_menu_settings"));

            // Character button opens the HomeViewController character
            // detail panel (level, exp, chara list, change-series).
            AddButtonByName(view.gameObject, "CharacterButton",
                Loc.Get("home_character_button"),
                () => { try { view.OnCharacterButton(); } catch { } });

            // Footer right side — current character + deck shortcuts
            AddButton(view.gameObject,
                "Layer4/SingleFooter/MenuRoot/MenuRightBase/Mask/SelectChara",
                "SelectChara", Loc.Get("home_character", GetCurrentCharacterName()));
            AddButton(view.gameObject,
                "Layer4/SingleFooter/MenuRoot/MenuRightBase/SelectDeck",
                "SelectDeck", Loc.Get("home_deck_select"));
            AddButton(view.gameObject,
                "Layer4/SingleFooter/MenuRoot/MenuRightBase/EditDeck",
                "EditDeck", Loc.Get("home_deck_edit"));

            // Series / world switcher (DM / GX / 5Ds / Zexal / Arc-V / VRAINS /
            // SEVENS / GO RUSH). The old approach — a hardware click on the
            // SeriesLogo footer button — STOPPED opening the panel (2026-08-13
            // log: click sent at the "ステージ"/Stage button, panel never opens),
            // and because the click "succeeded" the game's own open method was
            // never reached as the fallback. Call OnOpenSeriesChangePanel()
            // directly instead, and dump what world-switch UI is actually
            // present so we can tell whether the panel or the newer SingleOverLap
            // overlay handles it now.
            AddButtonByName(view.gameObject, "SeriesLogo",
                Loc.Get("home_series"),
                () => OpenSeriesChangePanel(view));

            // Footer left — missions, with live stage label when available
            AddButton(view.gameObject,
                "Layer4/SingleFooter/MenuRoot/MenuLeftBase/Mission",
                "Mission", GetMissionLabel());

            NumberDuplicateLabels();
        }

        // ── Series-change (world switch) panel — OverLap.SeriesChangePanel ────

        /// <summary>
        /// Returns the live world-switch panel via the new OverLap system's
        /// static `panel` singleton, or null when it isn't shown. Replaces the
        /// old subtree search for the retired SerieseChangePanel type.
        /// </summary>
        private static Il2CppYgomGame.Single.OverLap.SeriesChangePanel GetSeriesPanel()
        {
            try
            {
                var p = Il2CppYgomGame.Single.OverLap.SeriesChangePanel.panel;
                if (p != null && p.gameObject != null && p.gameObject.activeInHierarchy)
                    return p;
            }
            catch { }
            return null;
        }

        private bool IsSeriesPanelOpen() => GetSeriesPanel() != null;

        /// <summary>
        /// Curates the open world-switch panel. The new OverLap panel builds a
        /// logo per series (CreateSeriesLogo) instead of exposing a child list,
        /// so we walk its subtree for the clickable series entries. A one-time
        /// hierarchy dump records the real layout so entry labels/targets can be
        /// tightened next pass. Cancel uses the panel's own static Close().
        /// </summary>
        private void BuildSeriesPanelItems()
        {
            var panel = GetSeriesPanel();
            if (panel == null) return;
            try
            {
                if (!_seriesPanelDumped)
                {
                    _seriesPanelDumped = true;
                    DumpSeriesPanelHierarchy(panel.gameObject);
                }

                // Each world is a named node (DM / DSOD / GX / 5DS / ZEXAL /
                // ARCV / VRAINS / SEVENS / GORUSH) with a single "LogoButton"
                // child that selects it, a "Select" child that is active on the
                // current world, and a Characters group whose per-character "BG"
                // buttons START A DUEL — so we surface ONLY the LogoButtons and
                // label each by its parent world node's name (2026-08-13 dump).
                var all = panel.gameObject.GetComponentsInChildren<Transform>(true);
                if (all != null)
                {
                    foreach (var t in all)
                    {
                        if (t == null) continue;
                        GameObject go = t.gameObject;
                        if (go == null || go.name != "LogoButton") continue;
                        if (!go.activeInHierarchy) continue;

                        var node = go.transform.parent != null
                            ? go.transform.parent.gameObject : go;
                        string raw = node.name;
                        string label = FriendlySeriesName(raw);
                        bool rush = IsRushSeriesName(raw);
                        bool current = SeriesNodeIsCurrent(node);
                        bool locked = !SeriesLogoInteractable(go);

                        if (rush) label += ", " + Loc.Get("home_series_rush");
                        if (current) label += ", " + Loc.Get("home_series_current");
                        if (locked) label += ", " + Loc.Get("home_series_locked");

                        DebugLogger.Log(LogCategory.Handler, "Home",
                            $"SeriesPanel option: node='{raw}' rush={rush} current={current} locked={locked}");

                        var target = go;
                        _items.Add(new HomeItem
                        {
                            Label = Loc.Get("home_series_option", label),
                            Go = target,
                            Activate = () => HardwareClickGo(target, "Home-SeriesPanel")
                        });
                    }
                }

                _items.Add(new HomeItem
                {
                    // No Go: the panel contains every world logo, so a tutorial
                    // arrow on one of them would match this item as well
                    Label = Loc.Get("home_series_cancel"),
                    Activate = () =>
                    {
                        try { Il2CppYgomGame.Single.OverLap.SeriesChangePanel.Close(); }
                        catch (Exception ex)
                        {
                            DebugLogger.Log(LogCategory.Handler, "Home",
                                $"SeriesChangePanel.Close() failed: {ex.Message}");
                        }
                    }
                });

                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"SeriesPanel curated: {_items.Count} item(s)");
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"BuildSeriesPanelItems error: {ex.Message}");
            }
        }

        /// <summary>Maps the world node's raw name to a spoken series name.</summary>
        internal static string FriendlySeriesName(string raw)
        {
            switch ((raw ?? "").ToUpperInvariant())
            {
                case "DM": return "Duel Monsters";
                case "GX": return "GX";
                case "5DS": return "5D's";
                case "ZEXAL": return "Zexal";
                case "ARCV": return "Arc-V";
                case "VRAINS": return "VRAINS";
                case "DSOD": return "Dark Side of Dimensions";
                case "SEVENS": return "Sevens";
                case "GORUSH":
                case "GORUSH!!":
                case "GO RUSH": return "Go Rush";
                default: return string.IsNullOrWhiteSpace(raw) ? "world" : raw;
            }
        }

        /// <summary>The Rush-Duel worlds (Sevens, Go Rush) live in the same panel
        /// but use Rush rules and a separate card pool.</summary>
        private static bool IsRushSeriesName(string raw)
        {
            string u = (raw ?? "").ToUpperInvariant();
            return u == "SEVENS" || u.StartsWith("GORUSH") || u.StartsWith("GO RUSH");
        }

        /// <summary>True when this world is the one currently active — its node
        /// carries a "Select" highlight child that is on.</summary>
        private static bool SeriesNodeIsCurrent(GameObject node)
        {
            try
            {
                if (node == null) return false;
                var sel = node.transform.Find("Select");
                return sel != null && sel.gameObject.activeInHierarchy;
            }
            catch { return false; }
        }

        /// <summary>Best-effort locked check: a progress-locked world's logo
        /// button is non-interactable. Assumes usable when it can't be read.</summary>
        private static bool SeriesLogoInteractable(GameObject logo)
        {
            try
            {
                var s = logo.GetComponent<UnityEngine.UI.Selectable>();
                if (s != null) return s.interactable;
            }
            catch { }
            return true;
        }

        private static void HardwareClickGo(GameObject go, string tag)
        {
            try
            {
                if (go != null && Main.TryGetUiScreenPos(go, out Vector2 pos))
                    Main.ClickViaHardwareMouse(pos, tag);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home", $"HardwareClickGo error: {ex.Message}");
            }
        }

        /// <summary>
        /// One-time diagnostic: logs the world-switch panel's subtree
        /// (names + component types + any text) so the real series-entry layout
        /// is visible and the navigation can be tightened.
        /// </summary>
        private static void DumpSeriesPanelHierarchy(GameObject root)
        {
            try
            {
                if (root == null) return;
                var all = root.GetComponentsInChildren<Transform>(true);
                if (all == null) return;
                int n = 0;
                foreach (var t in all)
                {
                    if (t == null) continue;
                    GameObject go = t.gameObject;
                    string comps = "";
                    try
                    {
                        var cs = go.GetComponents<Component>();
                        if (cs != null)
                            foreach (var c in cs)
                            {
                                if (c == null) continue;
                                try { comps += c.GetIl2CppType().Name + " "; } catch { }
                            }
                    }
                    catch { }
                    string text = "";
                    try
                    {
                        var tx = go.GetComponent<UnityEngine.UI.Text>();
                        if (tx != null) text = " text='" + tx.text + "'";
                    }
                    catch { }
                    DebugLogger.Log(LogCategory.Handler, "Home",
                        $"[seriespanel] {go.name} active={go.activeInHierarchy} [{comps.Trim()}]{text}");
                    if (++n >= 80) break;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home", $"[seriespanel] dump error: {ex.Message}");
            }
        }

        /// <summary>
        /// Opens the world-switch panel: through the game's own method, or
        /// with a real click while a tutorial arrow points at the button (the
        /// tutorial waits for the tap). EnsureSeriesPanelOpens checks the
        /// result; the scan curates the panel once it is there.
        /// </summary>
        private void OpenSeriesChangePanel(SingleViewController view)
        {
            // Already open (its static singleton is live) — don't call the open
            // method again; that stacks duplicate SeriesChangePanel(Clone)s
            // (2026-08-13 log). The poll will curate the open panel's worlds.
            if (GetSeriesPanel() != null)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    "OpenSeriesChangePanel: panel already open — not re-opening");
                return;
            }
            if (_seriesPanelOpening) return;
            MelonCoroutines.Start(EnsureSeriesPanelOpens(view, ArrowTargetsWorldSwitch()));
        }

        /// <summary>
        /// Tries to open the world-switch panel one way and, if it did not
        /// appear, the other way. The panel loads asynchronously, so the
        /// second try waits: two panels would stack otherwise.
        /// </summary>
        private System.Collections.IEnumerator EnsureSeriesPanelOpens(
            SingleViewController view, bool clickFirst)
        {
            const float panelTimeout = 2.5f;
            _seriesPanelOpening = true;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool click = clickFirst == (attempt == 0);
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"OpenSeriesChangePanel: attempt {attempt + 1}, click={click}");
                if (click)
                    HardwareClickByName(view.gameObject, "SeriesLogo", null);
                else
                    CallOpenSeriesPanel(view);

                float deadline = Time.unscaledTime + panelTimeout;
                while (Time.unscaledTime < deadline && GetSeriesPanel() == null)
                    yield return null;

                // Leaving the map also ends it: the tap led somewhere else
                if (GetSeriesPanel() != null || view == null || !view.gameObject.activeInHierarchy)
                {
                    _seriesPanelOpening = false;
                    yield break;
                }
            }
            _seriesPanelOpening = false;
            ScreenReader.Say(Loc.Get("home_series_failed"));
        }

        private static void CallOpenSeriesPanel(SingleViewController view)
        {
            try { view.OnOpenSeriesChangePanel(); }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"OnOpenSeriesChangePanel failed: {ex.Message}");
            }
        }

        private void AddMapObjectItems()
        {
            var area = GetCurrentMapArea();
            // Billboards (characters) — filter to current area so we don't
            // surface NPCs from other neighborhoods. These are the objects
            // that spawn late after login; their count drives the retry.
            int before = _items.Count;
            AddMapObjects<BillboardObject>(area);
            _mapObjectCount = _items.Count - before;
            // Permanent destinations (no area filter — only one of each)
            AddMapObjects<GateTouchObject>(null);
            AddMapObjects<GateTouchObjectDSOD>(null);
            AddMapObjects<ShopObject>(null);
            AddMapObjects<SchoolObject>(null);
            AddMapObjects<DuelCenterObject>(null);
            // Event-time / story interactables (only present when active in
            // the current world / area; activeInHierarchy filter handles the
            // off-state automatically). All extend MapObjectBase so they
            // share the same activation path (TapObject + ViewControllerManager).
            AddMapObjects<CardPortalObject>(null);
            AddMapObjects<AlleyGomibakoObject>(area);
            AddMapObjects<GomiBakoObjectDSOD>(area);

            // Event banners and chest panels — MonoBehaviour, not MapObjectBase.
            // Separate walker invokes the panel's own click method.
            AddPanels<EventPanel>(p => p.OnPanel(), "map_event_panel");
            AddPanels<DropTheTreasureChest>(p => p.OnIcon(), "map_treasure_chest");
        }

        /// <summary>
        /// Adds active MonoBehaviour-rooted panels with a custom click action.
        /// Used for event banners and similar overlays that don't extend
        /// MapObjectBase (so the typed map-object walker doesn't catch them).
        /// </summary>
        private void AddPanels<T>(Action<T> click, string fallbackLabelKey)
            where T : MonoBehaviour
        {
            T[] found;
            try { found = Resources.FindObjectsOfTypeAll<T>(); }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"FindObjectsOfTypeAll<{typeof(T).Name}> failed: {ex.Message}");
                return;
            }

            if (found == null) return;
            foreach (var panel in found)
            {
                if (panel?.gameObject == null) continue;
                if (!panel.gameObject.activeInHierarchy) continue;

                string gameLabel = LabelExtractor.GetLabel(panel.gameObject);
                bool junk = string.IsNullOrEmpty(gameLabel)
                    || gameLabel == "Button"
                    || gameLabel == LabelExtractor.CleanGoName(panel.gameObject.name)
                    || ContainsJapanese(gameLabel);
                string label = junk ? Loc.Get(fallbackLabelKey) : gameLabel;

                var captured = panel;
                _items.Add(new HomeItem
                {
                    Label = label,
                    Go = panel.gameObject,
                    Activate = () =>
                    {
                        try { click(captured); }
                        catch (Exception ex)
                        {
                            DebugLogger.Log(LogCategory.Handler, "Home",
                                $"Panel click failed type={typeof(T).Name}: {ex.Message}");
                        }
                    }
                });
            }
        }

        private void AddMapObjects<T>(MapArea? requiredArea) where T : MapObjectBase
        {
            T[] found;
            try { found = Resources.FindObjectsOfTypeAll<T>(); }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"FindObjectsOfTypeAll<{typeof(T).Name}> failed: {ex.Message}");
                return;
            }

            if (found == null) return;
            foreach (var mapObj in found)
            {
                if (mapObj?.gameObject == null) continue;
                if (!mapObj.gameObject.activeInHierarchy) continue;

                if (requiredArea.HasValue && mapObj.mapObjectData != null)
                {
                    var objArea = (MapArea)mapObj.mapObjectData.area;
                    if (objArea != requiredArea.Value) continue;
                }

                var label = GetMapObjectLabel(mapObj);

                // Skip billboards we couldn't resolve at all — these are
                // typically MapObjectRoot slots with no npcID and no
                // getSingleMapChara data (decorative or off-screen NPCs).
                // GetMapObjectLabel returns null in that case for billboards.
                if (label == null) continue;

                var captured = mapObj;
                _items.Add(new HomeItem
                {
                    Label = label,
                    Go = mapObj.gameObject,
                    IsMapObject = true,
                    Activate = () => ActivateMapObject(captured)
                });
            }
        }

        // ── Character panel (HomeViewController) ─────────────────────────────

        private void BuildHomeViewItems(HomeViewController view)
        {
            _unlockedCharas = new List<int>();
            _charaListIndex = 0;

            var statePanel = view.crntStatePanel;
            if (statePanel?.unlockedCharas != null)
            {
                foreach (var cid in statePanel.unlockedCharas)
                    _unlockedCharas.Add(cid);

                for (int i = 0; i < _unlockedCharas.Count; i++)
                {
                    if (_unlockedCharas[i] == view.crntChara)
                    {
                        _charaListIndex = i;
                        break;
                    }
                }
            }

            _items.Add(new HomeItem
            {
                Label = Loc.Get("home_chara_selector", GetCharacterDisplayName(view.crntChara)),
                IsCharaSelector = true
            });

            // Full chara list — opens the dialog with every unlocked character.
            // Distinct from the inline Left/Right cycler above: lets the user
            // jump directly to a chara instead of stepping through one by one.
            var charaListBtn = statePanel?.charaListBtn;
            if (charaListBtn?.gameObject?.activeInHierarchy == true)
            {
                _items.Add(new HomeItem
                {
                    Label = Loc.Get("home_chara_list"),
                    Go = charaListBtn.gameObject,
                    Activate = () =>
                    {
                        try { statePanel.OnCharaListClick(); }
                        catch (Exception ex)
                        {
                            DebugLogger.Log(LogCategory.Handler, "Home",
                                $"OnCharaListClick failed: {ex.Message}");
                        }
                    }
                });
            }

            // Level-up prompt — only present when the character has banked exp
            var expUp = statePanel?.expUpButton;
            if (expUp?.gameObject?.activeInHierarchy == true)
            {
                _items.Add(new HomeItem
                {
                    Label = Loc.Get("home_chara_exp_up", GetCharacterDisplayName(view.crntChara)),
                    Go = expUp.gameObject,
                    Activate = () =>
                    {
                        try { statePanel.OnClickExpUp(); }
                        catch (Exception ex)
                        {
                            DebugLogger.Log(LogCategory.Handler, "Home",
                                $"OnClickExpUp failed: {ex.Message}");
                        }
                    }
                });
            }

            // Deck panel
            var deckRoot = view.gameObject.transform.Find(
                "StatePanelBase/HomeDeckPanel(Clone)/DeckIconBg");
            if (deckRoot?.gameObject?.activeInHierarchy == true)
            {
                _items.Add(new HomeItem
                {
                    Label = Loc.Get("home_chara_deck", GetDeckDisplayName(view.crntChara)),
                    Go = deckRoot.gameObject,
                    Activate = () =>
                    {
                        try { view.OnDeck(); }
                        catch (Exception ex)
                        {
                            DebugLogger.Log(LogCategory.Handler, "Home",
                                $"OnDeck failed: {ex.Message}");
                        }
                    }
                });
            }

            // Change-series button
            var seriesRoot = view.gameObject.transform.Find("ChangeSeries");
            if (seriesRoot?.gameObject?.activeInHierarchy == true)
            {
                _items.Add(new HomeItem
                {
                    Label = Loc.Get("home_chara_change_series"),
                    Go = seriesRoot.gameObject,
                    Activate = () =>
                    {
                        try { view.OnChangeSeries(); }
                        catch (Exception ex)
                        {
                            DebugLogger.Log(LogCategory.Handler, "Home",
                                $"OnChangeSeries failed: {ex.Message}");
                        }
                    }
                });
            }

            // Per-character mission badge. Distinct from the World-map
            // "Missions" footer entry — this one is wired to the active
            // character's daily / weekly missions.
            AddButtonByName(view.gameObject, "mission",
                Loc.Get("home_chara_mission"));

            // Alternate-style switcher. "Cambiar estilo" (GO name "switch")
            // opens the style picker; the picker's children are bare digit
            // names ("1", "2", ...). ScreenButtonHandler filters digit-only
            // labels as badge noise, which would otherwise leave the
            // Yami-Yugi-style tutorial step (and any future alt-style step)
            // unreachable. Walk 1..9 generously — GetStyles returns any
            // subset and AddButtonByName's activeInHierarchy guard skips
            // missing entries.
            AddButtonByName(view.gameObject, "switch",
                Loc.Get("home_chara_change_style"));
            for (int i = 1; i <= 9; i++)
            {
                string num = i.ToString();
                AddButtonByName(view.gameObject, num,
                    Loc.Get("home_chara_style", num));
            }
        }

        // ── Button helpers ───────────────────────────────────────────────────

        /// <summary>
        /// Adds a button by transform path with a typed-name fallback. If the
        /// exact path is missing (game patch renamed a layer), walks the
        /// SingleVC subtree looking for a Button on a GO matching the
        /// fallback name. This keeps the curated list intact across small
        /// game updates that move things around.
        /// </summary>
        private void AddButton(GameObject root, string relativePath,
            string fallbackGoName, string fallbackLabel)
        {
            if (root == null) return;

            Button btn = ResolveButton(root, relativePath, fallbackGoName);
            if (btn == null || !btn.gameObject.activeInHierarchy) return;

            // Prefer the game's own localized label unless it returns junk
            // (cleaned GO name, generic "Button", or Japanese hardcoded text
            // — some headers are stored in JP regardless of game language).
            string gameLabel = LabelExtractor.GetLabel(btn.gameObject);
            bool junk = string.IsNullOrEmpty(gameLabel)
                || gameLabel == "Button"
                || gameLabel == LabelExtractor.CleanGoName(btn.gameObject.name)
                || ContainsJapanese(gameLabel);
            string label = junk ? fallbackLabel : gameLabel;

            var captured = btn;
            _items.Add(new HomeItem
            {
                Label = label,
                Go = btn.gameObject,
                Activate = () =>
                {
                    try { captured.onClick?.Invoke(); }
                    catch (Exception ex)
                    {
                        DebugLogger.Log(LogCategory.Handler, "Home",
                            $"onClick failed path={relativePath}: {ex.Message}");
                    }
                }
            });
        }

        /// <summary>
        /// Adds a button found purely by GO name within the active subtree.
        /// Useful when no stable transform path is documented (e.g. shortcut
        /// / menu / duel-shortcut buttons that hang off different parents
        /// depending on layout state). Optional customClick lets callers
        /// route activation through a typed VC method (preferred when the
        /// button's onClick listener doesn't fire the right side-effect in
        /// IL2CPP).
        /// </summary>
        private void AddButtonByName(GameObject root, string goName,
            string fallbackLabel, Action customClick = null)
        {
            if (root == null) return;
            var btn = ResolveButtonByName(root, goName);
            if (btn == null || !btn.gameObject.activeInHierarchy) return;

            string gameLabel = LabelExtractor.GetLabel(btn.gameObject);
            bool junk = string.IsNullOrEmpty(gameLabel)
                || gameLabel == "Button"
                || gameLabel == LabelExtractor.CleanGoName(btn.gameObject.name)
                || ContainsJapanese(gameLabel);
            string label = junk ? fallbackLabel : gameLabel;

            var captured = btn;
            var capturedClick = customClick;
            _items.Add(new HomeItem
            {
                Label = label,
                Go = btn.gameObject,
                Activate = () =>
                {
                    try
                    {
                        if (capturedClick != null) capturedClick();
                        else captured.onClick?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log(LogCategory.Handler, "Home",
                            $"AddButtonByName click failed goName={goName}: {ex.Message}");
                    }
                }
            });
        }

        /// <summary>
        /// Activates a button with a real hardware mouse click at its
        /// RectTransform center. For buttons whose VC method and onClick
        /// paths silently no-op (home-footer SeriesButton family), the
        /// hardware click is the only confirmed-working activation — it is
        /// exactly the sighted tap, so tutorial gates observe it too.
        /// Falls back to the given action when the click cannot be sent.
        /// </summary>
        private static void HardwareClickByName(GameObject root, string goName,
            Action fallback)
        {
            var btn = ResolveButtonByName(root, goName);
            var go = btn?.gameObject;
            if (go != null
                && Main.TryGetUiScreenPos(go, out Vector2 pos)
                && Main.ClickViaHardwareMouse(pos, "Home-" + goName))
            {
                return;
            }

            DebugLogger.Log(LogCategory.Handler, "Home",
                $"HardwareClickByName: click for '{goName}' not sent, using fallback");
            try { fallback?.Invoke(); } catch { }
        }

        private static Button ResolveButtonByName(GameObject root, string goName)
        {
            if (root == null || string.IsNullOrEmpty(goName)) return null;
            try
            {
                var buttons = root.GetComponentsInChildren<Button>(true);
                if (buttons == null) return null;
                foreach (var b in buttons)
                {
                    if (b?.gameObject == null) continue;
                    if (!b.gameObject.activeInHierarchy) continue;
                    if (b.gameObject.name == goName) return b;
                    var parent = b.gameObject.transform.parent;
                    if (parent != null && parent.name == goName) return b;
                }
            }
            catch { }
            return null;
        }

        private static Button ResolveButton(GameObject root, string relativePath, string fallbackGoName)
        {
            // 1. Exact transform path
            var t = root.transform.Find(relativePath);
            if (t != null)
            {
                var btn = t.GetComponent<Button>() ?? t.GetComponentInChildren<Button>(true);
                if (btn != null) return btn;
            }

            // 2. Typed fallback: any Button on a GO whose name matches fallbackGoName.
            // Walks the active subtree only so we don't pick up unrelated screens.
            if (string.IsNullOrEmpty(fallbackGoName)) return null;
            try
            {
                var buttons = root.GetComponentsInChildren<Button>(true);
                if (buttons == null) return null;
                foreach (var b in buttons)
                {
                    if (b == null) continue;
                    var go = b.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    if (go.name == fallbackGoName) return b;
                    // Also accept the immediate parent's name (some buttons
                    // live under a wrapper GO).
                    var parent = go.transform.parent;
                    if (parent != null && parent.name == fallbackGoName) return b;
                }
            }
            catch { }
            return null;
        }


        private void AddAreaArrowButton(YgomButton btn, string label, int direction)
        {
            if (btn?.gameObject == null || !btn.gameObject.activeInHierarchy) return;
            _items.Add(new HomeItem
            {
                Label = label,
                Go = btn.gameObject,
                Activate = () => TryMoveArea(direction)
            });
        }

        #endregion

        #region Area navigation

        private void TryMoveArea(int direction)
        {
            var view = FindActiveViewController<SingleViewController>();
            if (view == null) return;

            // Use the in-game arrow handlers (the same code path the sighted
            // user's UI arrows hit). Empirical: the previous
            // OnMoveArea(absoluteIndex) call left Shop unreachable — likely
            // because the button-index ⇄ MapArea mapping isn't a clean
            // 0..3 / Street..Shop in this world, so Clamp(0,3) +
            // OnMoveArea(3) didn't transition. OnArrowR / onArrowL handle
            // whatever cycle (and Shop inclusion) the game actually
            // implements, including any wrap-around at the ends.
            try
            {
                if (direction > 0) view.OnArrowR();
                else view.onArrowL();
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"Area arrow {(direction > 0 ? "R" : "L")} failed: " +
                    $"{ex.Message}");
                return;
            }

            // Announced and rebuilt here — the activation area watch must
            // not repeat it.
            _areaWatchUntil = -1f;

            // Re-sync from the game manager — currentArea() is the source
            // of truth once the arrow handler ran.
            SyncMapAreaIndex();
            string label = GetAreaLabel();
            if (_items.Count > 0)
                _items[0].Label = Loc.Get("home_area_selector", label);
            ScreenReader.Say(Loc.Get("home_area_changed", label));

            // Different NPCs for the new area — rebuild
            StartScan();
        }

        /// <summary>
        /// Remembers the current map area before an activation on the World
        /// map so CheckAreaWatch can tell when the click moved the camera.
        /// </summary>
        private void StartAreaWatch()
        {
            _areaWatchUntil = -1f;
            if (FindActiveViewController<SingleViewController>() == null) return;
            if (FindActiveViewController<HomeViewController>() != null) return;
            try
            {
                var mgr = Single3DManager.Instance;
                if (mgr == null) return;
                _areaWatchFrom = mgr.currentArea();
                _areaWatchUntil = Time.unscaledTime + AreaWatchSeconds;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"StartAreaWatch failed: {ex.Message}");
            }
        }

        private void CheckAreaWatch()
        {
            if (Time.unscaledTime > _areaWatchUntil)
            {
                _areaWatchUntil = -1f;
                return;
            }
            try
            {
                var mgr = Single3DManager.Instance;
                if (mgr == null || mgr.currentArea() == _areaWatchFrom) return;
            }
            catch { return; }

            _areaWatchUntil = -1f;
            SyncMapAreaIndex();
            string label = GetAreaLabel();
            DebugLogger.Log(LogCategory.Handler, "Home",
                $"Area changed by activation: {_areaWatchFrom} -> {label}, rebuilding");
            ScreenReader.Say(Loc.Get("home_area_changed", label));
            StartScan();
        }

        private void SyncMapAreaIndex()
        {
            try
            {
                var mgr = Single3DManager.Instance;
                if (mgr != null)
                    _mapAreaIndex = SingleUtil.getButtonIndexByMapArea(mgr.currentArea());
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"SyncMapAreaIndex failed: {ex.Message}");
            }
        }

        private MapArea GetCurrentMapArea()
        {
            try
            {
                var mgr = Single3DManager.Instance;
                if (mgr != null) return mgr.currentArea();
            }
            catch { }
            try { return SingleUtil.getMapAreaBybuttonIndex(_mapAreaIndex); }
            catch { return MapArea.Street; }
        }

        private string GetAreaLabel()
        {
            return GetCurrentMapArea() switch
            {
                MapArea.Street => Loc.Get("map_area_street"),
                MapArea.Alley  => Loc.Get("map_area_alley"),
                MapArea.Park   => Loc.Get("map_area_park"),
                MapArea.Shop   => Loc.Get("map_area_shop"),
                _              => Loc.Get("home_area_unknown", _mapAreaIndex)
            };
        }

        #endregion

        #region Character navigation

        private void TryMoveChara(int direction)
        {
            if (_unlockedCharas == null || _unlockedCharas.Count == 0) return;
            var view = FindActiveViewController<HomeViewController>();
            if (view == null) return;

            int next = Mathf.Clamp(_charaListIndex + direction, 0, _unlockedCharas.Count - 1);
            if (next == _charaListIndex) return;

            _charaListIndex = next;
            int cid = _unlockedCharas[_charaListIndex];
            try
            {
                // Alternate-style entries: OnChangeChara(styleCid) alone
                // silently reverts to the base outfit (v10.9.0 user report
                // 2026-07-10). Mirror the game's own flow: register the
                // outfit via CharaUtil.SetNowStyle first, then change to the
                // BASE character. Selecting a base entry of a character that
                // owns styles likewise resets the outfit to base, so the
                // plain entry always means "default outfit".
                int target = cid;
                try
                {
                    bool isStyle = CharaUtil.IsAnotherStyle(cid);
                    bool ownsStyles = false;
                    if (!isStyle)
                    {
                        try
                        {
                            ownsStyles =
                                (CharaUtil.GetAnotherStyle(cid)?.Count ?? 0) > 0;
                        }
                        catch { }
                    }

                    if (isStyle || ownsStyles)
                    {
                        CharaUtil.SetNowStyle(cid);
                        if (isStyle) target = CharaUtil.GetBaseStyle(cid, cid);
                        DebugLogger.Log(LogCategory.Handler, "Home",
                            $"Chara change: cid={cid} isStyle={isStyle} " +
                            $"ownsStyles={ownsStyles} target={target} " +
                            $"nowStyle={CharaUtil.GetNowStyle(target, -1)}");
                    }
                }
                catch (Exception ex)
                {
                    DebugLogger.Log(LogCategory.Handler, "Home",
                        $"Style resolution failed cid={cid}: {ex.Message}");
                }

                view.OnChangeChara(target, true);
                string name = GetCharacterDisplayName(cid);
                if (_items.Count > 0)
                    _items[0].Label = Loc.Get("home_chara_selector", name);
                ScreenReader.Say(name);

                // Per-character widgets (deck, exp-up, style switcher)
                // repopulate async — refresh the curated list quietly.
                _quietRebuildAt = Time.unscaledTime + 1.2f;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"OnChangeChara failed cid={cid}: {ex.Message}");
            }
        }

        #endregion

        #region Map object helpers

        private string GetMapObjectLabel(MapObjectBase mapObj)
        {
            if (mapObj is BillboardObject billboard)
            {
                string name = TryGetBillboardName(billboard);
                if (!string.IsNullOrWhiteSpace(name)) return name;

                // Decorative objects: the game's own MapObjectData.notTap
                // flag marks non-interactive billboards — filter on THAT,
                // not on missing type/name data. (2026-07-16 blanket filter
                // of nameless type=Other billboards removed real interactive
                // event objects — reverted 2026-07-17.)
                var t = billboard.mapObjectData?.type ?? MapObjectType.None;
                bool notTap = false;
                try { notTap = billboard.mapObjectData?.notTap == true; }
                catch { }
                if (notTap) return null;
                if (t == MapObjectType.None && billboard.npcID <= 0) return null;

                switch (t)
                {
                    case MapObjectType.NPCChallenge: return Loc.Get("map_npc_challenge");
                    case MapObjectType.NPCMob:       return Loc.Get("map_npc_standard");
                    case MapObjectType.NPCOrigin:    return Loc.Get("map_npc_legendary");
                    case MapObjectType.NPCTrainer:   return Loc.Get("map_npc_trainer");
                    case MapObjectType.BonusDuelist: return Loc.Get("map_npc_bonus");
                    case MapObjectType.FoundGift:    return Loc.Get("map_gift");
                    case MapObjectType.CardTrader:   return Loc.Get("map_card_trader");
                }

                // Unknown / event-specific type (PvP fights, seasonal event
                // billboards). Type Other with no NPC = event object, not a
                // character. These carry no text label anywhere — sighted
                // players recognize the banner ART — so the name has to come
                // from the object's own asset path / tap URL.
                string res = null, url = null;
                long viewId = -1, no = -1;
                try
                {
                    res = billboard.resourcePath;
                    var data = billboard.mapObjectData;
                    viewId = data?.viewID ?? -1;
                    no = data?.no ?? -1;
                    url = data?.getUrl()?.ToString();
                }
                catch { }

                string eventLabel = TryGetEventBillboardLabel(res, url);

                // Always-on data dump (throttled per object): res / url /
                // baseData identify the event so the next log can extend
                // TryGetEventBillboardLabel without debug mode.
                if (_loggedUnmappedBillboards.Add(
                        $"{billboard.gameObject?.name}|{no}|{res}"))
                {
                    MelonLoader.MelonLogger.Msg(
                        $"[Home] Unmapped billboard type={(int)t} npcID={billboard.npcID} " +
                        $"go={billboard.gameObject?.name} viewID={viewId} no={no} " +
                        $"label={eventLabel ?? "(generic)"} res={res} url={url} " +
                        $"baseData={DescribeBaseData(billboard)}");
                }

                if (eventLabel != null) return eventLabel;
                return Loc.Get(t == MapObjectType.Other && billboard.npcID <= 0
                    ? "map_event_object"
                    : "map_character");
            }

            return mapObj.GetType().Name switch
            {
                "GateTouchObject"      => Loc.Get("home_gate"),
                "GateTouchObjectDSOD"  => Loc.Get("home_gate"),
                "ShopObject"           => Loc.Get("map_card_trader"),
                "SchoolObject"         => Loc.Get("map_school"),
                "DuelCenterObject"     => Loc.Get("home_duel_center"),
                "CardPortalObject"     => Loc.Get("map_card_portal"),
                "AlleyGomibakoObject"  => Loc.Get("map_alley_gomibako"),
                "GomiBakoObjectDSOD"   => Loc.Get("map_alley_gomibako"),
                _                      => LabelExtractor.CleanGoName(mapObj.GetType().Name)
            };
        }

        private string TryGetBillboardName(BillboardObject billboard)
        {
            if (billboard == null) return null;

            // Primary: npcID resolved via CharaUtil
            if (billboard.npcID > 0)
            {
                string name = TryResolveCharacterName(billboard.npcID);
                if (!string.IsNullOrWhiteSpace(name)) return NormalizeName(name);
            }

            // Secondary: pull through Single3DManager.getSingleMapChara by
            // MapObjectRoot index — billboards with no npcID still have
            // server data keyed by their root index.
            try
            {
                var go = billboard.gameObject;
                if (go?.name != null
                    && go.name.StartsWith("MapObjectRoot", StringComparison.Ordinal))
                {
                    string suffix = go.name.Substring("MapObjectRoot".Length);
                    if (int.TryParse(suffix, out var idx))
                    {
                        var data = Single3DManager.Instance?.getSingleMapChara(idx);
                        if (data != null)
                        {
                            string title = SingleUtil.getNpcRewardTitle(data);
                            if (!string.IsNullOrWhiteSpace(title))
                                return NormalizeName(title);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"getSingleMapChara fallback failed: {ex.Message}");
            }

            // Tertiary: readable text on the billboard itself (event
            // billboards like PvP fights carry a nameplate but no npcID
            // and no getSingleMapChara entry).
            string childText = LabelExtractor.GetChildText(billboard.gameObject);
            if (!string.IsNullOrWhiteSpace(childText))
                return NormalizeName(childText);

            return null;
        }

        /// <summary>
        /// Resolves a friendly label for an event billboard from its own
        /// asset path and tap URL. Events rotate, so nothing is keyed to a
        /// billboard slot or position: known patterns first, then the game's
        /// generic Cp-prefixed campaign naming, else null (generic
        /// "Event object" fallback). Extend with patterns from the
        /// "[Home] Unmapped billboard" log lines.
        /// </summary>
        private static string TryGetEventBillboardLabel(string res, string url)
        {
            // Mark texture names identify the event family. Match only the
            // file segment — the parent folder ("RankIcon/...") is shared
            // across marks and would poison keyword checks.
            string resFile = null;
            if (!string.IsNullOrWhiteSpace(res))
            {
                int slash = res.LastIndexOf('/');
                resFile = slash >= 0 ? res.Substring(slash + 1) : res;
            }

            // Verified 2026-07-17: SingleCharaMark_Pvp0001 opened the
            // Ranked Duels quick-join dialog.
            if (resFile != null && resFile.IndexOf(
                    "Mark_Pvp", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.Get("map_event_ranked");

            // Verified 2026-07-17: SingleCharaMark_CharaDeck pushes
            // PvpMainMenu?select=… — the Character Deck Duel event menu.
            if (resFile != null && resFile.IndexOf(
                    "CharaDeck", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.Get("map_event_chara_deck");

            // The Alley replay stand: pin texture ".../Pin_set_05ex/replay".
            if (resFile != null && resFile.Equals(
                    "replay", StringComparison.OrdinalIgnoreCase))
                return Loc.Get("map_event_replays");

            string haystack = $"{resFile}\n{url}";
            if (string.IsNullOrWhiteSpace(haystack)) return null;

            // Single.bingo (badge mission_beginner) is the beginner Bingo
            // Missions board — a separate fixture from CpBingo campaigns,
            // so it must win over the generic Bingo keyword below.
            if (haystack.IndexOf("Single.bingo", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.Get("map_event_bingo_missions");

            if (haystack.IndexOf("Bingo", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.Get("map_event_bingo");
            if (haystack.IndexOf("Scramble", StringComparison.OrdinalIgnoreCase) >= 0)
                return Loc.Get("map_event_scramble");

            // Generic: campaign content is namespaced CpXxx in ClientWork
            // (Event.CpBingo) — turn the camel-case tail into "Xxx event".
            var cp = Regex.Match(haystack, @"Cp([A-Z][A-Za-z0-9]*)");
            if (cp.Success)
            {
                string name = Regex.Replace(
                    cp.Groups[1].Value, "(?<=[a-z0-9])(?=[A-Z])", " ");
                return Loc.Get("map_event_named", name);
            }

            return null;
        }

        /// <summary>
        /// Flattens a billboard's raw server config dictionary into
        /// "key=value" pairs for the mapping log. Values are truncated —
        /// this feeds label research, not gameplay.
        /// </summary>
        private static string DescribeBaseData(BillboardObject billboard)
        {
            try
            {
                var dict = billboard.mapObjectData?.baseData;
                if (dict == null) return "(null)";

                var parts = new List<string>();
                int total = 0;
                foreach (var entry in dict)
                {
                    string v;
                    try
                    {
                        var val = entry.Value;
                        if (val == null) v = "null";
                        else
                        {
                            // Boxed numerics all stringify to one garbage
                            // constant through interop ToString (2026-07-17
                            // dump) — unbox by declared type instead.
                            string it = null;
                            try { it = val.GetIl2CppType()?.Name; } catch { }
                            v = it switch
                            {
                                "Int64"  => val.Unbox<long>().ToString(),
                                "Int32"  => val.Unbox<int>().ToString(),
                                "Double" => val.Unbox<double>().ToString(),
                                _        => val.ToString() ?? "null"
                            };
                        }
                    }
                    catch { v = "?"; }
                    v = v.Replace('\n', ' ').Replace('\r', ' ');
                    if (v.Length > 120) v = v.Substring(0, 120) + "…";
                    parts.Add($"{entry.Key}={v}");
                    total += v.Length;
                    if (total > 900) { parts.Add("…"); break; }
                }
                return parts.Count == 0 ? "(empty)" : string.Join(", ", parts);
            }
            catch (Exception ex)
            {
                return $"(error: {ex.Message})";
            }
        }

        private static string TryResolveCharacterName(int cid)
        {
            if (cid <= 0) return null;
            foreach (var resolver in new Func<int, string>[]
            {
                CharaUtil.GetNameWithSeries,
                CharaUtil.GetNameAndSeries,
                CharaUtil.GetName
            })
            {
                try
                {
                    string v = resolver(cid);
                    if (!string.IsNullOrWhiteSpace(v)) return v;
                }
                catch { }
            }
            return null;
        }

        private static string NormalizeName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            string s = value.Trim();
            // Strip "LV: 5", "(0/3)", "Rewards for ..." prefixes used by
            // getNpcRewardTitle so the name lands as a clean character handle.
            s = Regex.Replace(s, @"\s*LV\s*:\s*\d+.*$", "", RegexOptions.IgnoreCase).Trim();
            s = Regex.Replace(s, @"\s*\(\d+/\d+\).*$", "").Trim();
            if (s.StartsWith("Rewards for ", StringComparison.OrdinalIgnoreCase))
                s = s.Substring("Rewards for ".Length).Trim();
            return string.IsNullOrWhiteSpace(s) ? null : s;
        }

        private static void ActivateMapObject(MapObjectBase mapObj)
        {
            try
            {
                var managers = Resources.FindObjectsOfTypeAll<
                    Il2CppYgomSystem.UI.ViewControllerManager>();
                if (managers != null)
                {
                    foreach (var mgr in managers)
                    {
                        if (mgr?.gameObject?.activeInHierarchy == true)
                        {
                            mapObj.TapObject(mgr);
                            return;
                        }
                    }
                }

                // Fallback — pointer click on the GO itself
                var pe = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);
                UnityEngine.EventSystems.ExecuteEvents.Execute(
                    mapObj.gameObject, pe,
                    UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"ActivateMapObject failed: {ex.Message}");
                ScreenReader.SayQueued(Loc.Get("home_map_object_failed"));
            }
        }

        private static bool HasActiveMapObjectOfType<T>() where T : MapObjectBase
        {
            try
            {
                var found = Resources.FindObjectsOfTypeAll<T>();
                if (found == null) return false;
                foreach (var obj in found)
                    if (obj?.gameObject?.activeInHierarchy == true) return true;
            }
            catch { }
            return false;
        }

        #endregion

        #region Character / deck label helpers

        private string GetCurrentCharacterName()
        {
            // Prefer the live HomeViewController field when the chara panel
            // is open — it's the freshest snapshot of the user's pick.
            try
            {
                var homeVc = FindActiveViewController<HomeViewController>();
                if (homeVc != null && homeVc.crntChara > 0)
                    return GetCharacterDisplayName(homeVc.crntChara);
            }
            catch { }

            // Fallback for the World map: HomeViewController is not loaded
            // there, so the previous code always landed in "Unknown
            // character". CharaUtil.currentCharaId is the static global the
            // game itself reads — updated whenever the user picks a chara,
            // valid in all screens.
            try
            {
                int cid = CharaUtil.currentCharaId;
                if (cid > 0) return GetCharacterDisplayName(cid);
            }
            catch { }

            return Loc.Get("home_character_unknown");
        }

        private static string GetCharacterDisplayName(int cid)
        {
            if (cid <= 0) return Loc.Get("home_character_unknown");
            string name = TryResolveCharacterName(cid);
            return string.IsNullOrWhiteSpace(name) ? $"CID {cid}" : name;
        }

        private static string GetDeckDisplayName(int cid)
        {
            if (cid <= 0) return Loc.Get("home_character_unknown");
            try
            {
                string name = CharaUtil.GetDeckName(cid);
                if (!string.IsNullOrWhiteSpace(name)) return name;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"GetDeckName failed cid={cid}: {ex.Message}");
            }
            return Loc.Get("home_character_unknown");
        }

        private static string GetMissionLabel()
        {
            try
            {
                var buttons = Resources.FindObjectsOfTypeAll<MissionButton>();
                if (buttons != null)
                {
                    foreach (var mb in buttons)
                    {
                        if (mb?.gameObject?.activeInHierarchy != true) continue;
                        string prefix = mb.StageText?.GetComponent<Text>()?.text?.Trim();
                        string num = mb.StageNumText?.text?.Trim();
                        if (!string.IsNullOrWhiteSpace(prefix)
                            && !string.IsNullOrWhiteSpace(num))
                            return Loc.Get("home_missions_stage", $"{prefix} {num}");
                    }
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"GetMissionLabel failed: {ex.Message}");
            }
            return Loc.Get("home_missions");
        }

        #endregion

        #region Announcements

        /// <summary>
        /// "Standard Duelists: 6 of 10" plus the gauge's own timer text and
        /// boost / Master Gate Key state, read live from NeuronCode.
        /// </summary>
        private static string DuelistGaugeLabel(Il2CppYgomGame.Single.NeuronCode gauge)
        {
            if (gauge == null || gauge.gameObject == null) return null;
            var parts = new List<string>
            {
                Loc.Get("home_duelist_gauge", gauge.nowMob, gauge.maxMob)
            };
            string t = gauge.text != null && gauge.text.gameObject.activeInHierarchy
                ? LabelExtractor.StripRichText(gauge.text.text)?.Trim() : null;
            if (!string.IsNullOrEmpty(t)) parts.Add(t);
            if (gauge.isBoost)
            {
                string b = gauge.boostText != null && gauge.boostText.gameObject.activeInHierarchy
                    ? LabelExtractor.StripRichText(gauge.boostText.text)?.Trim() : null;
                parts.Add(string.IsNullOrEmpty(b) ? Loc.Get("home_duelist_boost") : Loc.Get("home_duelist_boost_time", b));
            }
            if (gauge.isMasterKey) parts.Add(Loc.Get("home_master_key_active"));
            parts.Add(Loc.Get("home_duelist_items"));
            return string.Join(", ", parts);
        }

        private void AnnounceList()
        {
            if (_items.Count == 0) return;
            ScreenReader.Say(_eventsPaneOpen
                ? Loc.Get("home_events_pane", _items.Count)
                : Loc.Get("home_items", _items.Count));
            AnnounceCurrentItem();
        }

        private void AnnounceCurrentItem()
        {
            if (_items.Count == 0) return;
            var item = _items[_focusIndex];
            string label = item.Label;
            if (item.LiveLabel != null)
            {
                try { label = item.LiveLabel() ?? label; } catch { }
            }
            ScreenReader.Say(Loc.Get("home_item",
                _focusIndex + 1, _items.Count, label));
        }

        private static void AnnounceGemBalance()
        {
            try
            {
                var namedMgr = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedMgr == null) return;
                if (!namedMgr.TryGetValue("base", out var baseMgr) || baseMgr == null) return;
                var topVc = baseMgr.GetStackTopViewController();
                var header = topVc?.TryCast<HeaderViewController>();
                if (header == null) return;

                var parts = new List<string>();
                string gems = header.gemNumber?.text?.Trim();
                if (!string.IsNullOrEmpty(gems)) parts.Add($"{gems} {Loc.Get("shop_gems")}");
                string cr = header.crNumber?.text?.Trim();
                if (!string.IsNullOrEmpty(cr)) parts.Add($"{cr} {Loc.Get("shop_crystals")}");

                if (parts.Count > 0)
                    ScreenReader.Say(string.Join(", ", parts));
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"AnnounceGemBalance error: {ex.Message}");
            }
        }

        #endregion

        #region Misc helpers

        private static T FindActiveViewController<T>()
            where T : Il2CppYgomSystem.UI.ViewController
        {
            try
            {
                var all = Resources.FindObjectsOfTypeAll<T>();
                if (all == null) return null;
                foreach (var vc in all)
                    if (vc?.gameObject?.activeInHierarchy == true) return vc;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home",
                    $"FindActiveViewController<{typeof(T).Name}> failed: {ex.Message}");
            }
            return null;
        }

        private static string ReadChildBadge(GameObject go)
        {
            if (go == null) return null;
            try
            {
                var texts = go.GetComponentsInChildren<Text>(false);
                if (texts == null) return null;
                foreach (var t in texts)
                {
                    if (t == null || !t.gameObject.activeInHierarchy) continue;
                    string val = t.text?.Trim();
                    if (string.IsNullOrEmpty(val) || val.Length > 3) continue;
                    bool allDigits = true;
                    foreach (char c in val)
                        if (!char.IsDigit(c)) { allDigits = false; break; }
                    if (allDigits && int.Parse(val) > 0) return val;
                }
            }
            catch { }
            return null;
        }

        private void NumberDuplicateLabels()
        {
            var counts = new Dictionary<string, int>();
            foreach (var item in _items)
            {
                if (!counts.ContainsKey(item.Label)) counts[item.Label] = 0;
                counts[item.Label]++;
            }
            var seen = new Dictionary<string, int>();
            foreach (var item in _items)
            {
                if (counts[item.Label] <= 1) continue;
                if (!seen.ContainsKey(item.Label)) seen[item.Label] = 0;
                seen[item.Label]++;
                item.Label = $"{item.Label} {seen[item.Label]}";
            }
        }

        /// <summary>
        /// Returns true when a TutorialArrowViewController is on top of any
        /// named ViewControllerManager stack. While true HomeHandler stays
        /// silent so the tutorial-arrow scaffolding in Main + SBH owns input.
        /// </summary>
        private static bool IsTutorialArrowActive()
        {
            try
            {
                var namedManager = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedManager == null) return false;
                return GameStateTracker.TryFindArrowAcrossManagers(
                    namedManager, out _, out _, out _);
            }
            catch
            {
                return false;
            }
        }

        private static bool ContainsJapanese(string s)
            => LabelExtractor.ContainsJapanese(s);

        #endregion
    }
}
