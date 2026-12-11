using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Gate screen and PC side-pane card list support for the generic
    /// screen handler.
    ///
    /// Gate (GateViewController): the duelist name, previous / next arrows,
    /// world logo and style switcher are icon buttons; the level tabs
    /// (YgomTabButton) are not Selectables, so the generic scan misses them;
    /// the key cost ("Required Items", 40 / 527) is icon + numbers only.
    ///
    /// Side pane (subcontent NpcRewardViewController, "NpcReward_PC"): the
    /// card list beside the Gate (rewards for the selected level) and other
    /// screens. It lives on its own view-controller manager, which the
    /// generic scan never visits.
    /// </summary>
    public partial class ScreenButtonHandler
    {
        // Set when a Gate arrow / level tab was pressed: the next Gate scan
        // announces the new duelist and level.
        private bool _gateRefreshPending;

        /// <summary>
        /// Relabels the Gate's icon buttons, inserts the level tabs after the
        /// duelist entry, and appends the key cost to the Duel button.
        /// </summary>
        private void RefineGateItems(GameObject root)
        {
            try
            {
                var vc = GetTopVc("content")?.TryCast<Il2CppYgomGame.Single.GateViewController>();
                if (vc == null) return;

                string duelist = LabelExtractor.StripRichText(vc.nameText?.text)?.Trim();
                if (string.IsNullOrEmpty(duelist)) duelist = Loc.Get("gate_duelist_unknown");
                string cost = DescribeGateCost(vc);

                int charaIndex = -1;
                for (int i = _items.Count - 1; i >= 0; i--)
                {
                    var it = _items[i];
                    if (it.Go == null) continue;
                    switch (it.Go.name)
                    {
                        case "ArrowL":
                            // Child of the Back arrow, same action
                            _items.RemoveAt(i);
                            continue;
                        case "Back":
                            if (it.Go.transform.parent == root.transform)
                                it.Label = Loc.Get("gate_prev");
                            break;
                        case "Next":
                            if (it.Go.transform.parent == root.transform)
                                it.Label = Loc.Get("gate_next");
                            break;
                        case "CharaList(Clone)":
                            it.Label = Loc.Get("gate_chara_list", duelist);
                            charaIndex = i;
                            break;
                        case "CurrentSeriesLogo":
                            // Opens the world picker for this Gate
                            it.Label = Loc.Get("gate_world", HomeHandler.FriendlySeriesName(it.Label));
                            break;
                        case "switch":
                            it.Label = Loc.Get("home_chara_change_style");
                            break;
                        case "mission":
                            it.Label = Loc.Get("home_chara_mission");
                            break;
                        case "DuelButton":
                            if (!string.IsNullOrEmpty(cost))
                                it.Label = Loc.Get("gate_duel_cost", it.Label, cost);
                            break;
                    }
                }
                if (charaIndex < 0)
                    charaIndex = _items.FindIndex(it => it.Go != null && it.Go.name == "CharaList(Clone)");

                // Level tabs (Lvl: 10, Lvl: 20, ...) right after the duelist
                var tabs = new List<ScreenItem>();
                string selectedTab = null;
                var tabButtons = vc.tabWidget?.tabButton;
                if (tabButtons != null)
                {
                    foreach (var tab in tabButtons)
                    {
                        if (tab == null || !tab.gameObject.activeInHierarchy) continue;
                        string label = FirstActiveText(tab.gameObject);
                        if (string.IsNullOrEmpty(label)) continue; // hidden level slot
                        bool selected = tab.isSelected;
                        if (selected) selectedTab = label;
                        tabs.Add(new ScreenItem
                        {
                            Go = tab.gameObject,
                            Label = selected ? Loc.Get("screen_tab_selected", label) : Loc.Get("screen_tab", label),
                            Type = ItemType.Button,
                            Tab = tab
                        });
                    }
                }
                _items.InsertRange(Math.Min(charaIndex + 1, _items.Count), tabs);

                if (_gateRefreshPending)
                {
                    _gateRefreshPending = false;
                    ScreenReader.SayQueued(selectedTab != null
                        ? Loc.Get("gate_summary", duelist, selectedTab)
                        : duelist);
                }

                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"[Gate] duelist='{duelist}' tabs={tabs.Count} selected='{selectedTab}' cost='{cost}'");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Gate refine error: {ex.Message}");
            }
        }

        /// <summary>
        /// "40 Gate Key, you have 527; 14 Golden Gate Key, you have 47" from
        /// the Required Items row (textA = needed, textB = "/owned"; the
        /// reward multiplier picker shows the same 40 / 14 for x 1).
        /// </summary>
        private static string DescribeGateCost(Il2CppYgomGame.Single.GateViewController vc)
        {
            var root = vc.ItemRoot;
            if (root == null || !root.activeInHierarchy) return null;
            var parts = new List<string>();
            for (int i = 0; i < root.transform.childCount; i++)
            {
                var item = root.transform.GetChild(i);
                if (!item.gameObject.activeInHierarchy) continue;
                var a = item.Find("textA")?.GetComponent<Text>();
                var b = item.Find("textB")?.GetComponent<Text>();
                string need = LabelExtractor.StripRichText(a?.text)?.Trim();
                if (string.IsNullOrEmpty(need))
                {
                    // Event text and other plain lines in the row
                    string other = FirstActiveText(item.gameObject);
                    if (!string.IsNullOrEmpty(other)) parts.Add(other);
                    continue;
                }
                string have = LabelExtractor.StripRichText(b?.text)?.Trim().TrimStart('/').Trim();
                string name = LabelExtractor.ItemNameFromSprite(
                    item.Find("Image")?.GetComponent<Image>()?.sprite?.name) ?? Loc.Get("gate_item_unknown");
                string part = string.IsNullOrEmpty(have)
                    ? $"{need} {name}"
                    : Loc.Get("gate_cost_item", name, need, have);
                if (int.TryParse(need, out int n) && int.TryParse(have, out int h) && h < n)
                    part = Loc.Get("gate_cost_short", part);
                parts.Add(part);
            }
            if (vc.InDuelWorldText != null && vc.InDuelWorldText.activeInHierarchy)
            {
                string t = FirstActiveText(vc.InDuelWorldText);
                if (!string.IsNullOrEmpty(t)) parts.Add(t);
            }
            return parts.Count > 0 ? string.Join("; ", parts) : null;
        }

        /// <summary>
        /// Appends the PC side pane's card list (NpcRewardViewController on
        /// the "subcontent" manager): a heading with title and count, then one
        /// item per card with rarity and owned count.
        /// </summary>
        private void AddRewardPaneItems()
        {
            try
            {
                var vc = GetTopVc("subcontent")?.TryCast<Il2CppYgomGame.CardList.NpcRewardViewController>();
                if (vc == null || vc.gameObject == null || !vc.gameObject.activeInHierarchy) return;

                var cells = vc.gameObject.GetComponentsInChildren<Il2CppYgomGame.CardList.ShopContentItem>(false);
                if (cells == null || cells.Length == 0) return;

                var cards = new List<ScreenItem>();
                foreach (var cell in cells)
                {
                    if (cell == null) continue;
                    int mrk = cell.Mrk;
                    if (mrk <= 0) continue;
                    string name = LabelExtractor.StripRichText(CardFormatter.GetName(mrk))?.Trim();
                    string rarity = RarityFromIcon(cell.rarityIcon);
                    int owned = -1;
                    try { if (vc.trunk != null) owned = vc.trunk.GetNum(mrk); } catch { }
                    if (owned < 0) owned = cell.possessNum;
                    var parts = new List<string> { name };
                    if (rarity != null) parts.Add(rarity);
                    parts.Add(owned > 0 ? Loc.Get("pane_card_owned", owned) : Loc.Get("pane_card_not_owned"));
                    cards.Add(new ScreenItem
                    {
                        Go = cell.gameObject,
                        Label = string.Join(", ", parts),
                        Type = ItemType.Button,
                        CardMrk = mrk
                    });
                    if (cards.Count == 1)
                        DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                            $"[Pane] first card mrk={mrk} trunk={owned} possessNum={cell.possessNum} " +
                            $"rarity={cell.rarityIcon?.sprite?.name}");
                }
                if (cards.Count == 0) return;

                string title = LabelExtractor.StripRichText(vc.title)?.Trim();
                if (string.IsNullOrEmpty(title)) title = Loc.Get("pane_cards_title");
                _items.Add(new ScreenItem
                {
                    Go = vc.gameObject,
                    Label = Loc.Get("pane_cards_heading", title, cards.Count),
                    Type = ItemType.Button,
                    CardMrk = -1
                });
                _items.AddRange(cards);

                int listCount = -1;
                try { listCount = vc.cardList?.Count ?? -1; } catch { }
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                    $"[Pane] '{title}': {cards.Count} card cells, cardList={listCount}");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Side pane scan error: {ex.Message}");
            }
        }

        /// <summary>
        /// Enter on a side-pane card reads its details; Enter on a level tab
        /// selects it; Gate arrows schedule a refresh. Returns true when the
        /// item was fully handled here.
        /// </summary>
        private bool TryActivateSidePaneItem(ScreenItem item)
        {
            // Read-only text rows (profile statistics): read again
            if (item.Type == ItemType.Text)
            {
                ScreenReader.Say(item.Label);
                return true;
            }

            if (item.CardMrk != 0)
            {
                if (item.CardMrk > 0) ScreenReader.Say(CardFormatter.FormatVerbose(item.CardMrk));
                else ScreenReader.Say(item.Label);
                return true;
            }

            if (item.Tab != null)
            {
                try
                {
                    item.Tab.OnPointerClick(new PointerEventData(EventSystem.current));
                    _gateRefreshPending = _screenRoot != null && _screenRoot.name == "Gate";
                    _refocusGo = item.Go;
                    _tabRescanDelay = 1.0f;
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"[ScreenBtn] Tab click failed: {ex.Message}");
                    ScreenReader.Say(Loc.Get("screen_click_error"));
                }
                return true;
            }

            // Gate arrows and the style switch change the duelist in place
            // (no screen change): rescan so name, levels, cost and rewards follow.
            if (_screenRoot != null && _screenRoot.name == "Gate" && item.Go != null
                && (((item.Go.name == "Back" || item.Go.name == "Next")
                        && item.Go.transform.parent == _screenRoot.transform)
                    || item.Go.name == "switch"))
            {
                _gateRefreshPending = true;
                _refocusGo = item.Go;
                _tabRescanDelay = 1.0f;
            }
            return false;
        }

        /// <summary>
        /// V: full card text for a card item, otherwise "no details".
        /// </summary>
        private void AnnounceCardDetails()
        {
            if (_focusIndex < 0 || _focusIndex >= _items.Count) return;
            int mrk = _items[_focusIndex].CardMrk;
            ScreenReader.Say(mrk > 0 ? CardFormatter.FormatVerbose(mrk) : Loc.Get("screen_no_details"));
        }

        /// <summary>Top view controller of a named manager, or null.</summary>
        private static Il2CppYgomSystem.UI.ViewController GetTopVc(string managerName)
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                Il2CppYgomSystem.UI.ViewControllerManager mgr;
                if (!named.TryGetValue(managerName, out mgr) || mgr == null) return null;
                return mgr.GetStackTopViewController();
            }
            catch { return null; }
        }

        /// <summary>First non-empty active Text below a GameObject.</summary>
        private static string FirstActiveText(GameObject go)
        {
            foreach (var t in go.GetComponentsInChildren<Text>(false))
            {
                string s = LabelExtractor.StripRichText(t?.text)?.Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
            return null;
        }

        /// <summary>
        /// Rarity from a card cell's frame icon (GUI_T_RarityEnclose3_01..04 =
        /// N, R, SR, UR).
        /// </summary>
        private static string RarityFromIcon(Image icon)
        {
            string s = icon != null && icon.gameObject.activeInHierarchy ? icon.sprite?.name : null;
            if (s == null || s.Length < 2) return null;
            switch (s.Substring(s.Length - 2))
            {
                case "01": return Loc.Get("rarity_n");
                case "02": return Loc.Get("rarity_r");
                case "03": return Loc.Get("rarity_sr");
                case "04": return Loc.Get("rarity_ur");
                default: return null;
            }
        }
    }
}
