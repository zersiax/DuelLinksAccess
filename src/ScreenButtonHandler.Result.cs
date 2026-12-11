using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppYgomGame.Htjson;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Post-duel result pages (ResultBasePage, ReplayResult): character level
    /// and EXP, then assessment, score and rewards.
    ///
    /// The pages count up and fade in for several seconds, and NEXT swaps the
    /// content in place without a screen change. So the page is watched:
    /// once its content has stopped changing, whatever was not read yet is
    /// read, and the item list is refreshed.
    /// </summary>
    public partial class ScreenButtonHandler
    {
        private const float ResultPollInterval = 0.5f;

        private float _nextResultPoll;
        // Content at the previous poll; equal twice in a row means settled
        private string _resultSeen;
        private string _resultRead;
        private readonly HashSet<string> _resultReadParts = new();

        private static bool IsResultPage(GameObject root) =>
            root != null && (root.name == "ResultBasePage" || root.name == "ReplayResult");

        private void ResetResultPage()
        {
            _nextResultPoll = 0f;
            _resultSeen = null;
            _resultRead = null;
            _resultReadParts.Clear();
        }

        /// <summary>Reads what is new on the result page once it has settled.</summary>
        private void PollResultPage()
        {
            if (!IsResultPage(_screenRoot) || !_screenRoot.activeInHierarchy
                || Time.unscaledTime < _nextResultPoll) return;
            _nextResultPoll = Time.unscaledTime + ResultPollInterval;

            var parts = ScanResultScreen(_screenRoot);
            string content = string.Join("\n", parts) + "\n"
                + string.Join("\n", _items.Select(it => it.Label));
            if (content != _resultSeen)
            {
                _resultSeen = content;
                return;
            }
            if (content == _resultRead) return;
            _resultRead = content;
            _textMode = _items.Count == 0;

            var fresh = parts.Where(part => !_resultReadParts.Contains(part)).ToList();
            _resultReadParts.Clear();
            _resultReadParts.UnionWith(parts);

            DebugLogger.Log(LogCategory.Handler, "ScreenBtn",
                $"Result page: {string.Join(". ", parts)} "
                + $"items=[{string.Join("; ", _items.Select(it => it.Label))}]");
            // The page layout is only known from dumps; keep one per page
            if (DiagnosticPolicy.ShouldCollect(Main.DebugMode))
            {
                ReadResultArgs(dump: true);
                HierarchyDumper.DumpCurrentScreen(silent: true);
            }

            if (fresh.Count > 0) ScreenReader.SayQueued(string.Join(". ", fresh));
            if (_items.Count > 0) AnnounceCurrentItem(queued: true);
        }

        /// <summary>
        /// Adds the rewards on the page: items ("Gem ×5") and cards are drawn
        /// as pictures, but their widgets know what they show. They follow
        /// the buttons, so Enter still advances. Returns the sentence for the
        /// announcement.
        ///
        /// The level page also draws the rewards of every character level. Of
        /// those only the next one matters here: it is read out, not listed.
        /// </summary>
        private string AddResultRewards(GameObject root)
        {
            var obtained = new List<string>();
            string next = null;
            try
            {
                var widgets = new List<Component>();
                foreach (var item in root.GetComponentsInChildren<ItemWidget>(false))
                    widgets.Add(item);
                foreach (var card in root.GetComponentsInChildren<CardWidget>(false))
                    widgets.Add(card);

                foreach (var widget in widgets)
                {
                    if (widget == null || !widget.gameObject.activeInHierarchy) continue;
                    bool isLevelReward = FindLevelReward(widget.transform, root.transform,
                        out string level, out bool isNext);
                    if (isLevelReward && !isNext) continue;

                    string label = LabelExtractor.GetLabel(widget.gameObject);
                    if (string.IsNullOrWhiteSpace(label)) continue;
                    if (isLevelReward)
                    {
                        next = Loc.Get("result_next_reward", level, label);
                        continue;
                    }

                    obtained.Add(label);
                    _items.Add(new ScreenItem
                    {
                        Go = widget.gameObject,
                        Label = label,
                        Type = ItemType.Text
                    });
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[ScreenBtn] Result rewards error: {ex.Message}");
            }

            var sentences = new List<string>();
            if (obtained.Count > 0)
                sentences.Add(Loc.Get("result_rewards", string.Join(", ", obtained)));
            if (next != null) sentences.Add(next);
            return sentences.Count > 0 ? string.Join(". ", sentences) : null;
        }

        /// <summary>
        /// Whether the widget belongs to a row of the level reward list
        /// ("Lvl: 6", plus "Next" on the next one to reach). The row is the
        /// nearest ancestor with exactly one level text; more than one means
        /// the whole list was reached.
        /// </summary>
        private static bool FindLevelReward(Transform widget, Transform root,
            out string level, out bool isNext)
        {
            const int maxDepth = 5;
            const string levelPrefix = "Lvl:";
            level = null;
            isNext = false;

            var t = widget.parent;
            for (int depth = 0; t != null && t != root && depth < maxDepth; depth++, t = t.parent)
            {
                int count = 0;
                foreach (var text in t.GetComponentsInChildren<Text>(false))
                {
                    string value = LabelExtractor.NormalizeWhitespace(
                        LabelExtractor.StripRichText(text.text));
                    if (value == "Next") isNext = true;
                    if (!value.StartsWith(levelPrefix)) continue;
                    level = value.Substring(levelPrefix.Length).Trim();
                    count++;
                }
                if (count > 0) return count == 1;
                isNext = false;
            }
            return false;
        }
    }
}
