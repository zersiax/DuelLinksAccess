using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Player Profile (HtjsonPage src Template.user_info) support for the
    /// generic screen handler. The page is a statistics table: each row is
    /// a caption and a number, and the generic page text drops numbers, so
    /// the values were never read. Rows become read-only items ("Days
    /// Played: 52"), section titles become headings, the past-season rank
    /// icons and the Speed / Rush rank lines get text, and the icon / name
    /// buttons are named.
    /// </summary>
    public partial class ScreenButtonHandler
    {
        /// <summary>
        /// Htjson item entries headed by a title bar, read as one item:
        /// Player Info -> Items (bar "Gem | You Have: 9130 / 9999" above an
        /// ItemWidget whose TextArea is the description) reads "Gem, You
        /// Have: 9130 / 9999. Used to purchase Packs ..."; History (bar with
        /// the item name above a row of date / source texts and the widget)
        /// reads "Gate Key ×7, Dec 9 05:19, Obtained as a Gift". Without it
        /// the list held only descriptions or amounts, and the rest came as
        /// one block of page text.
        /// </summary>
        private void PrefixItemTitleBars()
        {
            foreach (var it in _items)
            {
                if (it.Go == null) continue;
                var widget = it.Go.GetComponentInParent<Il2CppYgomGame.Htjson.ItemWidget>();
                if (widget == null) continue;
                var w = widget.transform;
                var bar = TitleBarBefore(w);
                // History: the bar heads the widget's own row; Items / Gifts:
                // the bar sits right before the widget, among other entries
                bool ownRow = bar == null;
                if (ownRow) bar = TitleBarBefore(w.parent);
                if (bar == null) continue;
                string label = it.Label ?? "";

                string head = string.Join(", ", VisibleTexts(bar));
                if (head.Length > 0 && !label.StartsWith(head) && !label.Contains(head))
                    label = LabelExtractor.JoinSentences(new[] { head, label });

                // Date / source texts beside the widget in its own row (History)
                var details = new List<string>();
                for (int i = 0; ownRow && i < w.parent.childCount; i++)
                {
                    var sib = w.parent.GetChild(i);
                    if (sib == w || sib == bar || !sib.gameObject.activeInHierarchy) continue;
                    foreach (var t in VisibleTexts(sib))
                        if (!label.Contains(t) && !details.Contains(t)) details.Add(t);
                }
                if (details.Count > 0) label = label + ", " + string.Join(", ", details);
                it.Label = label;
            }
        }

        /// <summary>
        /// The previous sibling of <paramref name="t"/> when it is a title bar
        /// (GUI_T_MenuUseInfoBase2), else null.
        /// </summary>
        private static Transform TitleBarBefore(Transform t)
        {
            if (t == null || t.parent == null || t.GetSiblingIndex() == 0) return null;
            var bar = t.parent.GetChild(t.GetSiblingIndex() - 1);
            string sprite = null;
            try { sprite = bar.GetComponent<Image>()?.sprite?.name; } catch { }
            return sprite == "GUI_T_MenuUseInfoBase2" ? bar : null;
        }

        private static List<string> VisibleTexts(Transform root)
        {
            var parts = new List<string>();
            foreach (var yta in root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false))
            {
                string t = LabelExtractor.StripRichText(yta.text)?.Trim();
                if (!string.IsNullOrEmpty(t)) parts.Add(t);
            }
            return parts;
        }

        /// <summary>True when the content page is the Player Profile template.</summary>
        private static bool IsProfilePage(GameObject root)
        {
            if (root == null || root.name != "HtjsonPage") return false;
            try
            {
                var args = GetTopVc("content")?.Args;
                Il2CppSystem.Object src;
                return args != null && args.TryGetValue("src", out src) && src != null
                    && src.ToString().Contains("user_info");
            }
            catch { return false; }
        }

        /// <summary>
        /// Adds the profile's statistics as read-only items in on-screen
        /// order and names the icon and name buttons.
        /// </summary>
        private void AddProfileItems(GameObject root)
        {
            try
            {
                // Icon button; the name button (pencil icon) has no graphic
                // of its own, so the scan never lists it
                foreach (var it in _items)
                {
                    if (it.Go != null && it.Type == ItemType.Button && HasSpritePrefix(it.Go, "IconE"))
                        it.Label = Loc.Get("profile_icon");
                }

                var added = new List<ScreenItem>();
                foreach (var button in root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomButton>(false))
                {
                    var go = button.gameObject;
                    if (!HasSprite(go, "GUI_T_ComIcon7_2") || _items.Exists(it => it.Go == go)) continue;
                    added.Add(new ScreenItem
                    {
                        Go = go,
                        Label = Loc.Get("profile_name", FirstActiveText(go) ?? ""),
                        Type = ItemType.Button
                    });
                }

                foreach (var layout in root.GetComponentsInChildren<LayoutGroup>(false))
                {
                    var go = layout.gameObject;
                    if (go.GetComponentInParent<Selectable>() != null) continue;
                    string label = DescribeProfileRow(go);
                    if (label == null) continue;
                    added.Add(new ScreenItem { Go = go, Label = label, Type = ItemType.Text });
                }
                InsertScreenItemsInOrder(root, added);
                DebugLogger.Log(LogCategory.Handler, "ScreenBtn", $"[Profile] {added.Count} rows");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Profile scan error: {ex.Message}");
            }
        }

        /// <summary>
        /// Text for one profile row, or null when the layout is not a row:
        /// "caption: value", "title, heading", "Speed Duel: Rookie Rank 1",
        /// "Past seasons: Rookie, no data, ...".
        /// </summary>
        private static string DescribeProfileRow(GameObject go)
        {
            var texts = new List<string>();
            var images = new List<string>();
            for (int i = 0; i < go.transform.childCount; i++)
            {
                var child = go.transform.GetChild(i);
                if (!child.gameObject.activeInHierarchy) continue;
                var text = child.GetComponent<Text>();
                if (text != null)
                {
                    string v = LabelExtractor.StripRichText(text.text)?.Trim();
                    if (!string.IsNullOrEmpty(v)) texts.Add(v);
                    continue;
                }
                var img = child.GetComponent<Image>();
                if (img != null && img.sprite != null) images.Add(img.sprite.name);
            }

            // Section title: a lone text in a title bar
            if (texts.Count == 1 && images.Count == 0 && go.GetComponent<VerticalLayoutGroup>() != null
                && HasSprite(go, "GUI_T_MenuUseInfoBase2"))
                return Loc.Get("screen_heading", texts[0]);

            if (go.GetComponent<HorizontalLayoutGroup>() == null) return null;

            // Statistic: caption and value; a lone text is a list entry
            // (acquired titles, "None")
            if (texts.Count == 2 && images.Count == 0)
                return Loc.Get("profile_stat", texts[0], texts[1]);
            if (texts.Count == 1 && images.Count == 0)
                return texts[0];

            // Rank line with a Speed / Rush badge
            if (texts.Count == 1 && images.Count == 1 && images[0].StartsWith("GUI_T_RuleIcon"))
            {
                string rule = images[0].EndsWith("_2") ? Loc.Get("skill_tag_rush") : Loc.Get("skill_tag_speed");
                return Loc.Get("profile_stat", rule, texts[0]);
            }

            // Past seasons: one rank icon per season
            if (texts.Count == 0 && images.Count > 1 && images.TrueForAll(s => s.StartsWith("RankIcon_")))
            {
                var ranks = images.ConvertAll(s =>
                {
                    string r = s.Substring("RankIcon_".Length);
                    return r == "NoData" ? Loc.Get("profile_rank_none") : LabelExtractor.CleanGoName(r);
                });
                return Loc.Get("profile_past_ranks", string.Join(", ", ranks));
            }
            return null;
        }

        /// <summary>Inserts items before the first existing item that follows them on screen.</summary>
        private void InsertScreenItemsInOrder(GameObject root, List<ScreenItem> added)
        {
            if (added.Count == 0) return;
            var order = new Dictionary<GameObject, int>();
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null) order[all[i].gameObject] = i;

            foreach (var item in added)
            {
                int pos = _items.Count;
                if (order.TryGetValue(item.Go, out int idx))
                {
                    for (int i = 0; i < _items.Count; i++)
                    {
                        if (_items[i].Go != null && order.TryGetValue(_items[i].Go, out int other) && other > idx)
                        {
                            pos = i;
                            break;
                        }
                    }
                }
                _items.Insert(pos, item);
            }
        }

        private static bool HasSprite(GameObject go, string sprite)
        {
            foreach (var img in go.GetComponentsInChildren<Image>(false))
                if (img?.sprite != null && img.sprite.name == sprite) return true;
            return false;
        }

        private static bool HasSpritePrefix(GameObject go, string prefix)
        {
            foreach (var img in go.GetComponentsInChildren<Image>(false))
                if (img?.sprite != null && img.sprite.name.StartsWith(prefix)) return true;
            return false;
        }
    }
}
