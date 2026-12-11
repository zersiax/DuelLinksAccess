using System;
using System.Collections.Generic;
using Il2CppYgomGame.DemoList;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// Duel Studio → Summoning Animation List (DemoListViewController). The
    /// card grid is a recycled CardView whose cells are pictures without
    /// buttons, so ScreenButtonHandler only finds the sort / filter controls.
    /// This handler walks the controller's own data instead: filteredList
    /// (card ids in the current filter and sort order), cardInfos (whether
    /// the animation can be played, and by which characters) and trunk
    /// (owned copies).
    /// Keys: Up/Down, PageUp/PageDown (10), Home/End, V = card details and
    /// characters, Enter = select the card (a replayed tap on its grid cell,
    /// CardClicked, which fills the detail side panel), Enter again = the
    /// footer action (View). Tab = sort and filter menu.
    /// </summary>
    public class DemoListHandler
    {
        private DemoListViewController _vc;
        private bool _wasActive;
        private int _focusIndex;
        private int _lastCount = -1;
        private float _waitUntil;
        private bool _announced;
        private bool _menuMode;
        private bool _detailOpen;
        private bool _playableLogged;
        private int _pendingIndex;
        private int _pendingMrk;
        private float _pendingUntil;
        private const float PendingOpenSeconds = 1.5f;
        private float _announceFooterAt;
        private int _selectedIndex = -1;
        private int _selectedMrk;
        private IntPtr _lastVcPtr;
        private int _lastFocus;
        private ScreenButtonHandler _sbh;
        private const float LoadWaitSeconds = 10f;

        /// <summary>True while this handler owns input on the animation list.</summary>
        public bool IsActive { get; private set; }

        /// <summary>
        /// Supplies ScreenButtonHandler so Tab and the card detail can hand
        /// it the screen. Wired once by Main.
        /// </summary>
        public void SetScreenButtonHandler(ScreenButtonHandler sbh) => _sbh = sbh;

        /// <summary>Called each frame from Main.UpdateHandlers().</summary>
        public void Update()
        {
            var vc = FindDemoList();
            if (vc == null)
            {
                if (_wasActive) Deactivate();
                return;
            }

            if (!_wasActive || vc.Pointer != _vc?.Pointer)
                Activate(vc);

            // Card detail (Play / How to View) belongs to ScreenButtonHandler.
            bool detail = IsDetailShown();
            if (detail != _detailOpen)
            {
                _detailOpen = detail;
                IsActive = !detail && !_menuMode;
                _sbh?.ForceRescan();
                if (!detail)
                {
                    SyncFocusToDetail();
                    AnnounceCurrent();
                }
            }
            if (_detailOpen) return;

            PollPendingOpen();
            if (_announceFooterAt > 0f && Time.unscaledTime >= _announceFooterAt)
            {
                _announceFooterAt = 0f;
                string action = FooterLabel(FindFooterButton());
                ScreenReader.Say(action != null
                    ? Loc.Get("demo_selected_action", action)
                    : Loc.Get("demo_selected"));
            }

            if (_menuMode)
            {
                if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
                    ExitMenuMode();
                return;
            }

            int count = CardCount();
            if (!_announced)
            {
                if (count == 0 && Time.unscaledTime < _waitUntil) return;
                _announced = true;
                _lastCount = count;
                ScreenReader.Say(Loc.Get("demo_list_intro", count));
                if (count > 0) AnnounceCurrent(queued: true);
                return;
            }

            // A filter, sort or Speed / Rush switch from the menu rebuilt the list.
            if (count != _lastCount)
            {
                _lastCount = count;
                _focusIndex = 0;
                _selectedIndex = -1;
                ScreenReader.Say(Loc.Get("demo_list_count", count));
                if (count > 0) AnnounceCurrent(queued: true);
            }

            ProcessInput(count);
        }

        private void Activate(DemoListViewController vc)
        {
            // Back from the animation (Demo) or another pushed screen: the
            // same controller instance returns; keep the user's place.
            bool resume = vc.Pointer == _lastVcPtr;
            _vc = vc;
            _wasActive = true;
            IsActive = true;
            _menuMode = false;
            _detailOpen = false;
            _lastCount = -1;
            _announced = false;
            if (resume)
            {
                _focusIndex = _lastFocus;
                _lastCount = CardCount();
                _announced = _lastCount > 0;
                if (_announced) AnnounceCurrent();
            }
            else
            {
                _focusIndex = 0;
                _selectedIndex = -1;
            }
            _waitUntil = Time.unscaledTime + LoadWaitSeconds;
            DebugLogger.Log(LogCategory.Handler, "DemoList", resume ? "Resumed" : "Activated");
        }

        private void Deactivate()
        {
            _pendingMrk = 0;
            _lastVcPtr = _vc?.Pointer ?? IntPtr.Zero;
            _lastFocus = _focusIndex;
            _vc = null;
            _wasActive = false;
            IsActive = false;
            _menuMode = false;
            _detailOpen = false;
            DebugLogger.Log(LogCategory.Handler, "DemoList", "Deactivated");
        }

        private void EnterMenuMode()
        {
            _menuMode = true;
            IsActive = false;
            _sbh?.ForceRescan();
            ScreenReader.Say(Loc.Get("demo_zone_menu"));
        }

        private void ExitMenuMode()
        {
            _menuMode = false;
            IsActive = true;
            _sbh?.ForceRescan();
            _lastCount = CardCount();
            _focusIndex = Mathf.Clamp(_focusIndex, 0, Math.Max(0, _lastCount - 1));
            _selectedIndex = -1; // a sort or filter may have reordered the list
            ScreenReader.Say(Loc.Get("demo_list_count", _lastCount));
            if (_lastCount > 0) AnnounceCurrent(queued: true);
        }

        private void ProcessInput(int count)
        {
            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                EnterMenuMode();
                return;
            }
            if (count == 0) return;

            int move = 0;
            if (InputManager.TryConsumeKeyDown(KeyCode.DownArrow)) move = 1;
            else if (InputManager.TryConsumeKeyDown(KeyCode.UpArrow)) move = -1;
            else if (InputManager.TryConsumeKeyDown(KeyCode.PageDown)) move = 10;
            else if (InputManager.TryConsumeKeyDown(KeyCode.PageUp)) move = -10;
            else if (InputManager.TryConsumeKeyDown(KeyCode.Home)) move = -count;
            else if (InputManager.TryConsumeKeyDown(KeyCode.End)) move = count;

            if (move != 0)
            {
                _focusIndex = Mathf.Clamp(_focusIndex + move, 0, count - 1);
                ScrollToIndex(_focusIndex);
                AnnounceCurrent();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.V))
            {
                AnnounceCurrent(verbose: true);
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                OpenDetail();
            }
        }

        /// <summary>
        /// Opens the game's card detail for the focused card by replaying a tap
        /// on its grid cell (CardClicked). detailStartOrChange alone throws a
        /// NullReferenceException inside the game, so the tap path is required.
        /// The grid is recycled: if the cell isn't built yet, scroll to its row
        /// and finish the tap on a later frame (PollPendingOpen).
        /// </summary>
        private void OpenDetail()
        {
            int mrk = CardIdAt(_focusIndex);
            if (mrk <= 0) return;

            // Already selected (PC layout: detail in the side panel, footer
            // shows View / How to View): Enter presses that footer button.
            if (IsSelected(_focusIndex, mrk))
            {
                PressFooter();
                return;
            }
            _pendingIndex = _focusIndex;
            _pendingMrk = mrk;
            _pendingUntil = Time.unscaledTime + PendingOpenSeconds;
            ScrollToIndex(_focusIndex);
            PollPendingOpen();
        }

        private void PollPendingOpen()
        {
            if (_pendingMrk <= 0) return;
            var cell = FindCell(_pendingIndex, _pendingMrk);
            if (cell == null)
            {
                if (Time.unscaledTime < _pendingUntil) return;
                DebugLogger.Log(LogCategory.Handler, "DemoList",
                    $"No grid cell for index={_pendingIndex} mrk={_pendingMrk} after scrolling");
                _pendingMrk = 0;
                ScreenReader.Say(Loc.Get("demo_open_failed"));
                return;
            }
            int mrk = _pendingMrk;
            _pendingMrk = 0;
            try
            {
                _vc.CardClicked(cell);
                DebugLogger.Log(LogCategory.Handler, "DemoList",
                    $"CardClicked index={_pendingIndex} mrk={mrk}");
                _selectedIndex = _pendingIndex;
                _selectedMrk = mrk;
                _announceFooterAt = Time.unscaledTime + 0.4f;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "DemoList",
                    $"CardClicked({mrk}) failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("demo_open_failed"));
            }
        }

        /// <summary>
        /// Scrolls the grid so the row holding index is built (and on screen
        /// for anyone watching). GridView_old positions are content pixels:
        /// row × unitHeight.
        /// </summary>
        private void ScrollToIndex(int index)
        {
            try
            {
                var view = _vc?.cardView;
                if (view == null) return;
                int cols = Math.Max(1, view.NUM_ITEM_COL);
                if (index >= view.firstIndex && index <= view.lastIndex) return;
                view.setPos((index / cols) * view.unitHeight);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "DemoList", $"ScrollToIndex failed: {ex.Message}");
            }
        }

        /// <summary>The built grid cell showing list position index, or null.</summary>
        private Il2CppYgomGame.Deck.CardBaseF FindCell(int index, int mrk)
        {
            try
            {
                var content = _vc?.cardView?.scrollContent;
                if (content == null) return null;
                for (int i = 0; i < content.childCount; i++)
                {
                    var go = content.GetChild(i)?.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    var cb = go.GetComponent<Il2CppYgomGame.Deck.CardBaseF>();
                    if (cb != null && cb.index == index && cb.Mrk == mrk) return cb;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// True when the card at index is the one this handler last selected
        /// (CardClicked). The game's currentDetailIndex / cardDetail.Mrk don't
        /// track the PC side panel, so selection is remembered here and reset
        /// whenever the list is rebuilt.
        /// </summary>
        private bool IsSelected(int index, int mrk)
            => _selectedIndex == index && _selectedMrk == mrk;

        /// <summary>
        /// The selected card's action lives in the shared footer of the
        /// Header view (CommonFooter): View for playable animations, otherwise
        /// the game's alternative. Returns the first active, interactable one.
        /// </summary>
        private static UnityEngine.UI.Button FindFooterButton()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                Il2CppYgomSystem.UI.ViewControllerManager baseMgr;
                if (!named.TryGetValue("base", out baseMgr) || baseMgr == null) return null;
                for (int i = baseMgr.GetStackCount() - 1; i >= 0; i--)
                {
                    var vc = baseMgr.GetStackViewController(i);
                    var footer = vc?.gameObject != null ? FindDeep(vc.gameObject.transform, "CommonFooter") : null;
                    if (footer == null || !footer.gameObject.activeInHierarchy) continue;
                    foreach (var b in footer.GetComponentsInChildren<UnityEngine.UI.Button>(false))
                        if (b.interactable && b.gameObject.name.StartsWith("FooterButton")) return b;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "DemoList", $"FindFooterButton failed: {ex.Message}");
            }
            return null;
        }

        private static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name) return t;
            for (int i = 0; i < t.childCount; i++)
            {
                var r = FindDeep(t.GetChild(i), name);
                if (r != null) return r;
            }
            return null;
        }

        private static string FooterLabel(UnityEngine.UI.Button b)
        {
            if (b == null) return null;
            try
            {
                foreach (var t in b.GetComponentsInChildren<UnityEngine.UI.Text>(false))
                    if (!string.IsNullOrWhiteSpace(t.text)) return LabelExtractor.StripRichText(t.text).Trim();
            }
            catch { }
            return null;
        }

        private void PressFooter()
        {
            var b = FindFooterButton();
            if (b == null)
            {
                ScreenReader.Say(Loc.Get("demo_no_action"));
                return;
            }
            DebugLogger.Log(LogCategory.Handler, "DemoList", $"Footer press: {FooterLabel(b)}");
            try { b.onClick.Invoke(); }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "DemoList", $"Footer press failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("demo_open_failed"));
            }
        }

        private bool IsDetailShown()
        {
            try { return _vc?.cardDetail != null && _vc.cardDetail.IsDisped; }
            catch { return false; }
        }

        /// <summary>
        /// The detail can page left / right through cards; after it closes,
        /// keep focus on the card the user ended up on.
        /// </summary>
        private void SyncFocusToDetail()
        {
            try
            {
                int idx = _vc.currentDetailIndex;
                if (idx >= 0 && idx < CardCount()) _focusIndex = idx;
            }
            catch { }
        }

        private void AnnounceCurrent(bool queued = false, bool verbose = false)
        {
            int count = CardCount();
            if (count == 0) return;
            _focusIndex = Mathf.Clamp(_focusIndex, 0, count - 1);
            int mrk = CardIdAt(_focusIndex);
            string text = Loc.Get("ticket_card_position", _focusIndex + 1, count, FormatCard(mrk, verbose));
            if (queued) ScreenReader.SayQueued(text); else ScreenReader.Say(text);
        }

        private string FormatCard(int mrk, bool verbose)
        {
            var parts = new List<string>
            {
                verbose ? CardFormatter.FormatCompact(mrk) : CardFormatter.GetName(mrk)
            };

            int owned = 0;
            try { owned = _vc.trunk?.GetNum(mrk) ?? 0; } catch { }
            parts.Add(Loc.Get("catalog_own_count", owned));

            var info = CardInfoFor(mrk);
            if (info != null)
            {
                bool playable = false;
                try { playable = info.IsPlayable; } catch { }
                if (!_playableLogged)
                {
                    _playableLogged = true;
                    DebugLogger.Log(LogCategory.Handler, "DemoList",
                        $"cardInfos[{mrk}] IsPlayable={playable} owned={owned}");
                }
                parts.Add(playable ? Loc.Get("demo_playable") : Loc.Get("demo_not_playable"));

                if (verbose)
                {
                    var charas = CharaNames(info);
                    if (charas.Count > 0) parts.Add(Loc.Get("demo_charas", string.Join(", ", charas)));
                }
            }
            return string.Join(", ", parts);
        }

        private DemoListViewController.CardInfo CardInfoFor(int mrk)
        {
            try
            {
                var infos = _vc?.cardInfos;
                if (infos == null || !infos.ContainsKey(mrk)) return null;
                return infos[mrk];
            }
            catch { return null; }
        }

        private static List<string> CharaNames(DemoListViewController.CardInfo info)
        {
            var names = new List<string>();
            try
            {
                var list = info.Charas;
                if (list == null) return names;
                for (int i = 0; i < list.Count; i++)
                {
                    string n = LabelExtractor.ResolveCharaName(list[i].CharaId);
                    if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n)) names.Add(n);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "DemoList", $"CharaNames failed: {ex.Message}");
            }
            return names;
        }

        private int CardCount()
        {
            try { return _vc?.filteredList?.Count ?? 0; }
            catch { return 0; }
        }

        private int CardIdAt(int index)
        {
            try
            {
                var ids = _vc?.filteredList;
                if (ids == null || index < 0 || index >= ids.Count) return 0;
                return ids[index];
            }
            catch { return 0; }
        }

        private static DemoListViewController FindDemoList()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (!named.TryGetValue("content", out contentMgr) || contentMgr == null) return null;
                var top = contentMgr.GetStackTopViewController();
                if (top == null || top.gameObject == null
                    || !top.gameObject.name.StartsWith("DemoList")) return null;
                return top.TryCast<DemoListViewController>();
            }
            catch { return null; }
        }
    }
}
