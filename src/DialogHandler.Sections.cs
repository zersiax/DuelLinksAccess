using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Plain Unity UI dialogs built of captioned sections: the deck editor's
    /// MENU (DeckMenuDialogViewController: "Deck Share" / Copy URL, "Sample
    /// Draw" / Try sample draw, "Foil Rarity" / Change Settings) and the
    /// card Detailed Filter (FilterSettingViewController: "Card Type" /
    /// Normal, Effect, ...).
    ///
    /// Section captions are texts named "Label" outside every control; they
    /// become headings. The generic reader would otherwise read the whole
    /// dialog as one intro text and list the controls without their section
    /// or their state.
    /// </summary>
    public partial class DialogHandler
    {
        /// <summary>
        /// True for a dialog whose texts all belong to headings or controls:
        /// only its title is read as dialog text.
        /// </summary>
        private static bool IsSectionedDialog(GameObject root)
        {
            if (root == null) return false;
            try
            {
                return root.GetComponent<Il2CppYgomGame.Deck.DeckMenuDialogViewController>() != null
                    || root.GetComponent<Il2CppYgomGame.Deck.FilterSettingViewController>() != null;
            }
            catch { return false; }
        }

        /// <summary>
        /// True for a dialog read by <see cref="RefineSectionedDialog"/>:
        /// the sectioned dialogs and the foil order dialog (SelKira), whose
        /// rows carry their new place in the order.
        /// </summary>
        private static bool IsRefinedDialog(GameObject root)
        {
            if (IsSectionedDialog(root)) return true;
            // Copy Deck: two radio options, read as checked / not checked.
            try
            {
                return root != null
                    && (root.GetComponent<Il2CppYgomGame.Deck.SelKiraViewController>() != null
                        || root.GetComponent<Il2CppYgomGame.Deck.DeckCopyDialogViewController>() != null);
            }
            catch { return false; }
        }

        /// <summary>
        /// Labels the controls of a sectioned dialog with their state and
        /// details, and (on a fresh scan) inserts the section headings.
        /// </summary>
        private void RefineSectionedDialog(GameObject root, bool insertHeadings = true)
        {
            if (!IsRefinedDialog(root)) return;
            try
            {
                foreach (var it in _items)
                {
                    if (it.Tab != null || it.Type == ItemType.Header || !LabelExtractor.IsAlive(it.Go)) continue;
                    string label = SectionedControlLabel(it.Go);
                    if (!string.IsNullOrEmpty(label)) it.Label = label;
                }
                if (insertHeadings) InsertSectionHeadings(root);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] RefineSectionedDialog error: {ex.Message}");
            }
        }

        /// <summary>
        /// One control's label: filter checkbox "Effect, checked"; ATK / DEF
        /// range fields "ATK minimum, 1000"; buttons "Try sample draw, You
        /// can draw extra cards ..." with the section's other texts.
        /// </summary>
        private static string SectionedControlLabel(GameObject go)
        {
            var filterItem = go.GetComponent<Il2CppYgomGame.Deck.FilterSettingItem>();
            if (filterItem != null)
            {
                string name = LabelExtractor.StripRichText(filterItem.label?.text)?.Trim();
                if (string.IsNullOrEmpty(name)) return null;
                return Loc.Get(filterItem.IsSelected ? "filter_item_checked" : "filter_item_unchecked", name);
            }

            // Foil order row: "Prismatic, 2" once placed, "Prismatic, not
            // placed yet" while a new order is being picked.
            var kira = go.GetComponentInParent<Il2CppYgomGame.Deck.SelKiraItem>();
            if (kira != null)
            {
                // krName reads "2. Prismatic": the place it had when the dialog opened.
                string name = System.Text.RegularExpressions.Regex.Replace(
                    LabelExtractor.StripRichText(kira.krName?.text)?.Trim() ?? "", @"^\d+\.\s*", "");
                string order = LabelExtractor.StripRichText(kira.order?.text)?.Trim();
                if (string.IsNullOrEmpty(name)) return null;
                return string.IsNullOrEmpty(order) || kira.order == null || !kira.order.gameObject.activeInHierarchy
                    ? Loc.Get("selkira_unplaced", name)
                    : Loc.Get("selkira_placed", name, order);
            }

            var field = go.GetComponent<InputField>();
            if (field != null)
            {
                string key = go.name switch
                {
                    "AtkMin" => "filter_atk_min",
                    "AtkMax" => "filter_atk_max",
                    "DefMin" => "filter_def_min",
                    "DefMax" => "filter_def_max",
                    _ => null
                };
                if (key == null) return null;
                string value = string.IsNullOrEmpty(field.text) ? Loc.Get("text_entry_empty") : field.text;
                return Loc.Get("dialog_field", Loc.Get(key), value);
            }

            var toggle = go.GetComponent<Toggle>();
            if (toggle != null)
            {
                // Checkbox ("Replace cards according to the foil priority
                // setting."): its text plus its state.
                string text = JoinTexts(go.transform, null);
                return string.IsNullOrEmpty(text) ? null
                    : Loc.Get(toggle.isOn ? "filter_item_checked" : "filter_item_unchecked", text);
            }
            string own = JoinTexts(go.transform, null);
            if (string.IsNullOrEmpty(own)) return null;
            // MENU sections: XxxObj { ButtonBase { Button }, InfoBase { Info } }
            var parent = go.transform.parent;
            if (parent != null && parent.name == "ButtonBase" && parent.parent != null
                && parent.parent.name.EndsWith("Obj"))
                parent = parent.parent;
            string details = parent != null ? SectionDetails(parent, go) : null;
            return string.IsNullOrEmpty(details) ? own : own + ", " + details;
        }

        /// <summary>
        /// Texts beside a control in its own container that belong to no
        /// control and are not a caption ("You can draw extra cards ...",
        /// "Current Settings: ①Chronicle Card ..."). Null when none.
        /// </summary>
        private static string SectionDetails(Transform container, GameObject control)
        {
            var parts = new List<string>();
            foreach (var t in container.GetComponentsInChildren<Text>(false))
            {
                if (t == null || !t.enabled || t.gameObject.name == "Label") continue;
                if (t.transform.IsChildOf(control.transform)) continue;
                if (t.GetComponentInParent<Selectable>() != null) continue;
                // "：①Chronicle Card\n：②Prismatic" (one line per entry)
                // continues the caption before it ("Current Settings").
                var lines = new List<string>();
                foreach (var line in (LabelExtractor.StripRichText(t.text) ?? "").Split('\n'))
                {
                    string l = line.Trim().TrimStart(':', '：').Trim();
                    if (l.Length > 0) lines.Add(l);
                }
                if (lines.Count == 0) continue;
                string v = string.Join(", ", lines);
                string raw = t.text.TrimStart();
                if ((raw.StartsWith(":") || raw.StartsWith("：")) && parts.Count > 0)
                    parts[parts.Count - 1] += ": " + v;
                else parts.Add(v);
            }
            return parts.Count > 0 ? string.Join(", ", parts) : null;
        }

        /// <summary>
        /// Adds each section caption (a "Label" text outside every control
        /// and tab) as a heading before the section's first control.
        /// </summary>
        private void InsertSectionHeadings(GameObject root)
        {
            var headings = new List<DialogItem>();
            foreach (var t in root.GetComponentsInChildren<Text>(false))
            {
                if (t == null || !t.enabled || t.gameObject.name != "Label") continue;
                if (t.GetComponentInParent<Selectable>() != null) continue;
                if (t.GetComponentInParent<Il2CppYgomSystem.UI.YgomTabButton>() != null) continue;
                if (IsRepresented(t.gameObject)) continue;
                string v = Clean(t.text);
                if (string.IsNullOrEmpty(v)) continue;
                headings.Add(new DialogItem { Go = t.gameObject, Label = v, Type = ItemType.Header });
            }
            if (headings.Count > 0) InsertInHierarchyOrder(root, headings);
        }

        /// <summary>
        /// The dialog's title text (first active text named "TitleText"),
        /// or null.
        /// </summary>
        private static string DialogTitleText(GameObject root)
        {
            if (root == null) return null;
            foreach (var t in root.GetComponentsInChildren<Text>(false))
            {
                if (t == null || t.gameObject.name != "TitleText") continue;
                string v = Clean(t.text);
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return null;
        }
    }
}
