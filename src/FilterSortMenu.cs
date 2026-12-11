using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;
using Il2CppYgomGame.Deck;

namespace DuelLinksAccess
{
    /// <summary>
    /// Keyboard list for a card list's filter and sort bar (FilterAndSort):
    /// the quick filters (Favorites, Monsters, Spells, Traps, Extra Deck,
    /// Popular Cards), Detailed Filter, Text Search, sort method, sort order
    /// and Clear. Used by the deck editor, whose card keys own the screen.
    ///
    /// Quick filters are Toggles whose onValueChanged runs the game's own
    /// handler (MaskMonsterClicked, ...); the dialogs open through the
    /// FilterAndSort methods the bar's buttons call.
    /// </summary>
    public sealed class FilterSortMenu
    {
        private sealed class Entry
        {
            public Func<string> Label;
            public Action Activate;
            // True when activating opens a dialog (the menu closes).
            public bool OpensDialog;
        }

        private FilterAndSort _fs;
        private readonly List<Entry> _entries = new();
        private int _index;
        private float _changedAt = -1f;
        private Func<string> _changeSummary;

        /// <summary>True while the list is open.</summary>
        public bool IsOpen => _fs != null;

        /// <summary>
        /// Opens the list for <paramref name="fs"/>. <paramref name="changeSummary"/>
        /// is read after each filter change ("Collection, 12 cards").
        /// Returns false when the bar is missing.
        /// </summary>
        public bool Open(FilterAndSort fs, Func<string> changeSummary)
        {
            if (fs == null || !LabelExtractor.IsAlive(fs.gameObject)) return false;
            _fs = fs;
            _changeSummary = changeSummary;
            _index = 0;
            Build();
            if (_entries.Count == 0)
            {
                _fs = null;
                return false;
            }
            ScreenReader.Say(Loc.Get("filter_menu_open", Status()));
            AnnounceCurrent(queued: true);
            return true;
        }

        /// <summary>Closes the list.</summary>
        public void Close()
        {
            _fs = null;
            _entries.Clear();
            _changedAt = -1f;
        }

        /// <summary>
        /// The bar's summary line ("Sort: Date Obtained (Descending/Owned
        /// Cards), Filter: Off"), or null.
        /// </summary>
        public static string ReadStatus(FilterAndSort fs)
        {
            try
            {
                string info = LabelExtractor.StripRichText(fs?.menuInfo?.text);
                if (string.IsNullOrWhiteSpace(info)) return null;
                return System.Text.RegularExpressions.Regex.Replace(info.Trim(), @"\s*\r?\n\s*", ", ");
            }
            catch { return null; }
        }

        /// <summary>
        /// Handles this frame's keys. Returns false once the list closed
        /// (Escape, or an entry opened a dialog).
        /// </summary>
        public bool Update()
        {
            if (_fs == null) return false;
            if (!LabelExtractor.IsAlive(_fs.gameObject)) { Close(); return false; }

            if (_changedAt > 0f && Time.unscaledTime >= _changedAt)
            {
                _changedAt = -1f;
                string summary = _changeSummary?.Invoke();
                if (!string.IsNullOrEmpty(summary)) ScreenReader.SayQueued(summary);
            }

            // Not Escape: the game reads Escape itself as Back (the deck
            // editor then offers to leave).
            if (InputManager.TryConsumeKeyDown(KeyCode.Backspace)
                || InputManager.TryConsumeKeyDown(KeyCode.F))
            {
                Close();
                ScreenReader.Say(Loc.Get("filter_menu_closed"));
                return false;
            }
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow))
            {
                _index = (_index - 1 + _entries.Count) % _entries.Count;
                AnnounceCurrent();
            }
            else if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow))
            {
                _index = (_index + 1) % _entries.Count;
                AnnounceCurrent();
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                ScreenReader.Say(Status() ?? "");
            }
            else if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter)
                || InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                var entry = _entries[_index];
                try
                {
                    entry.Activate();
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"[FilterSort] Activate error: {ex.Message}");
                    ScreenReader.Say(Loc.Get("deck_operation_error"));
                    return true;
                }
                if (entry.OpensDialog)
                {
                    Close();
                    return false;
                }
                // The toggle's state flips this frame; read it back now, the
                // new card count once the list refiltered.
                AnnounceCurrent();
                _changedAt = Time.unscaledTime + 0.4f;
            }
            return true;
        }

        private string Status() => ReadStatus(_fs);

        private void AnnounceCurrent(bool queued = false)
        {
            if (_entries.Count == 0) return;
            _index = Mathf.Clamp(_index, 0, _entries.Count - 1);
            string label;
            try { label = _entries[_index].Label(); }
            catch { label = "?"; }
            string msg = Loc.Get("dialog_button_item", _index + 1, _entries.Count, label);
            if (queued) ScreenReader.SayQueued(msg); else ScreenReader.Say(msg);
        }

        private void Build()
        {
            _entries.Clear();
            var fs = _fs;

            AddToggle(fs.maskFav);
            AddToggle(fs.maskMon);
            AddToggle(fs.maskSpe);
            AddToggle(fs.maskTra);
            AddToggle(fs.maskExm);
            AddToggle(fs.maskPos);
            AddToggle(fs.maskShop);
            AddToggle(fs.maskCamp);
            AddToggle(fs.maskLeg);
            AddToggle(fs.popularButton);

            if (IsUsable(fs.filterButton))
                _entries.Add(new Entry
                {
                    Label = () => Loc.Get("filter_menu_detailed"),
                    Activate = () => fs.FilterSettingClicked(true),
                    OpensDialog = true
                });
            if (IsUsable(fs.searchButton))
                _entries.Add(new Entry
                {
                    Label = () => Loc.Get("filter_menu_search"),
                    Activate = () => fs.SearchSettingClicked(true),
                    OpensDialog = true
                });
            if (fs.sortButtonLabel != null && fs.sortButtonLabel.gameObject.activeInHierarchy)
                _entries.Add(new Entry
                {
                    Label = () => LabelExtractor.StripRichText(fs.sortButtonLabel.text)?.Trim(),
                    Activate = () => fs.SortClicked(),
                    OpensDialog = true
                });
            if (IsUsable(fs.orderButton))
                _entries.Add(new Entry
                {
                    Label = () => Loc.Get(fs.GetCurrentSortOrder().ToString().StartsWith("Asc")
                        ? "filter_menu_order_asc" : "filter_menu_order_desc"),
                    Activate = () => fs.orderButton.isOn = !fs.orderButton.isOn
                });
            if (fs.clearButton != null && fs.clearButton.gameObject.activeInHierarchy)
                _entries.Add(new Entry
                {
                    Label = () => Loc.Get(fs.clearButton.interactable
                        ? "filter_menu_clear" : "filter_menu_clear_none"),
                    Activate = () =>
                    {
                        if (fs.clearButton.interactable) fs.ClearClicked();
                    }
                });
        }

        private void AddToggle(Toggle toggle)
        {
            if (!IsUsable(toggle)) return;
            string name = ToggleName(toggle);
            if (string.IsNullOrEmpty(name)) return;
            _entries.Add(new Entry
            {
                Label = () => Loc.Get(toggle.isOn ? "filter_item_checked" : "filter_item_unchecked", name),
                Activate = () => toggle.isOn = !toggle.isOn
            });
        }

        /// <summary>
        /// A toggle in the bar that a sighted player can use. The bar may be
        /// collapsed (its buttons hidden), so visibility is not required.
        /// </summary>
        private static bool IsUsable(Toggle toggle)
        {
            if (toggle == null) return false;
            try
            {
                var go = toggle.gameObject;
                return go != null && go.activeSelf && toggle.interactable
                    && (go.transform.parent == null || go.transform.parent.gameObject.activeSelf);
            }
            catch { return false; }
        }

        private static string ToggleName(Toggle toggle)
        {
            foreach (var t in toggle.GetComponentsInChildren<Text>(true))
            {
                string v = LabelExtractor.StripRichText(t?.text)?.Trim();
                if (!string.IsNullOrEmpty(v))
                    return System.Text.RegularExpressions.Regex.Replace(v, @"\s*\r?\n\s*", " ");
            }
            return null;
        }
    }
}
