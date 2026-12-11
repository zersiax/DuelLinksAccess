using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// The Home screen's events pane. On PC the "Information" list (ongoing
    /// events and helpful tips) is a side pane that is always shown: the
    /// "sub" manager's BannerList (HtjsonPageViewController, src
    /// cwork://Information.htjson.top). It was missing from the Home list.
    /// The Events button opens it as its own list: the two tabs, one row per
    /// banner, Past Events. Backspace returns to the map list.
    ///
    /// A banner's event name is part of its artwork; a row reads what the
    /// banner says in text (subtitle "Sheet #4 Unlocked!", time left, the
    /// period) and its kind from the data (Information.page.top.now.list.N:
    /// title, info, term, type, new).
    /// </summary>
    public partial class HomeHandler
    {
        private bool _eventsPaneOpen;

        /// <summary>The events pane root (BannerList on the "sub" manager), or null.</summary>
        private static GameObject GetEventsPane()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                foreach (var key in new[] { "sub", "subcontent" })
                {
                    Il2CppYgomSystem.UI.ViewControllerManager mgr;
                    if (named == null || !named.TryGetValue(key, out mgr) || mgr == null) continue;
                    var go = mgr.GetStackTopViewController()?.gameObject;
                    if (go != null && go.name == "BannerList" && go.activeInHierarchy) return go;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "Home", $"Events pane lookup failed: {ex.Message}");
            }
            return null;
        }

        private void OpenEventsPane()
        {
            DebugLogger.Log(LogCategory.Handler, "Home", "Opening events pane");
            _eventsPaneOpen = true;
            StartScan();
        }

        private void CloseEventsPane()
        {
            _eventsPaneOpen = false;
            StartScan();
        }

        /// <summary>
        /// Backspace leaves the pane. True when the key was handled.
        /// </summary>
        private bool HandleEventsPaneKeys()
        {
            if (!_eventsPaneOpen) return false;
            if (InputManager.TryConsumeKeyDown(KeyCode.Backspace))
            {
                CloseEventsPane();
                return true;
            }
            return false;
        }

        /// <summary>Tabs, banner rows and other buttons of the pane, in order.</summary>
        private void BuildEventsPaneItems()
        {
            var pane = GetEventsPane();
            if (pane == null) return;
            try
            {
                foreach (var btn in pane.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomButton>(false))
                {
                    if (btn == null || !btn.gameObject.activeInHierarchy || !btn.interactable) continue;
                    var go = btn.gameObject;
                    // Card pictures inside a banner: the banner row reads them.
                    if (go.GetComponent<Il2CppYgomGame.Htjson.CardWidget>() != null) continue;

                    string label = IsEventTab(go) ? EventTabLabel(go)
                        : go.name == "vl" ? EventRowLabel(go)
                        : ButtonText(go);
                    if (string.IsNullOrEmpty(label)) continue;

                    var target = btn;
                    _items.Add(new HomeItem
                    {
                        Label = label,
                        Go = go,
                        Activate = () => PressPaneButton(target)
                    });
                }
                if (_items.Count > 0)
                    _items.Add(new HomeItem { Label = Loc.Get("home_events_back"), Activate = CloseEventsPane });
                DebugLogger.Log(LogCategory.Handler, "Home", $"Events pane: {_items.Count} items");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Home] Events pane error: {ex.Message}");
            }
        }

        /// <summary>
        /// Presses a pane button. Htjson buttons run their link from
        /// onClick listeners (a pointer event alone does nothing). A tab
        /// opens its list in place, so the pane is read again.
        /// </summary>
        private void PressPaneButton(Il2CppYgomSystem.UI.YgomButton btn)
        {
            if (btn == null || !LabelExtractor.IsAlive(btn.gameObject)) return;
            bool tab = IsEventTab(btn.gameObject);
            btn.onClick.Invoke();
            if (tab) _quietRebuildAt = Time.unscaledTime + 0.6f;
        }

        /// <summary>The Ongoing Events / Helpful Tips tabs (ComTabButton3 sprites).</summary>
        private static bool IsEventTab(GameObject go)
        {
            string sprite = go.GetComponent<Image>()?.sprite?.name;
            return sprite != null && sprite.StartsWith("GUI_T_ComTabButton3");
        }

        /// <summary>"Ongoing Events, 13 new, selected tab".</summary>
        private static string EventTabLabel(GameObject go)
        {
            string name = null, badge = null;
            foreach (var t in go.GetComponentsInChildren<Text>(false))
            {
                string v = LabelExtractor.StripRichText(t?.text)?.Trim();
                if (string.IsNullOrEmpty(v)) continue;
                if (IsUnder(t.transform, "badge", go.transform)) badge = v;
                else name ??= v;
            }
            if (name == null) return null;
            if (!string.IsNullOrEmpty(badge)) name = Loc.Get("home_events_tab_badge", name, badge);
            // The selected tab uses the _0 sprite, the other one _2.
            string sprite = go.GetComponent<Image>()?.sprite?.name ?? "";
            return Loc.Get(sprite.EndsWith("_0") ? "screen_tab_selected" : "screen_tab", name);
        }

        /// <summary>
        /// "Event: Sheet #4 Unlocked!, Until Dec 14 2026 05:59", "Campaign,
        /// 1 day(s) left, Until ..., new". Texts of the row in order; the
        /// kind first when the banner has no subtitle.
        /// </summary>
        private static string EventRowLabel(GameObject row)
        {
            var parts = new List<string>();
            foreach (var t in row.GetComponentsInChildren<Text>(false))
            {
                if (t == null || IsUnder(t.transform, "badge", row.transform)) continue;
                string v = LabelExtractor.StripRichText(t.text)?.Trim();
                if (string.IsNullOrEmpty(v) || parts.Contains(v)) continue;
                parts.Add(v == "NEW" ? Loc.Get("openpack_new") : v);
            }

            string path = RowDataPath(row);
            string kind = null;
            bool isNew = false;
            if (path != null)
            {
                try
                {
                    string type = Il2CppYgomSystem.Utility.ClientWork.getStringByJsonPath(path + ".type", "");
                    kind = type switch
                    {
                        "event" => Loc.Get("home_events_kind_event"),
                        "campaign" => Loc.Get("home_events_kind_campaign"),
                        _ => null
                    };
                    isNew = Il2CppYgomSystem.Utility.ClientWork.getStringByJsonPath(path + ".new", "")
                        .Equals("True", StringComparison.OrdinalIgnoreCase);
                    if (Main.DebugMode)
                        MelonLogger.Msg($"[Home] Event row {path}: link={Il2CppYgomSystem.Utility.ClientWork.getStringByJsonPath(path + ".link", "")}");
                }
                catch { }
            }
            if (parts.Count == 0 && kind == null) return null;

            // Subtitle present: "Event: <subtitle>"; only dates: kind first.
            bool hasSubtitle = parts.Count > 0 && !LooksLikeDate(parts[0]);
            if (kind != null)
            {
                if (hasSubtitle) parts[0] = kind + ": " + parts[0];
                else parts.Insert(0, kind);
            }
            if (isNew && !parts.Contains(Loc.Get("openpack_new"))) parts.Add(Loc.Get("openpack_new"));
            return string.Join(", ", parts);
        }

        /// <summary>"Until Dec 14 2026 05:59", "From Dec 1 2026 06:30", "1 day(s) left".</summary>
        private static bool LooksLikeDate(string s)
        {
            return s.StartsWith("Until ") || s.StartsWith("From ") || s.Contains("day(s) left")
                || System.Text.RegularExpressions.Regex.IsMatch(s, @"\b20\d\d\b");
        }

        /// <summary>The row's ClientWork path (%datapath% of its HtjsonNode), or null.</summary>
        private static string RowDataPath(GameObject row)
        {
            try
            {
                var node = row.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>();
                var dict = node?.replaceParam;
                Il2CppSystem.Object val;
                if (dict != null && dict.TryGetValue("%datapath%", out val) && val != null)
                    return val.ToString();
            }
            catch { }
            return null;
        }

        /// <summary>A plain button's text ("Past Events").</summary>
        private static string ButtonText(GameObject go)
        {
            foreach (var t in go.GetComponentsInChildren<Text>(false))
            {
                string v = LabelExtractor.StripRichText(t?.text)?.Trim();
                if (!string.IsNullOrEmpty(v) && !IsUnder(t.transform, "badge", go.transform)) return v;
            }
            return null;
        }

        private static bool IsUnder(Transform t, string name, Transform stop)
        {
            for (var p = t; p != null && p != stop; p = p.parent)
                if (p.name == name) return true;
            return false;
        }
    }
}
