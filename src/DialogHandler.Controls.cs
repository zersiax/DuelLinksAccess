using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Dialog controls the graphic-raycast scan misses, and the Settings
    /// dialog's row labels.
    ///
    /// Switch toggles (Settings "Day/Night Cycles") carry no graphic of their
    /// own; their raycast image is a child named "Background", which the scan
    /// skips as layout. YgomTabButton tabs (Settings General / Duel) have no
    /// Selectable at all. Settings rows keep their caption in a sibling
    /// "Label" text, so each control is labeled from its row.
    /// </summary>
    public partial class DialogHandler
    {
        /// <summary>
        /// Adds active, interactable toggles that no item represents yet,
        /// labeled "row caption, ON/OFF", in hierarchy order.
        /// </summary>
        private void AddSwitchToggles(GameObject root)
        {
            try
            {
                var added = new List<DialogItem>();
                foreach (var toggle in root.GetComponentsInChildren<Toggle>(false))
                {
                    if (toggle == null || !toggle.interactable || !toggle.gameObject.activeInHierarchy) continue;
                    var go = toggle.gameObject;
                    if (IsRepresented(go)) continue;

                    var parts = new List<string>();
                    string caption = ControlCaption(go, SettingsRow(go) ?? go.transform.parent);
                    if (caption != null) parts.Add(caption);
                    string own = JoinTexts(go.transform, null);
                    parts.Add(!string.IsNullOrEmpty(own) ? own
                        : Loc.Get(toggle.isOn ? "dialog_toggle_on" : "dialog_toggle_off"));
                    added.Add(new DialogItem { Go = go, Label = string.Join(", ", parts), Type = ItemType.Button });
                }
                if (added.Count == 0) return;
                InsertInHierarchyOrder(root, added);
                if (Main.DebugMode)
                    foreach (var it in added) MelonLogger.Msg($"[Dialog] Toggle: \"{it.Label}\" ({it.Go.name})");
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] AddSwitchToggles error: {ex.Message}");
            }
        }

        /// <summary>
        /// Adds Htjson reward cells (ItemWidget, "Gem ×5") that no item
        /// represents: their press target (ButtonSet) has no graphic of its
        /// own and its image children are skipped as frames.
        /// </summary>
        private void AddItemWidgets(GameObject root)
        {
            try
            {
                var added = new List<DialogItem>();
                foreach (var widget in root.GetComponentsInChildren<Il2CppYgomGame.Htjson.ItemWidget>(false))
                {
                    if (widget == null || !widget.gameObject.activeInHierarchy) continue;
                    var target = widget.transform.Find("ButtonSet")?.gameObject ?? widget.gameObject;
                    if (!target.activeInHierarchy || IsRepresented(target)) continue;
                    string label = LabelExtractor.GetLabel(target);
                    if (string.IsNullOrEmpty(label)) continue;
                    added.Add(new DialogItem { Go = target, Label = label, Type = ItemType.Button });
                }
                if (added.Count > 0) InsertInHierarchyOrder(root, added);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] AddItemWidgets error: {ex.Message}");
            }
        }

        /// <summary>
        /// Adds visible YgomTabButton tabs that have no Selectable, first in
        /// the list ("General, selected tab", "Duel, tab").
        /// </summary>
        private void AddTabButtons(GameObject root)
        {
            try
            {
                var tabs = new List<DialogItem>();
                foreach (var tab in root.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTabButton>(false))
                {
                    if (tab == null || !tab.gameObject.activeInHierarchy) continue;
                    if (tab.GetComponent<Selectable>() != null || IsRepresented(tab.gameObject)) continue;
                    string text = JoinTexts(tab.transform, null);
                    if (string.IsNullOrEmpty(text)) continue; // hidden slot
                    tabs.Add(new DialogItem
                    {
                        Go = tab.gameObject,
                        Label = tab.isSelected ? Loc.Get("screen_tab_selected", text) : Loc.Get("screen_tab", text),
                        Type = ItemType.Button,
                        Tab = tab
                    });
                }
                _items.InsertRange(0, tabs);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] AddTabButtons error: {ex.Message}");
            }
        }

        /// <summary>Selects a Selectable-less tab and rescans the content.</summary>
        private void ActivateTabItem(DialogItem item)
        {
            try
            {
                if (item.Tab.isSelected)
                {
                    ScreenReader.Say(item.Label);
                    return;
                }
                item.Tab.OnPointerClick(new PointerEventData(EventSystem.current));
                ScreenReader.Say(JoinTexts(item.Go.transform, null) ?? item.Label);
                _tabRescanDelay = 0.6f;
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] Tab click failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("dialog_click_error"));
            }
        }

        /// <summary>
        /// Settings dialog: labels every control from its row ("BGM",
        /// "Day/Night Cycles, ON", "BGM, mute", "Resolution: TITLE, note").
        /// On a fresh scan the items are put in on-screen order, tabs first.
        /// </summary>
        private void RefineSettingsDialog(GameObject root, bool reorder = true)
        {
            if (root == null || root.name != "SettingsDialog") return;
            try
            {
                foreach (var it in _items)
                {
                    if (it.Tab != null || !LabelExtractor.IsAlive(it.Go)) continue;
                    var row = SettingsRow(it.Go);
                    if (row == null) continue;

                    string caption = ControlCaption(it.Go, row);
                    var parts = new List<string>();
                    if (caption != null) parts.Add(caption);

                    if (it.Go.name == "MuteButton")
                    {
                        // Speaker icon: GUI_T_ComIcon2_0 muted, _1 sound on
                        string sprite = it.Go.GetComponent<Image>()?.sprite?.name;
                        parts.Add(Loc.Get(sprite != null && sprite.EndsWith("_0") ? "settings_muted" : "settings_not_muted"));
                    }
                    else if (it.Type != ItemType.Slider)
                    {
                        string own = JoinTexts(it.Go.transform, null);
                        var toggle = it.Go.GetComponent<Toggle>();
                        if (string.IsNullOrEmpty(own) && toggle != null)
                            own = Loc.Get(toggle.isOn ? "dialog_toggle_on" : "dialog_toggle_off");
                        if (!string.IsNullOrEmpty(own) && own != caption) parts.Add(own);
                        // Option of a choice row (Camera: Player View / Top-Down View)
                        if (toggle != null && toggle.isOn && IsRadioOption(toggle))
                            parts.Add(Loc.Get("label_selected"));
                    }

                    // The rest of the row: notes, current values ("Current
                    // Card Images: Low-Res", "Netherlands")
                    string rest = RowDetails(row, it.Go, caption);
                    if (!string.IsNullOrEmpty(rest)) parts.Add(rest);

                    if (parts.Count > 0) it.Label = string.Join(", ", parts);
                }

                if (reorder)
                {
                    var order = HierarchyIndex(root);
                    _items.Sort((a, b) =>
                    {
                        int ta = a.Tab != null ? 0 : 1, tb = b.Tab != null ? 0 : 1;
                        if (ta != tb) return ta.CompareTo(tb);
                        int ia = a.Go != null && order.TryGetValue(a.Go, out int x) ? x : int.MaxValue;
                        int ib = b.Go != null && order.TryGetValue(b.Go, out int y) ? y : int.MaxValue;
                        return ia.CompareTo(ib);
                    });
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] RefineSettingsDialog error: {ex.Message}");
            }
        }

        /// <summary>The Settings dialog's title ("Settings").</summary>
        private static string SettingsDialogTitle(GameObject root)
        {
            var title = root.transform.Find("TitleSet/TitleText")?.GetComponent<Text>();
            return LabelExtractor.StripRichText(title?.text)?.Trim();
        }

        /// <summary>True for a control inside the Settings dialog.</summary>
        private bool IsSettingsDialogItem(GameObject go)
        {
            var root = GetTopVcRoot(_activeManager);
            return root != null && root.name == "SettingsDialog" && go != null && go.transform.IsChildOf(root.transform);
        }

        /// <summary>
        /// The Settings row (BgmField, NightField, Resolution, ...) holding a
        /// control: the ancestor sitting directly in the scroll content.
        /// </summary>
        private static Transform SettingsRow(GameObject go)
        {
            for (var t = go.transform; t != null && t.parent != null; t = t.parent)
            {
                var p = t.parent;
                if (p.name == "Content" && p.parent != null && p.parent.name == "Viewport")
                    return t;
            }
            return null;
        }

        /// <summary>
        /// A control's caption: the nearest text outside every toggle, going
        /// up from the control to its row; a text named "Label" wins at each
        /// level. Notes (under "TextSet") are not captions.
        /// </summary>
        private static string ControlCaption(GameObject control, Transform row)
        {
            for (var level = control.transform.parent; level != null; level = level.parent)
            {
                string first = null;
                foreach (var t in level.GetComponentsInChildren<Text>(false))
                {
                    if (t == null || !t.enabled || t.transform.IsChildOf(control.transform)) continue;
                    if (t.GetComponentInParent<Toggle>() != null || UnderNamed(t.transform, "TextSet", level)) continue;
                    string v = LabelExtractor.StripRichText(t.text)?.Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    if (t.gameObject.name == "Label") return v;
                    first ??= v;
                }
                if (first != null) return first;
                if (row == null || level == row) break;
            }
            return null;
        }

        /// <summary>
        /// The rest of a row for one control: its texts outside every toggle
        /// and outside the control, minus the caption and the captions of
        /// the row's other controls (a "Label" beside another toggle).
        /// </summary>
        private static string RowDetails(Transform row, GameObject control, string caption)
        {
            var parts = new List<string>();
            foreach (var t in row.GetComponentsInChildren<Text>(false))
            {
                if (t == null || !t.enabled || t.transform.IsChildOf(control.transform)) continue;
                if (t.GetComponentInParent<Toggle>() != null) continue;
                var p = t.transform.parent;
                if (t.gameObject.name == "Label" && p != null && !control.transform.IsChildOf(p)
                    && p.GetComponentInChildren<Toggle>(false) != null)
                    continue;
                string v = Clean(t.text);
                if (string.IsNullOrEmpty(v) || v == caption) continue;
                if (v.StartsWith(":") && parts.Count > 0) parts[parts.Count - 1] += v;
                else parts.Add(v);
            }
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }

        /// <summary>True for a toggle that is one option of a choice row.</summary>
        private static bool IsRadioOption(Toggle toggle)
        {
            return toggle.group != null
                || (toggle.transform.parent != null && toggle.transform.parent.GetComponent<ToggleGroup>() != null);
        }

        /// <summary>True when an ancestor below <paramref name="stop"/> has this name.</summary>
        private static bool UnderNamed(Transform t, string name, Transform stop)
        {
            for (var p = t.parent; p != null && p != stop; p = p.parent)
                if (p.name == name) return true;
            return false;
        }

        /// <summary>Plain text on one line.</summary>
        private static string Clean(string text)
        {
            string v = LabelExtractor.StripRichText(text);
            if (v == null) return null;
            return System.Text.RegularExpressions.Regex.Replace(v, @"\s*\r?\n\s*", " ").Trim();
        }

        /// <summary>
        /// Active texts below <paramref name="root"/> in order, skipping those
        /// under <paramref name="exclude"/> and the text equal to
        /// <paramref name="skip"/>. A piece starting with ":" joins the one
        /// before it ("Current Card Images: Low-Res"). Null when empty.
        /// </summary>
        private static string JoinTexts(Transform root, Transform exclude, string skip = null)
        {
            var parts = new List<string>();
            foreach (var t in root.GetComponentsInChildren<Text>(false))
            {
                if (t == null || !t.enabled) continue;
                if (exclude != null && t.transform.IsChildOf(exclude)) continue;
                string v = Clean(t.text);
                if (string.IsNullOrEmpty(v) || v == skip) continue;
                if (v.StartsWith(":") && parts.Count > 0) parts[parts.Count - 1] += v;
                else parts.Add(v);
            }
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }

        /// <summary>
        /// True when an item already stands for this GameObject, one of its
        /// children or one of its parents.
        /// </summary>
        private bool IsRepresented(GameObject go)
        {
            foreach (var it in _items)
            {
                if (it.Go == null) continue;
                if (it.Go == go || it.Go.transform.IsChildOf(go.transform) || go.transform.IsChildOf(it.Go.transform))
                    return true;
            }
            return false;
        }

        /// <summary>Depth-first position of every GameObject under root.</summary>
        private static Dictionary<GameObject, int> HierarchyIndex(GameObject root)
        {
            var order = new Dictionary<GameObject, int>();
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i] != null) order[all[i].gameObject] = i;
            return order;
        }

        /// <summary>Inserts items before the first existing item that follows them.</summary>
        private void InsertInHierarchyOrder(GameObject root, List<DialogItem> added)
        {
            var order = HierarchyIndex(root);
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
    }
}
