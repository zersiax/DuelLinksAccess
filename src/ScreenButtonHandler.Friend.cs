using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Friends screen (GO "Friend", FriendViewController), opened from
    /// Player Info. Its tabs (Friends / Accept / Search) are YgomTabButtons
    /// without a Selectable, so the generic scan found only Home and Back.
    /// This part adds the tabs (selected state, pending-request badge) and
    /// the open panel's text lines ("Your Friends List is currently empty.").
    /// </summary>
    public partial class ScreenButtonHandler
    {
        /// <summary>
        /// Adds the open panel's text lines first, then the footer tabs,
        /// before the header buttons.
        /// </summary>
        private void AddFriendItems(GameObject root)
        {
            try
            {
                LabelDuelistRows();

                // Panels: FriendListContent / FriendAcceprContent / FriendSearchContent.
                // Their description and list title go first.
                var texts = new List<ScreenItem>();
                for (int i = 0; i < root.transform.childCount; i++)
                {
                    var panel = root.transform.GetChild(i);
                    if (!panel.gameObject.activeInHierarchy || !panel.name.StartsWith("Friend")) continue;
                    foreach (var text in panel.GetComponentsInChildren<Text>(false))
                    {
                        if (text.GetComponentInParent<Selectable>() != null) continue;
                        string t = LabelExtractor.StripRichText(text.text)?.Trim();
                        if (string.IsNullOrEmpty(t) || _items.Exists(it => it.Label == t)) continue;
                        if (texts.Exists(it => it.Label == t)) continue;
                        texts.Add(new ScreenItem { Go = text.gameObject, Label = t, Type = ItemType.Text });
                    }
                }
                // The list title (Frame/Header) sits after the rows in the
                // hierarchy but above them on screen; the empty-list note
                // ("Your Friends List is currently empty.") belongs below it.
                int title = texts.FindIndex(it => it.Go.transform.parent?.name == "Header");
                if (title > 1)
                {
                    var t = texts[title];
                    texts.RemoveAt(title);
                    texts.Insert(1, t);
                }
                _items.InsertRange(0, texts);

                var added = new List<ScreenItem>();
                var footer = root.transform.Find("FotterBase");
                if (footer != null)
                {
                    foreach (var tab in footer.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTabButton>(false))
                    {
                        string label = FirstActiveText(tab.gameObject, "Label");
                        if (string.IsNullOrEmpty(label)) continue;
                        string badge = FirstActiveText(tab.gameObject, "BadgeText");
                        if (!string.IsNullOrEmpty(badge))
                            label = Loc.Get("duel_trials_banner_badge", label, badge);
                        added.Add(new ScreenItem
                        {
                            Go = tab.gameObject,
                            Label = tab.isSelected ? Loc.Get("screen_tab_selected", label) : Loc.Get("screen_tab", label),
                            Type = ItemType.Button,
                            Tab = tab
                        });
                    }
                }

                // Header Home / Back stay last
                int insertAt = _items.FindIndex(it => it.Go != null && it.Go.GetComponentInParent<Il2CppYgomGame.Menu.HeaderViewController>() != null);
                _items.InsertRange(insertAt < 0 ? _items.Count : insertAt, added);
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Friend items error: {ex.Message}");
            }
        }

        /// <summary>
        /// Player rows (DuelistWidget): the row reads name, rank, last login
        /// and status ("Atlan, Rookie Rank 1, last login 30d+ ago"); its
        /// buttons name the player ("ACCEPT, Atlan").
        /// </summary>
        private void LabelDuelistRows()
        {
            foreach (var it in _items)
            {
                if (it.Go == null) continue;
                var row = it.Go.GetComponentInParent<Il2CppYgomGame.Htjson.DuelistWidget>();
                if (row == null) continue;
                string name = FirstActiveText(row.gameObject, "NameText");
                if (string.IsNullOrEmpty(name)) continue;
                if (it.Go == row.gameObject)
                {
                    var parts = new List<string> { name };
                    string rank = FirstActiveText(row.gameObject, "RankText");
                    if (!string.IsNullOrEmpty(rank)) parts.Add(rank);
                    string time = FirstActiveText(row.gameObject, "TimeText");
                    if (!string.IsNullOrEmpty(time)) parts.Add(Loc.Get("friend_last_login", time));
                    foreach (var info in new[] { "InfoText", "InfoText2", "Text" })
                    {
                        string v = FirstActiveText(row.gameObject, info);
                        if (!string.IsNullOrEmpty(v) && !parts.Contains(v)) parts.Add(v);
                    }
                    it.Label = string.Join(", ", parts);
                }
                else if (!string.IsNullOrEmpty(it.Label) && !it.Label.Contains(name))
                {
                    it.Label = Loc.Get("friend_row_action", it.Label, name);
                }
            }
        }

        /// <summary>
        /// True while the Friends screen shows no panel yet (the lists load
        /// from the server after the screen opens); the scan retries.
        /// </summary>
        private bool IsAwaitingFriendPanel()
        {
            if (_screenRoot == null || _screenRoot.name != "Friend" || _scanAttempts >= 12) return false;
            for (int i = 0; i < _screenRoot.transform.childCount; i++)
            {
                var panel = _screenRoot.transform.GetChild(i);
                if (panel.gameObject.activeInHierarchy && panel.name.StartsWith("Friend")
                    && panel.GetComponentsInChildren<Text>(false).Length > 0)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Text of the first active Text named <paramref name="name"/> under
        /// <paramref name="go"/>, or null.
        /// </summary>
        private static string FirstActiveText(GameObject go, string name)
        {
            foreach (var t in go.GetComponentsInChildren<Text>(false))
            {
                if (t.gameObject.name != name) continue;
                string v = LabelExtractor.StripRichText(t.text)?.Trim();
                if (!string.IsNullOrEmpty(v)) return v;
            }
            return null;
        }
    }
}
