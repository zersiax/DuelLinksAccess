using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Htjson tables in dialogs (KC Cup Points season results): a header row
    /// of cells ("Tournament, Rank, KCC Pts., DP") followed by a list of rows
    /// with the same number of cells. Each cell is a "text" inside a "div",
    /// so the generic scan read every cell as a heading and dropped number-
    /// only cells. Tables are read as one item per row instead:
    /// "Sep.: Rank 6, KCC Pts. 90, DP 61514".
    /// </summary>
    public partial class DialogHandler
    {
        private class HtjsonTable
        {
            public Transform Header;
            public Transform Rows;
            public List<string> Columns;
        }

        /// <summary>
        /// Finds tables under <paramref name="root"/>: an "hl" whose cells all
        /// hold text, whose next active sibling is a "vl" of "hl" rows with
        /// the same cell count.
        /// </summary>
        private static List<HtjsonTable> FindHtjsonTables(GameObject root)
        {
            var tables = new List<HtjsonTable>();
            try
            {
                foreach (var hl in root.GetComponentsInChildren<HorizontalLayoutGroup>(false))
                {
                    var header = hl.transform;
                    if (header.name != "hl") continue;
                    var columns = CellTexts(header);
                    if (columns == null || columns.Count < 2 || columns.Exists(string.IsNullOrEmpty)) continue;

                    var rows = NextActiveSibling(header);
                    if (rows == null || rows.name != "vl") continue;
                    int matching = 0;
                    bool other = false;
                    for (int i = 0; i < rows.childCount; i++)
                    {
                        var row = rows.GetChild(i);
                        if (!row.gameObject.activeInHierarchy) continue;
                        var cells = row.name == "hl" ? CellTexts(row) : null;
                        if (cells != null && cells.Count == columns.Count) matching++;
                        else other = true;
                    }
                    if (matching == 0 || other) continue;
                    tables.Add(new HtjsonTable { Header = header, Rows = rows, Columns = columns });
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dialog] FindHtjsonTables error: {ex.Message}");
            }
            return tables;
        }

        /// <summary>
        /// Texts of the active "div" cells of a row (empty string for an empty
        /// cell), or null when the row has a child that isn't a text cell.
        /// </summary>
        private static List<string> CellTexts(Transform row)
        {
            var cells = new List<string>();
            for (int i = 0; i < row.childCount; i++)
            {
                var cell = row.GetChild(i);
                if (!cell.gameObject.activeInHierarchy) continue;
                if (cell.name != "div") return null;
                if (cell.GetComponentInChildren<Selectable>(false) != null) return null;
                var yta = cell.GetComponentInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false);
                if (yta == null) return null;
                cells.Add(LabelExtractor.StripRichText(yta.text)?.Trim() ?? "");
            }
            return cells;
        }

        private static Transform NextActiveSibling(Transform t)
        {
            var parent = t.parent;
            if (parent == null) return null;
            for (int i = t.GetSiblingIndex() + 1; i < parent.childCount; i++)
            {
                var s = parent.GetChild(i);
                if (s.gameObject.activeInHierarchy) return s;
            }
            return null;
        }

        /// <summary>True for a transform inside a table's header or rows.</summary>
        private static bool IsInTable(Transform t, List<HtjsonTable> tables)
        {
            foreach (var table in tables)
                if (t.IsChildOf(table.Header) || t.IsChildOf(table.Rows)) return true;
            return false;
        }

        /// <summary>
        /// Replaces the items found inside each table (cells read as headings)
        /// with one read-only item per row, at the table's place in the list.
        /// </summary>
        private void AddHtjsonTableRows(GameObject root)
        {
            var tables = FindHtjsonTables(root);
            if (tables.Count == 0) return;
            foreach (var table in tables)
            {
                int insertAt = -1;
                for (int i = _items.Count - 1; i >= 0; i--)
                {
                    var go = _items[i].Go;
                    if (go == null || !IsReadOnly(_items[i])) continue;
                    if (!go.transform.IsChildOf(table.Header) && !go.transform.IsChildOf(table.Rows)) continue;
                    _items.RemoveAt(i);
                    insertAt = i;
                }
                if (insertAt < 0) insertAt = _items.Count;

                var rowItems = new List<DialogItem>();
                for (int r = 0; r < table.Rows.childCount; r++)
                {
                    var row = table.Rows.GetChild(r);
                    if (!row.gameObject.activeInHierarchy) continue;
                    var cells = CellTexts(row);
                    if (cells == null || cells.Count != table.Columns.Count) continue;
                    var values = new List<string>();
                    for (int c = 1; c < cells.Count; c++)
                        if (!string.IsNullOrEmpty(cells[c]))
                            values.Add(Loc.Get("dialog_table_cell", table.Columns[c], cells[c]));
                    string name = string.IsNullOrEmpty(cells[0]) ? table.Columns[0] : cells[0];
                    string label = Loc.Get("dialog_table_row", name,
                        values.Count > 0 ? string.Join(", ", values) : Loc.Get("dialog_table_empty"));
                    rowItems.Add(new DialogItem { Go = row.gameObject, Label = label, Type = ItemType.Text });
                }
                _items.InsertRange(Math.Min(insertAt, _items.Count), rowItems);
                MelonLogger.Msg($"[Dialog] Table: {table.Columns.Count} columns, {rowItems.Count} rows");
            }
        }

        /// <summary>
        /// The HtjsonDialog title bar text (Frame/TitleSet/Label: the player's
        /// name on KC Cup Points results), or null.
        /// </summary>
        private static string HtjsonDialogTitle(GameObject root)
        {
            var label = root.transform.Find("Frame/TitleSet/Label");
            if (label == null || !label.gameObject.activeInHierarchy) return null;
            string t = LabelExtractor.StripRichText(label.GetComponent<Text>()?.text)?.Trim();
            return string.IsNullOrEmpty(t) ? null : t;
        }
    }
}
