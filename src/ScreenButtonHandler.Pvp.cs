using System;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// PvP Arena (PvpMainMenu) support for the generic screen handler.
    /// Banner labels come from LabelExtractor.TryPvpBanner; this part removes
    /// the ace-card stop nested in each banner's deck button and adds the
    /// PC side pane's deck summary (DeckDetailSub_PC on "subcontent").
    /// </summary>
    public partial class ScreenButtonHandler
    {
        /// <summary>
        /// Drops card widgets inside a deck button (the deck button already
        /// names the ace card) and appends the Deck Info pane summary.
        /// </summary>
        private void RefinePvpItems()
        {
            try
            {
                _items.RemoveAll(it =>
                {
                    if (it.Go == null || it.Go.GetComponent<Il2CppYgomGame.Htjson.CardWidget>() == null)
                        return false;
                    var parent = it.Go.transform.parent;
                    var owner = parent != null ? parent.GetComponentInParent<Selectable>() : null;
                    return owner != null
                        && owner.GetComponentInParent<Il2CppYgomGame.Menu.PvpMenuBannerHtjson>() != null;
                });
                DropHiddenSubmenuItems();
                LabelSubmenuRowButtons();
                RefineRegionMapItems();
                AddDeckInfoPaneItem();
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] PvP refine error: {ex.Message}");
            }
        }

        /// <summary>
        /// Row buttons without text in a sub-menu page (KC Cup Points: the
        /// "i" button on each ranking row) are named from their row: rank,
        /// player, points, monthly scores. The first row of a section also
        /// gets the section heading ("KC Cup Points Ranking: 1, L-ikan, ...").
        /// </summary>
        private void LabelSubmenuRowButtons()
        {
            _pvpLabeledRows.Clear();
            _pvpUsedHeadings.Clear();
            var sub = GetPvpSubmenu();
            if (sub == null || sub.GetComponent<Il2CppYgomGame.Menu.PvpMenuHtjson>() == null) return;
            foreach (var it in _items)
            {
                if (it.Go == null || !it.Go.transform.IsChildOf(sub.transform)) continue;
                if (it.Go.GetComponent<Il2CppYgomSystem.Htjson.ButtonWidget>() == null) continue;
                var own = it.Go.GetComponentInChildren<Text>(false);
                string ownText = own?.text?.Trim();
                // Rank range tabs ("51 -")
                var range = ownText == null ? null
                    : System.Text.RegularExpressions.Regex.Match(ownText, @"^(\d+)\s*-$");
                if (range != null && range.Success)
                {
                    it.Label = Loc.Get("pvp_kc_tab", range.Groups[1].Value);
                    // The current tab is the disabled one
                    var sel = it.Go.GetComponent<Selectable>();
                    if (sel != null && !sel.interactable)
                        it.Label = Loc.Get("screen_tab_selected", it.Label);
                    continue;
                }
                if (!string.IsNullOrEmpty(ownText)) continue;

                // btn -> div -> row (hl)
                var row = it.Go.transform.parent?.parent;
                if (row == null) continue;
                var parts = new System.Collections.Generic.List<string>();
                foreach (var yta in row.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false))
                {
                    string t = FormatRowText(yta.text);
                    if (!string.IsNullOrEmpty(t)) parts.Add(t);
                }
                if (parts.Count == 0) continue;
                string label = string.Join(", ", parts);
                string heading = FirstRowSectionHeading(row);
                if (heading != null)
                {
                    label = heading + ": " + label;
                    _pvpUsedHeadings.Add(heading);
                }
                it.Label = Loc.Get("dialog_row_info", label);
                _pvpLabeledRows.Add(row);
            }
        }

        // Rows named by LabelSubmenuRowButtons, and the section headings it
        // put on first rows: the entry text leaves both out.
        private readonly System.Collections.Generic.List<Transform> _pvpLabeledRows = new();
        private readonly System.Collections.Generic.HashSet<string> _pvpUsedHeadings = new();

        /// <summary>
        /// Text of an Htjson sub-menu page for the entry announcement
        /// ("You can create, enter, or spectate a room."), without button
        /// labels, rows already read by their buttons, or headings already
        /// put on a first row.
        /// </summary>
        private string ReadPvpSubmenuText(GameObject sub)
        {
            var parts = new System.Collections.Generic.List<string>();
            foreach (var yta in sub.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false))
            {
                var tr = yta.transform;
                if (tr.GetComponentInParent<Il2CppYgomSystem.Htjson.ButtonWidget>() != null) continue;
                if (_pvpLabeledRows.Exists(r => r != null && tr.IsChildOf(r))) continue;
                string t = LabelExtractor.StripRichText(yta.text)?.Trim();
                if (string.IsNullOrEmpty(t) || _pvpUsedHeadings.Contains(t) || parts.Contains(t)) continue;
                if (_items.Exists(it => it.Label != null && it.Label.Contains(t))) continue;
                parts.Add(t);
            }
            return LabelExtractor.JoinSentences(parts);
        }

        /// <summary>
        /// Row text for speech: rich text removed, a space after a month
        /// abbreviation ("Sep.90" -> "Sep. 90"), "--" read as "no score".
        /// </summary>
        private static string FormatRowText(string raw)
        {
            string t = LabelExtractor.StripRichText(raw)?.Trim();
            if (string.IsNullOrEmpty(t)) return null;
            t = System.Text.RegularExpressions.Regex.Replace(t, @"^([A-Za-z]+\.)(?=\S)", "$1 ");
            if (t.EndsWith("--")) t = t.Substring(0, t.Length - 2) + Loc.Get("pvp_kc_no_score");
            return t;
        }

        /// <summary>
        /// The section heading above <paramref name="row"/> when it is the
        /// first row of its section (rows sit in a list whose previous
        /// sibling is the heading bar, GUI_T_MenuUseInfoBase2), else null.
        /// </summary>
        private static string FirstRowSectionHeading(Transform row)
        {
            var list = row.parent;
            if (list == null || list.parent == null) return null;
            for (int i = 0; i < list.childCount; i++)
            {
                var c = list.GetChild(i);
                if (!c.gameObject.activeInHierarchy || c.GetComponent<HorizontalLayoutGroup>() == null) continue;
                if (c != row) return null;
                break;
            }
            int idx = list.GetSiblingIndex();
            if (idx == 0) return null;
            var bar = list.parent.GetChild(idx - 1);
            var img = bar.GetComponent<Image>();
            if (img == null || img.sprite == null || img.sprite.name != "GUI_T_MenuUseInfoBase2") return null;
            var yta = bar.GetComponentInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false);
            string h = LabelExtractor.StripRichText(yta?.text)?.Trim();
            return string.IsNullOrEmpty(h) ? null : h;
        }

        /// <summary>
        /// True while an Htjson sub-menu page has neither buttons nor text
        /// yet (KC Cup Points builds its ranking after a server fetch).
        /// </summary>
        private bool IsPvpSubmenuLoading()
        {
            var sub = GetPvpSubmenu();
            if (sub == null || sub.GetComponent<Il2CppYgomGame.Menu.PvpMenuHtjson>() == null) return false;
            if (sub.GetComponentsInChildren<Selectable>(false).Length > 0) return false;
            foreach (var yta in sub.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false))
                if (!string.IsNullOrWhiteSpace(yta.text)) return false;
            return true;
        }

        /// <summary>
        /// PvP Results by Region world map (PvpMenuCbhWorldMap): each region
        /// button is named from its area (the name text is a sibling, so the
        /// generic label was "Button"). The map is drawn three times for
        /// wrap-around scrolling, so only the first copy of each region is
        /// kept, and the map's scroll arrows are dropped: every region is in
        /// the list already. Regions without results are not pressable and
        /// were never listed.
        /// </summary>
        private void RefineRegionMapItems()
        {
            Il2CppYgomGame.Menu.PvpMenuCbhWorldMap worldMap = null;
            var seen = new System.Collections.Generic.HashSet<int>();
            _items.RemoveAll(it =>
            {
                if (it.Go == null) return false;
                var map = it.Go.GetComponentInParent<Il2CppYgomGame.Menu.PvpMenuCbhWorldMap>();
                if (map != null) worldMap = map;
                if (map == null) return false;
                var parent = it.Go.transform.parent;
                var area = parent?.GetComponent<Il2CppYgomGame.Menu.PvpMenuCbhMapArea>();
                if (area == null) return parent == map.transform;
                if (!seen.Add(area.AreaId)) return true;
                string name = area.areaName?.text?.Trim();
                if (!string.IsNullOrEmpty(name)) it.Label = name;
                return false;
            });
            if (worldMap != null) AddRegionWindowItem(worldMap);
        }

        /// <summary>
        /// The window a region press opens (PvpMenuCbhAreaWindow): region,
        /// its duel count, then each country with its count. Inserted first,
        /// so the rescan after the press reads it.
        /// </summary>
        private void AddRegionWindowItem(Il2CppYgomGame.Menu.PvpMenuCbhWorldMap worldMap)
        {
            var win = worldMap.areaWindow;
            if (win == null || !win.gameObject.activeInHierarchy) return;
            var parts = new System.Collections.Generic.List<string>();
            string area = win.areaName?.text?.Trim();
            if (string.IsNullOrEmpty(area)) return;
            parts.Add(Loc.Get("pvp_region_total", area, win.totalNum?.text?.Trim() ?? "0"));
            foreach (var c in win.GetComponentsInChildren<Il2CppYgomGame.Menu.PvpMenuCbhCountry>(false))
            {
                string country = c.countryName?.text?.Trim();
                if (string.IsNullOrEmpty(country)) continue;
                parts.Add(Loc.Get("pvp_region_country", country, c.duelNum?.text?.Trim() ?? "0"));
            }
            _items.Insert(0, new ScreenItem
            {
                Go = win.gameObject,
                Label = string.Join(". ", parts),
                Type = ItemType.Text
            });
        }

        /// <summary>
        /// True while the PvP Arena's mode banners (Htjson, built after the
        /// menu appears) are not in the item list yet, or the PC Deck Info
        /// pane is still sliding in (present but inactive); the scan retries
        /// on a fast cadence, capped, instead of settling on Deck Editor /
        /// Back.
        /// </summary>
        private bool IsAwaitingPvpBanners()
        {
            if (_screenRoot == null || _screenRoot.name != "PvpMainMenu" || _scanAttempts >= 12) return false;
            try
            {
                var pane = GetTopVc("subcontent")?.gameObject;
                if (pane != null && pane.name == "DeckDetailSub_PC" && !pane.activeInHierarchy) return true;
                if (IsFooterSwitching() || IsPvpSubmenuLoading()) return true;
            }
            catch { }
            foreach (var it in _items)
            {
                try
                {
                    if (it.Go != null && it.Go.GetComponentInParent<Il2CppYgomGame.Menu.PvpMenuBannerHtjson>() != null)
                        return false;
                }
                catch { }
            }
            return true;
        }

        /// <summary>
        /// True while the header's footer slides from one button set to the
        /// next: both CommonFooter frames (ButtonFrame0 / ButtonFrame1) hold
        /// active buttons, so a scan would list every footer button twice.
        /// </summary>
        private static bool IsFooterSwitching()
        {
            var footer = GetTopVc("base")?.transform.Find("CommonFooter");
            if (footer == null) return false;
            int filled = 0;
            for (int i = 0; i < footer.childCount; i++)
            {
                var frame = footer.GetChild(i);
                if (frame.gameObject.activeInHierarchy
                    && frame.GetComponentsInChildren<Selectable>(false).Length > 0)
                    filled++;
            }
            return filled > 1;
        }

        /// <summary>
        /// "Deck Info: name, skill, Main Deck 30, Extra Deck 1" from the PC
        /// side pane. Enter opens the skill details (the pane's info button).
        /// </summary>
        private void AddDeckInfoPaneItem()
        {
            var vc = GetTopVc("subcontent");
            var root = vc?.gameObject;
            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                $"[PvP] subcontent top: {(root == null ? "none" : root.name + (root.activeInHierarchy ? "" : " (inactive)"))}");
            if (root == null || !root.activeInHierarchy || root.name != "DeckDetailSub_PC") return;

            string deck = PaneText(root, "DeckName");
            string skill = PaneText(root, "SkillName");
            string main = PaneText(root.transform.Find("DeckHeaderArea"), "MainNum/Num");
            string extra = PaneText(root.transform.Find("DeckHeaderArea"), "ExNum/Num");
            if (deck == null && skill == null) return;

            var parts = new System.Collections.Generic.List<string>();
            parts.Add(Loc.Get("pane_deck_info", deck ?? Loc.Get("pvp_deck_unknown")));
            if (skill != null) parts.Add(Loc.Get("pane_deck_skill", skill));
            if (main != null) parts.Add(Loc.Get("pane_deck_main", main));
            if (extra != null) parts.Add(Loc.Get("pane_deck_extra", extra));

            GameObject target = null;
            foreach (var t in root.GetComponentsInChildren<Transform>(false))
                if (t.name == "InfoButton" && t.GetComponent<Selectable>() != null) { target = t.gameObject; break; }

            _items.Add(new ScreenItem
            {
                Go = target ?? root,
                Label = string.Join(", ", parts),
                Type = ItemType.Button,
                CardMrk = target == null ? -1 : 0
            });
        }

        /// <summary>
        /// Text of the first active descendant named by the last segment of
        /// <paramref name="path"/> (parent names before it must match too).
        /// </summary>
        private static string PaneText(Component root, string path)
        {
            if (root == null) return null;
            string[] segs = path.Split('/');
            foreach (var t in root.GetComponentsInChildren<Text>(false))
            {
                if (t.gameObject.name != segs[segs.Length - 1]) continue;
                bool ok = true;
                var p = t.transform.parent;
                for (int i = segs.Length - 2; i >= 0 && ok; i--, p = p?.parent)
                    ok = p != null && p.name == segs[i];
                if (!ok) continue;
                string v = LabelExtractor.StripRichText(t.text)?.Trim();
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return null;
        }

        private static string PaneText(GameObject root, string path) =>
            root == null ? null : PaneText(root.transform, path);

        /// <summary>
        /// True when the banner list shows the main menu: a sub-menu leaves
        /// only its own (mini) banner active, the main menu shows them all.
        /// </summary>
        private bool IsPvpMainList()
        {
            var list = _screenRoot?.transform.Find("ParentPanel/UiTempModeList");
            if (list == null) return false;
            int banners = 0;
            foreach (var b in list.GetComponentsInChildren<Il2CppYgomGame.Menu.PvpMenuBannerHtjson>(false))
                if (++banners > 1) return true;
            return false;
        }

        /// <summary>
        /// The open mode sub-menu: the active child of ParentPanel/MenuArea
        /// (a PvpMenuHtjson page for Duel Room, Friend Duels, ...; the world
        /// map for PvP Results by Region). The world map stays active, only
        /// hidden, after leaving it, so MenuArea counts only while the banner
        /// list shows a single banner. Null when no sub-menu is open.
        /// </summary>
        private GameObject GetPvpSubmenu()
        {
            if (_screenRoot == null || _screenRoot.name != "PvpMainMenu" || IsPvpMainList()) return null;
            var area = _screenRoot.transform.Find("ParentPanel/MenuArea");
            if (area == null) return null;
            for (int i = 0; i < area.childCount; i++)
            {
                var child = area.GetChild(i);
                if (child.gameObject.activeInHierarchy) return child.gameObject;
            }
            return null;
        }

        /// <summary>
        /// On the main menu, drops items left in MenuArea by a closed
        /// sub-menu (the hidden world map's regions).
        /// </summary>
        private void DropHiddenSubmenuItems()
        {
            if (!IsPvpMainList()) return;
            var area = _screenRoot.transform.Find("ParentPanel/MenuArea");
            if (area == null) return;
            _items.RemoveAll(it => it.Go != null && it.Go.transform.IsChildOf(area));
        }

        /// <summary>
        /// Pressing a PvP banner or sub-menu button swaps the menu in place
        /// (same screen, no VC change): rescan once the new menu has slid in.
        /// A press that leaves the screen resets the timer on the VC change.
        /// The Deck Info pane only opens a dialog: no rescan, so focus stays
        /// put when the dialog closes.
        /// </summary>
        private void SchedulePvpRescan(GameObject pressed)
        {
            if (_screenRoot == null || _screenRoot.name != "PvpMainMenu") return;
            var pane = GetTopVc("subcontent");
            if (pressed != null && pane != null && pressed.transform.IsChildOf(pane.transform)) return;
            DebugLogger.Log(LogCategory.Handler, "ScreenBtn", "[PvP] item pressed, scheduling rescan");
            _tabRescanDelay = 1.0f;
            // A press that opened a dialog ("more info") leaves the page as it
            // was: keep focus on the pressed item when it is still there.
            _refocusGo = pressed;
        }

        /// <summary>
        /// The PvP screen handles Escape on its own (closes the open sub-menu,
        /// or leaves to Home from the main menu). Going back from the mod as
        /// well skipped a level (Duel Room -> Home), so only announce and
        /// rescan. True when Escape was left to the game.
        /// </summary>
        private bool TryLeaveEscapeToPvp()
        {
            if (_screenRoot == null || _screenRoot.name != "PvpMainMenu") return false;
            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                $"[PvP] Escape left to the game (sub-menu open: {GetPvpSubmenu() != null})");
            ScreenReader.Say(Loc.Get("screen_back"));
            _tabRescanDelay = 1.0f;
            return true;
        }

        /// <summary>
        /// Back inside a mode sub-menu: close only the sub-menu (the game's
        /// back button does the same) and rescan, instead of the generic
        /// fallback that pops the whole PvP screen. False when no sub-menu
        /// is open, so the normal back path runs.
        /// </summary>
        private bool TryPvpSubmenuBack()
        {
            if (GetPvpSubmenu() == null) return false;
            try
            {
                // A tap on the header back arrow closes the sub-menu. Both
                // HeaderViewController.OnBackButton() and the VC's GoBack()
                // leave the PvP screen entirely (verified live), so click the
                // arrow the way a tap does.
                var header = GetTopVc("base");
                var back = header?.transform.Find("BackButton")?.gameObject;
                if (back == null || !back.activeInHierarchy) return false;
                var ev = new UnityEngine.EventSystems.PointerEventData(
                    UnityEngine.EventSystems.EventSystem.current);
                UnityEngine.EventSystems.ExecuteEvents.Execute(back, ev,
                    UnityEngine.EventSystems.ExecuteEvents.pointerDownHandler);
                UnityEngine.EventSystems.ExecuteEvents.Execute(back, ev,
                    UnityEngine.EventSystems.ExecuteEvents.pointerUpHandler);
                UnityEngine.EventSystems.ExecuteEvents.Execute(back, ev,
                    UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn", "[PvP] sub-menu closed via back arrow click");
                ScreenReader.Say(Loc.Get("screen_back"));
                _tabRescanDelay = 1.0f;
                return true;
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] PvP sub-menu back failed: {ex.Message}");
                return false;
            }
        }
    }
}
