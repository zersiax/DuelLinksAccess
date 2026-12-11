using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Htjson page details for the generic screen handler: the guide
    /// character's message (Duel Trials "Tour Guide From the Underworld")
    /// and the Duel Trials challenge rows.
    ///
    /// A challenge row (Task0_N) is one button whose tags ("Duel Quizzes",
    /// "Recommended!") and rule badge sit in a sibling row above it, and
    /// whose reward is an ItemWidget nested inside it with buttons of its
    /// own. The row becomes one item with tags, rule, texts and reward; the
    /// nested reward stops go.
    /// </summary>
    public partial class ScreenButtonHandler
    {
        /// <summary>
        /// Adds the active guide character's full message as the first item
        /// ("Tour Guide From the Underworld: There's a new ..."). The message
        /// types in letter by letter, so it is read from the widget's string
        /// unit, which holds the whole line from the start.
        /// </summary>
        private void AddGuideCharaItem(GameObject root)
        {
            try
            {
                foreach (var guide in root.GetComponentsInChildren<Il2CppYgomGame.Htjson.GuideCharaWidget>(false))
                {
                    if (guide == null || !guide.gameObject.activeInHierarchy) continue;
                    string message = null;
                    try { message = guide.m_strUnit?.getStringAll(); } catch { }
                    if (string.IsNullOrWhiteSpace(message)) message = guide.charaMessage?.text;
                    message = LabelExtractor.StripRichText(message)?.Trim();
                    if (string.IsNullOrEmpty(message)) continue;

                    string name = LabelExtractor.StripRichText(guide.charaName?.text)?.Trim();
                    string label = string.IsNullOrEmpty(name) ? message : Loc.Get("guide_message", name, message);
                    _items.Insert(0, new ScreenItem { Go = guide.gameObject, Label = label, Type = ItemType.Text });
                    return; // one guide per page
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Guide message error: {ex.Message}");
            }
        }

        /// <summary>
        /// Duel Trials: merges each challenge row's tags, rule and reward
        /// into the row item and drops the reward's own stops.
        /// </summary>
        private void RefineDuelTrialsItems()
        {
            var tasks = _items.FindAll(it => it.Go != null && it.Go.name.StartsWith("Task"));
            if (tasks.Count == 0) return;

            foreach (var task in tasks)
            {
                try
                {
                    var tr = task.Go.transform;
                    var parts = new List<string>();

                    // Tags and rule badge: siblings above the row
                    var parent = tr.parent;
                    for (int i = 0; parent != null && i < tr.GetSiblingIndex(); i++)
                    {
                        var sib = parent.GetChild(i);
                        if (!sib.gameObject.activeInHierarchy) continue;
                        foreach (var img in sib.GetComponentsInChildren<Image>(false))
                        {
                            string sprite = img?.sprite?.name;
                            if (sprite == null || !sprite.StartsWith("GUI_T_RuleIcon")) continue;
                            parts.Add(Loc.Get(sprite.EndsWith("_2") ? "skill_tag_rush" : "skill_tag_speed"));
                        }
                        foreach (var t in sib.GetComponentsInChildren<Text>(false))
                        {
                            string v = LabelExtractor.StripRichText(t.text)?.Trim();
                            if (!string.IsNullOrEmpty(v)) parts.Add(v);
                        }
                    }

                    // The row's own texts, outside the reward widget
                    var widget = task.Go.GetComponentInChildren<Il2CppYgomGame.Htjson.ItemWidget>(false);
                    foreach (var t in task.Go.GetComponentsInChildren<Text>(false))
                    {
                        if (widget != null && t.transform.IsChildOf(widget.transform)) continue;
                        string v = LabelExtractor.StripRichText(t.text)?.Trim();
                        if (!string.IsNullOrEmpty(v)) parts.Add(v);
                    }

                    // Reward
                    if (widget != null)
                    {
                        string reward = LabelExtractor.GetLabel(widget.gameObject);
                        if (!string.IsNullOrEmpty(reward)) parts.Add(Loc.Get("trials_reward", reward));
                    }

                    if (parts.Count > 0) task.Label = string.Join(", ", parts);
                }
                catch (Exception ex)
                {
                    MelonLogger.Msg($"[ScreenBtn] Duel Trials row error: {ex.Message}");
                }
            }

            // Drop stops nested inside a row (the reward's buttons)
            _items.RemoveAll(it => it.Go != null && !tasks.Contains(it)
                && tasks.Exists(t => it.Go.transform.IsChildOf(t.Go.transform)));
        }

        /// <summary>True when the content page is the Duel Trials top page.</summary>
        private static bool IsDuelTrialsPage(GameObject root)
        {
            if (root == null || root.name != "HtjsonPage") return false;
            try
            {
                var args = GetTopVc("content")?.Args;
                Il2CppSystem.Object src;
                return args != null && args.TryGetValue("src", out src) && src != null
                    && src.ToString().Contains("DuelChallenge");
            }
            catch { return false; }
        }
    }
}
