using System;
using System.Collections.Generic;
using Il2CppYgomGame.Htjson;
using Il2CppYgomGame.Utility;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// Remembers which item each Htjson <see cref="ItemWidget"/> shows.
    ///
    /// ItemWidget (gift box rows, login-bonus cells, bonus stamps, reward
    /// lists) draws the item only as an icon sprite: the name text
    /// (NameText) stays inactive and the widget keeps no item id field.
    /// The id only exists in the Htjson dictionary handed to
    /// ItemWidget.SetItem, so a Harmony postfix on SetItem records it here,
    /// keyed by the widget's instance id. Labels resolve the name live from
    /// the recorded id through the game's own ItemUtil.GetName.
    /// </summary>
    public static class ItemWidgetRegistry
    {
        // Widgets come and go with every Htjson page; cap the table so
        // destroyed widgets never accumulate. Overflow simply clears it —
        // live widgets re-record on their next SetItem.
        private const int MaxEntries = 1024;

        private static readonly Dictionary<int, Il2CppSystem.Object> _itemIds = new();

        /// <summary>
        /// Records the "iid" entry of an ItemWidget.SetItem dictionary.
        /// Called from the Harmony postfix; never throws.
        /// </summary>
        public static void Record(ItemWidget widget,
            Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> dic)
        {
            try
            {
                if (widget == null || dic == null) return;
                if (!dic.TryGetValue("iid", out Il2CppSystem.Object iid) || iid == null) return;

                if (_itemIds.Count >= MaxEntries) _itemIds.Clear();
                _itemIds[widget.GetInstanceID()] = iid;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ItemWidget", $"Record failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Returns the display name of the item a widget shows, or null when
        /// the widget was never recorded or the game has no name for the id.
        /// </summary>
        public static string GetItemName(ItemWidget widget)
        {
            if (widget == null) return null;
            if (!_itemIds.TryGetValue(widget.GetInstanceID(), out var iid) || iid == null) return null;

            try
            {
                string name = ItemUtil.GetName(new ItemUtil.ItemID(iid));
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "ItemWidget", $"GetName failed: {ex.Message}");
                return null;
            }
        }

        // Deepest selectable seen under an ItemWidget: item/ButtonSet/Frame/Icon
        // (reward dialogs put a Button on the icon itself).
        private const int MaxWidgetDepth = 3;

        /// <summary>
        /// Finds the ItemWidget a selectable belongs to: the widget's own
        /// GameObject, its frame / text button (ButtonSet / TextArea), or a
        /// selectable inside the frame (the icon in reward dialogs). The row's
        /// small info button is deliberately excluded.
        /// </summary>
        public static ItemWidget FindOwningWidget(GameObject go)
        {
            if (go == null) return null;
            try
            {
                var own = go.GetComponent<ItemWidget>();
                if (own != null) return own;
                if (go.name == "InfoButton") return null;

                var t = go.transform.parent;
                for (int depth = 0; t != null && depth < MaxWidgetDepth; depth++, t = t.parent)
                {
                    var widget = t.GetComponent<ItemWidget>();
                    if (widget == null) continue;
                    if (IsWithin(widget.frameButton, go) || IsWithin(widget.textButton, go))
                        return widget;
                    return null;
                }
            }
            catch { }
            return null;
        }

        private static bool IsWithin(UnityEngine.UI.Button button, GameObject go)
        {
            return button != null && go.transform.IsChildOf(button.transform);
        }
    }
}
