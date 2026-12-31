using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Centralized label extraction for UI elements across all handlers.
    /// Tries multiple strategies to find meaningful text for buttons, sliders,
    /// and other interactive elements. Used by ScreenButtonHandler and DialogHandler.
    /// </summary>
    public static class LabelExtractor
    {
        #region Public Methods

        /// <summary>
        /// Extracts a human-readable label for a UI element.
        /// Tries multiple strategies in priority order, falling back to
        /// a cleaned-up GameObject name if no text is found.
        /// </summary>
        public static string GetLabel(GameObject go)
        {
            if (go == null) return "Button";

            string result;

            // 0. SkillSelectItem2 — skill selection list with owned/locked status
            result = TrySkillSelectItem(go);
            if (result != null) return result;

            // 0a. Htjson ItemWidget rows (gifts, login bonus, stamps, rewards):
            //     the item itself is only an icon — name it from its item id
            result = TryItemWidget(go);
            if (result != null) return result;

            // 0b. Htjson CardWidget — card picture, name it from its card id
            result = TryCardWidget(go);
            if (result != null) return result;

            // 0c. Htjson SeekWidget page arrows — icon-only buttons
            result = TrySeekButton(go);
            if (result != null) return result;
            result = TryPagerArrow(go);
            if (result != null) return result;
            result = TryScenePlayButton(go);
            if (result != null) return result;

            // 0d. Banner menus (Duel Studio) — logo art only, name by banner id
            result = TryListMenuBanner(go);
            if (result != null) return result;

            // 0e. Speed / Rush switch on Htjson pages — sprite only
            result = TryRuleButton(go);
            if (result != null) return result;

            // 0f. Decklists recipe panel — title, skill, completion, date
            result = TryDeckRecipeItem(go);
            if (result != null) return result;

            // 0g. Customization sleeves / mats — picture only, id in texture
            result = TryCustomizeAccessory(go);
            if (result != null) return result;

            // 0h. World banner with only a series logo (Scene Album)
            result = TrySeriesLogoButton(go);
            if (result != null) return result;

            // 0i. Scene Album scene — title, category, lock and gold price
            result = TryAlbumScene(go);
            if (result != null) return result;

            // 0j. Row with a Speed / Rush badge beside it (KC Report)
            result = TryRuleBadgeRow(go);
            if (result != null) return result;

            // 0k. PvP Arena mode banners and their deck buttons
            result = TryPvpBanner(go);
            if (result != null) return result;

            // 0l. Pre-duel screen: deck panel and the Alt Style missions icon
            result = TryHomeDeckPanel(go);
            if (result != null) return result;
            if (go.transform.parent != null && go.transform.parent.name.StartsWith("ASMissionButton"))
                return Loc.Get("alt_style_missions");

            // 1. YgomButton.textLabel — explicit text reference on the button
            result = TryYgomButtonTextLabel(go);
            if (result != null) return result;

            // 2. ButtonWidget — Htjson system buttons with labelText/label fields
            result = TryButtonWidget(go);
            if (result != null) return result;

            // 3. PullDown entries — image-based entries need special handling
            result = TryPullDownEntry(go);
            if (result != null) return result;

            // 4. ShortCutPanel BG buttons — image-only, identify via panel dictionary
            result = TryShortCutPanelButton(go);
            if (result != null) return result;

            // 5. Duel Trials quiz banners — image-only, label from ClientWork data
            result = TryDuelTrialsBanner(go);
            if (result != null) return result;

            // 5b. Text-less "i" icon button (pack / item details)
            result = TryInfoIconButton(go);
            if (result != null) return result;

            // 6. HtjsonNode replaceParam — Htjson pages store content in dictionaries
            result = TryHtjsonNodeData(go);
            if (result != null) return result;

            // 7. Child YgomTextAccessor components (own text takes priority over sibling lookup)
            result = TryChildYgomTextAccessors(go);
            if (result != null) return result;

            // 8. Child Unity Text components
            result = TryChildUnityText(go);
            if (result != null) return result;

            // 9. ButtonSet → sibling TextArea association (only when the button
            //    has no text of its own, and never borrowing from a peer button)
            result = TryButtonSetSiblingText(go);
            if (result != null) return result;

            // 10. Parent/sibling text — button may have its label nearby
            result = TryParentSiblingText(go);
            if (result != null) return result;

            // 10b. Text-less image directly on an Htjson page — the page's
            //      "tap to continue" target (campaign notices, stamp NEXT)
            result = TryPageTapTarget(go);
            if (result != null) return result;

            // 11. Cleaned-up GO name as last resort
            return CleanGoName(go.name);
        }

        /// <summary>
        /// Text-only label lookup for world objects (e.g. map billboards):
        /// checks child text components but never falls back to the
        /// GameObject name. Returns null when the hierarchy carries no
        /// readable text, so callers can apply their own fallback.
        /// </summary>
        public static string GetChildText(GameObject go)
        {
            if (go == null) return null;

            string result = TryChildYgomTextAccessors(go);
            if (result != null) return result;

            return TryChildUnityText(go);
        }

        /// <summary>
        /// Extracts a label for a slider by checking parent context for text.
        /// </summary>
        public static string GetSliderLabel(Slider slider)
        {
            try
            {
                var parent = slider.transform.parent;
                if (parent != null)
                {
                    // Try YgomTextAccessor in parent's children
                    try
                    {
                        var ytas = parent.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(true);
                        if (ytas != null)
                        {
                            foreach (var t in ytas)
                            {
                                if (t == null) continue;
                                string txt = StripRichText(t.text);
                                if (IsValidLabel(txt))
                                    return txt;
                            }
                        }
                    }
                    catch { }

                    // Try Unity Text in parent's children
                    try
                    {
                        var texts = parent.GetComponentsInChildren<Text>(true);
                        if (texts != null)
                        {
                            foreach (var t in texts)
                            {
                                if (t == null) continue;
                                string txt = StripRichText(t.text);
                                if (IsValidLabel(txt))
                                    return txt;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            int val = Mathf.RoundToInt(slider.value);
            return Loc.Get("screen_slider", val);
        }

        /// <summary>
        /// Resolves a character id to a display name via the CharaUtil
        /// resolver chain (series-qualified name preferred). Null when the
        /// id is unset or no resolver knows it.
        /// </summary>
        public static string ResolveCharaName(int cid)
        {
            if (cid <= 0) return null;
            foreach (var resolver in new System.Func<int, string>[]
            {
                Il2CppYgomGame.Utility.CharaUtil.GetNameWithSeries,
                Il2CppYgomGame.Utility.CharaUtil.GetNameAndSeries,
                Il2CppYgomGame.Utility.CharaUtil.GetName
            })
            {
                try
                {
                    string v = resolver(cid);
                    if (!string.IsNullOrWhiteSpace(v)) return v;
                }
                catch { }
            }
            return null;
        }

        /// <summary>
        /// Joins text parts into one announcement, adding ". " only after a
        /// part that doesn't already end a sentence (was "replay(s).. You").
        /// </summary>
        public static string JoinSentences(System.Collections.Generic.IEnumerable<string> parts)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var raw in parts)
            {
                string p = raw?.Trim();
                if (string.IsNullOrEmpty(p)) continue;
                if (sb.Length > 0)
                {
                    char last = sb[sb.Length - 1];
                    sb.Append(last == '.' || last == '!' || last == '?' || last == ':' ? " " : ". ");
                }
                sb.Append(p);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Strips Unity rich text tags from a string.
        /// </summary>
        public static string StripRichText(string text)
        {
            return SpeechTextFormatter.StripRichText(text);
        }

        /// <summary>
        /// Collapses all whitespace runs (spaces, newlines) to single spaces
        /// and trims. Used to compare text that different UI elements render
        /// with different line breaks (e.g. dialog vs scenario message window).
        /// </summary>
        public static string NormalizeWhitespace(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            return string.Join(" ", text.Split(
                (char[])null, System.StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// True when two already-normalized texts are the same line rendered
        /// by different UI surfaces: equal, or one contains the other. Both
        /// must be at least 8 chars so short labels can't false-positive.
        /// </summary>
        public static bool NormalizedOverlap(string normA, string normB)
        {
            if (string.IsNullOrEmpty(normA) || normA.Length < 8) return false;
            if (string.IsNullOrEmpty(normB) || normB.Length < 8) return false;
            return normA == normB
                || normA.Contains(normB)
                || normB.Contains(normA);
        }

        /// <summary>
        /// Cleans a GameObject name for use as a fallback label.
        /// Removes common suffixes, splits CamelCase, filters known junk names.
        /// </summary>
        public static string CleanGoName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Button";

            // Remove (Clone) suffix
            if (name.EndsWith("(Clone)"))
                name = name.Substring(0, name.Length - 7).TrimEnd();

            // Known junk names that should not be announced
            if (_junkNames.Contains(name))
                return "Button";

            // Remove common suffixes to get a meaningful core name
            foreach (var suffix in _nameSuffixes)
            {
                if (name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length)
                {
                    name = name.Substring(0, name.Length - suffix.Length);
                    break;
                }
            }

            // Insert spaces before uppercase (CamelCase -> words)
            // Keep consecutive uppercase together (LP stays LP)
            name = CamelCaseRegex.Replace(name, " ");
            name = AcronymRegex.Replace(name, " ");

            return name.Trim();
        }

        /// <summary>
        /// Returns true if the string contains Japanese characters (Hiragana,
        /// Katakana, or CJK ideographs). Some game labels are hardcoded JP
        /// regardless of game language; non-JP TTS voices skip or garble them,
        /// so callers should fall back to a cleaned GO name or Loc string.
        /// </summary>
        public static bool ContainsJapanese(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (char c in s)
            {
                if ((c >= '぀' && c <= 'ヿ')     // Hiragana + Katakana
                    || (c >= '一' && c <= '鿿')  // CJK Unified Ideographs
                    || (c >= '㐀' && c <= '䶿')) // CJK Extension A
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Checks if a string is a valid, meaningful label.
        /// Rejects null, empty, all-digit, and too-short strings.
        /// </summary>
        public static bool IsValidLabel(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (text.Length < 2) return false;
            if (text.All(char.IsDigit)) return false;
            return true;
        }

        /// <summary>
        /// Checks if a GameObject reference is still alive (not destroyed).
        /// IL2CPP objects can become invalid when the underlying Unity object is destroyed.
        /// </summary>
        public static bool IsAlive(GameObject go)
        {
            try
            {
                if (go == null) return false;
                // Accessing .name forces IL2CPP to validate the pointer
                _ = go.name;
                return true;
            }
            catch
            {
                return false;
            }
        }

        #endregion

        #region Private Fields

        private static readonly Regex CamelCaseRegex = new(@"(?<=[a-z])(?=[A-Z])", RegexOptions.Compiled);
        private static readonly Regex AcronymRegex = new(@"(?<=[A-Z])(?=[A-Z][a-z])", RegexOptions.Compiled);

        private static readonly string[] _nameSuffixes = { "Button", "Btn", "Set", "Widget" };

        /// <summary>
        /// GO names that are never useful as labels. Returns generic "Button" instead.
        /// </summary>
        private static readonly HashSet<string> _junkNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "ButtonSet", "Icon", "Crst", "dummybutton", "switch",
            "YgomButton", "Button", "Btn", "BtnBase", "btn",
            "PullDownEntry", "PullDown",
            "Image", "RawImage", "Container", "Root", "Base",
            "Panel", "Content", "Viewport", "Frame",
            "vl", "hl", "div", "img"
        };

        #endregion

        #region Extraction Strategies

        /// <summary>
        /// Strategy 0: SkillSelectItem2 — annotates skill name with owned/locked/new status.
        /// </summary>
        private static string TrySkillSelectItem(GameObject go)
        {
            try
            {
                var skillItem = go.GetComponent<Il2CppYgomGame.Deck.SkillSelectItem2>();
                if (skillItem == null) return null;

                var nameText = skillItem.skillName;
                string name = nameText?.text;
                if (string.IsNullOrEmpty(name)) return null;

                // Check if skill is locked by comparing text color to ngColor
                bool isLocked = false;
                try
                {
                    var currentColor = nameText.color;
                    var ngColor = skillItem.ngColor;
                    // Colors match (within tolerance) = locked
                    isLocked = Math.Abs(currentColor.r - ngColor.r) < 0.1f
                        && Math.Abs(currentColor.g - ngColor.g) < 0.1f
                        && Math.Abs(currentColor.b - ngColor.b) < 0.1f;
                }
                catch { }

                // Check for NEW badge
                bool isNew = false;
                try { isNew = skillItem.isNew; }
                catch { }

                // Check if currently set
                bool isSet = false;
                try { isSet = skillItem.nowInSet?.activeSelf == true; }
                catch { }

                if (isLocked)
                    return name + ", locked";
                else if (isSet)
                    return isNew ? name + ", currently set, new" : name + ", currently set";
                else if (isNew)
                    return name + ", new";
                else
                    return name;
            }
            catch { return null; }
        }

        /// <summary>
        /// Strategy 1: YgomButton.textLabel — the button's explicit text reference.
        /// </summary>
        private static string TryYgomButtonTextLabel(GameObject go)
        {
            try
            {
                var ygomBtn = go.GetComponent<Il2CppYgomSystem.UI.YgomButton>();
                if (ygomBtn == null || ygomBtn.textLabel == null) return null;

                // textLabel is a Graphic — try Text component on it
                var textComp = ygomBtn.textLabel.GetComponent<Text>();
                if (textComp != null)
                {
                    string t = StripRichText(textComp.text);
                    if (IsValidLabel(t)) return t;
                }

                // Try YgomTextAccessor on the textLabel
                var ytaComp = ygomBtn.textLabel.GetComponent<Il2CppYgomSystem.UI.YgomTextAccessor>();
                if (ytaComp != null)
                {
                    string t = StripRichText(ytaComp.text);
                    if (IsValidLabel(t)) return t;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Strategy 2: ButtonWidget — Htjson system buttons.
        /// Checks the GO itself and up to 2 parent levels, since ButtonWidget
        /// often lives on a parent container above the Selectable.
        /// </summary>
        private static string TryButtonWidget(GameObject go)
        {
            try
            {
                var current = go.transform;
                int depth = 0;
                while (current != null && depth < 3)
                {
                    var bw = current.GetComponent<Il2CppYgomSystem.Htjson.ButtonWidget>();
                    if (bw != null)
                    {
                        // Priority 1: labelText (direct Text reference)
                        try
                        {
                            if (bw.labelText != null)
                            {
                                string t = StripRichText(bw.labelText.text);
                                if (IsValidLabel(t)) return t;
                            }
                        }
                        catch { }

                        // Priority 2: label string field
                        try
                        {
                            string t = bw.label;
                            if (IsValidLabel(t)) return t;
                        }
                        catch { }

                        // Priority 3: toggleLabel string field
                        try
                        {
                            string t = bw.toggleLabel;
                            if (IsValidLabel(t)) return t;
                        }
                        catch { }

                        // Found a ButtonWidget but no text — stop searching parents
                        break;
                    }
                    current = current.parent;
                    depth++;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Strategy 3: PullDown entry — entries are often image-based with no visible text.
        /// Reads the entry label from the PullDownViewController's Args "entrys" string array,
        /// falling back to child Text components and then numbered position.
        /// </summary>
        private static string TryPullDownEntry(GameObject go)
        {
            if (go == null || !go.name.Contains("PullDownEntry")) return null;
            string label = PullDownEntryText(go);
            return label == null ? null : label + PullDownCheckSuffix(go);
        }

        /// <summary>
        /// ", selected" when a PullDown entry shows the check mark beside the
        /// current choice, otherwise empty.
        /// </summary>
        private static string PullDownCheckSuffix(GameObject go)
        {
            if (go == null || !go.name.Contains("PullDownEntry")) return "";
            var check = go.transform.Find("Check");
            return check != null && check.gameObject.activeSelf
                ? ", " + Loc.Get("label_selected") : "";
        }

        private static string PullDownEntryText(GameObject go)
        {
            try
            {
                // Visible text in order: "Reward Multiplier" ":" " x 1" in one
                // row, then the cost line with item icons.
                string composed = ComposePullDownEntry(go);
                if (composed != null) return composed;

                // Try ALL Text components regardless of active state first
                var allTexts = go.GetComponentsInChildren<Text>(true);
                if (allTexts != null)
                {
                    foreach (var text in allTexts)
                    {
                        if (text == null) continue;
                        string t = StripRichText(text.text);
                        if (IsValidLabel(t)) return t;
                    }
                }

                // Get the parent PullDownViewController
                var pullDownVc = go.GetComponentInParent<Il2CppYgomGame.Menu.PullDownViewController>();
                if (pullDownVc == null) return null;

                // Find this entry's index in the entrys GO array
                var entryGOs = pullDownVc.entrys;
                int entryIndex = -1;
                if (entryGOs != null)
                {
                    for (int i = 0; i < entryGOs.Length; i++)
                    {
                        try
                        {
                            if (entryGOs[i] != null && entryGOs[i] == go)
                            {
                                entryIndex = i;
                                break;
                            }
                        }
                        catch { }
                    }
                }

                // Read the "entrys" string array from ViewController.Args
                if (entryIndex >= 0)
                {
                    try
                    {
                        var args = pullDownVc.Args;
                        if (args != null)
                        {
                            Il2CppSystem.Object entrysObj;
                            if (args.TryGetValue("entrys", out entrysObj) && entrysObj != null)
                            {
                                string label = ExtractStringFromArray(entrysObj, entryIndex);
                                if (IsValidLabel(label))
                                {
                                    DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                        $"PullDown entry {entryIndex}: \"{label}\" (from Args)");
                                    // Gate world picker entries are logos named
                                    // by series code ("DM", "DSOD")
                                    return HomeHandler.FriendlySeriesName(label);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        DebugLogger.Log(LogCategory.Handler, "LabelEx",
                            $"PullDown Args read error: {ex.Message}");
                    }

                    // Numbered fallback
                    return $"Entry {entryIndex + 1}";
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Strategy 4: Search children for YgomTextAccessor components.
        /// <summary>
        /// Label of a PullDown entry from its visible texts. Texts sharing a
        /// horizontal row are joined ("Reward Multiplier: x 1"); "□" icon
        /// placeholders become item names ("Gate Key ×40"). Null when the
        /// entry shows no text.
        /// </summary>
        private static string ComposePullDownEntry(GameObject go)
        {
            var parts = new List<string>();
            Transform lastParent = null;
            foreach (var text in go.GetComponentsInChildren<Text>(false))
            {
                if (text == null || !text.enabled) continue;
                string s = DescribeIconText(text)?.Trim();
                if (string.IsNullOrEmpty(s)) continue;
                var parent = text.transform.parent;
                bool sameRow = parts.Count > 0 && parent == lastParent
                    && parent != null && parent.GetComponent<HorizontalLayoutGroup>() != null;
                if (sameRow)
                    parts[parts.Count - 1] += (s == ":" ? "" : " ") + s;
                else
                    parts.Add(s);
                lastParent = parent;
            }
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        /// <summary>
        /// True for a PullDown entry that shows nothing (no text, no icon):
        /// the game leaves a blank template row above some lists.
        /// </summary>
        public static bool IsBlankPullDownEntry(GameObject go)
        {
            try
            {
                if (go == null || !go.name.Contains("PullDownEntry")) return false;
                foreach (var text in go.GetComponentsInChildren<Text>(false))
                    if (text != null && text.enabled && !string.IsNullOrWhiteSpace(StripRichText(text.text)))
                        return false;
                foreach (var img in go.GetComponentsInChildren<Image>(false))
                {
                    if (img == null || img.gameObject == go || !img.enabled || img.sprite == null) continue;
                    string n = img.gameObject.name;
                    if (n == "LineImage" || n == "Check") continue;
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Item name for an item icon sprite: "ItemA0100" is item id 100.
        /// Null when the sprite is not an item icon or the id is unknown.
        /// </summary>
        public static string ItemNameFromSprite(string sprite)
        {
            if (string.IsNullOrEmpty(sprite) || !sprite.StartsWith("ItemA")) return null;
            if (!int.TryParse(sprite.Substring(5), out int iid) || iid <= 0) return null;
            try
            {
                string name = StripRichText(Il2CppYgomGame.Utility.ItemUtil.GetName(iid))?.Trim();
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch { return null; }
        }

        /// <summary>
        /// Text with "□" icon placeholders (the game draws an item icon over
        /// each one) rewritten as "name ×amount", icons taken left to right.
        /// Text without placeholders is returned stripped of markup.
        /// </summary>
        public static string DescribeIconText(Text text)
        {
            string raw = StripRichText(text?.text);
            if (string.IsNullOrEmpty(raw) || raw.IndexOf('□') < 0) return raw;

            // The game names each icon after its placeholder's character
            // position ("icon0", "icon3"); their transforms do not reflect the
            // drawn order, so sort by that index.
            var icons = new List<KeyValuePair<int, string>>();
            foreach (var img in text.GetComponentsInChildren<Image>(false))
            {
                string name = ItemNameFromSprite(img?.sprite?.name);
                if (name == null) continue;
                string goName = img.gameObject.name;
                int order = goName.StartsWith("icon") && int.TryParse(goName.Substring(4), out int n)
                    ? n : int.MaxValue;
                icons.Add(new KeyValuePair<int, string>(order, name));
            }
            icons.Sort((a, b) => a.Key.CompareTo(b.Key));

            var pieces = raw.Split('□');
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(pieces[0])) parts.Add(pieces[0].Trim());
            for (int i = 1; i < pieces.Length; i++)
            {
                string amount = pieces[i].Trim();
                string name = i - 1 < icons.Count ? icons[i - 1].Value : null;
                if (name != null)
                    parts.Add(amount.Length > 0 ? Loc.Get("item_with_count", name, amount) : name);
                else if (amount.Length > 0)
                    parts.Add(amount);
            }
            return string.Join(", ", parts);
        }

        /// <summary>
        /// PvP Arena (PvpMainMenu) banners: the mode name is title art
        /// (GUI_T_ModeSelect_PVPTitle4 = Ranked Duels, ...). Reads the mode,
        /// Speed / Rush, and the banner's own text (rank, season). The deck
        /// button inside a banner reads "Deck: name, ace card".
        /// </summary>
        private static string TryPvpBanner(GameObject go)
        {
            try
            {
                if (go.GetComponent<Selectable>() == null) return null;
                var bannerRoot = go.GetComponentInParent<Il2CppYgomGame.Menu.PvpMenuBannerHtjson>();
                if (bannerRoot == null) return null;

                if (go.transform.parent == null || go.transform.parent.name != "banner")
                {
                    // Deck button: holds the ace card and the deck name
                    var card = go.GetComponentInChildren<Il2CppYgomGame.Htjson.CardWidget>(false);
                    if (card == null) return null;
                    string deck = null;
                    var row = go.transform.parent;
                    if (row != null)
                        foreach (var t in row.GetComponentsInChildren<Text>(false))
                        {
                            string v = StripRichText(t.text)?.Trim();
                            if (!string.IsNullOrEmpty(v)) { deck = v; break; }
                        }
                    int mrk = card.iid?.GetMrk() ?? 0;
                    string ace = mrk > 0 ? StripRichText(Il2CppYgomGame.Card.Content.Instance?.GetName(mrk))?.Trim() : null;
                    deck ??= Loc.Get("pvp_deck_unknown");
                    return string.IsNullOrEmpty(ace)
                        ? Loc.Get("pvp_deck", deck)
                        : Loc.Get("pvp_deck_ace", deck, ace);
                }

                var parts = new List<string>();
                string rule = null;
                foreach (var img in go.GetComponentsInChildren<Image>(false))
                {
                    string n = img?.sprite?.name;
                    if (n == null) continue;
                    if (n.StartsWith("GUI_T_ModeSelect_PVPTitle") && parts.Count == 0)
                    {
                        string id = n.Substring("GUI_T_ModeSelect_PVPTitle".Length);
                        string key = "pvp_banner_" + id;
                        parts.Add(Loc.Has(key) ? Loc.Get(key) : Loc.Get("pvp_banner_unknown", id));
                    }
                    else if (n.StartsWith("GUI_T_RuleIcon") && rule == null)
                    {
                        if (n.EndsWith("_1")) rule = Loc.Get("skill_tag_speed");
                        else if (n.EndsWith("_2")) rule = Loc.Get("skill_tag_rush");
                    }
                }
                if (parts.Count == 0) return null;
                if (rule != null) parts.Add(rule);

                // Banner text outside the deck button, a row's pieces joined
                // ("Rookie Rank" + "1"); the season line sits beside the button.
                var texts = new List<Text>();
                foreach (var t in go.GetComponentsInChildren<Text>(false)) texts.Add(t);
                foreach (var t in go.transform.parent.GetComponentsInChildren<Text>(false))
                    if (!t.transform.IsChildOf(go.transform)) texts.Add(t);
                Transform lastRow = null;
                foreach (var t in texts)
                {
                    if (t == null) continue;
                    var sel = t.GetComponentInParent<Selectable>();
                    if (sel != null && sel.gameObject != go) continue; // deck button text
                    string v = StripRichText(t.text)?.Trim();
                    if (string.IsNullOrEmpty(v)) continue;
                    var rowT = t.transform.parent;
                    if (rowT != null && rowT == lastRow && rowT.GetComponent<HorizontalLayoutGroup>() != null)
                        parts[parts.Count - 1] += " " + v;
                    else
                        parts.Add(v);
                    lastRow = rowT;
                }
                return string.Join(", ", parts);
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelEx", $"PvP banner label failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Extracts a string at a given index from an IL2CPP object that represents
        /// a string array. Tries multiple cast approaches since IL2CPP wrapping varies.
        /// </summary>
        private static string ExtractStringFromArray(Il2CppSystem.Object obj, int index)
        {
            // Approach 1: Il2CppStringArray (native string array)
            try
            {
                var arr = obj.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray>();
                if (arr != null && index < arr.Length)
                    return arr[index];
            }
            catch { }

            // Approach 2: Il2CppReferenceArray<Il2CppSystem.String>
            try
            {
                var arr = obj.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.String>>();
                if (arr != null && index < arr.Length)
                    return arr[index]?.ToString();
            }
            catch { }

            // Approach 3: Il2CppReferenceArray<Il2CppSystem.Object> (generic object array)
            try
            {
                var arr = obj.TryCast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Object>>();
                if (arr != null && index < arr.Length)
                    return arr[index]?.ToString();
            }
            catch { }

            // Approach 4: Unbox as Il2CppSystem.Array and index into it
            try
            {
                var sysArr = obj.TryCast<Il2CppSystem.Array>();
                if (sysArr != null && index < sysArr.Length)
                {
                    var element = sysArr.GetValue(index);
                    return element?.ToString();
                }
            }
            catch { }

            DebugLogger.Log(LogCategory.Handler, "LabelEx",
                $"Failed to extract string[{index}] from {obj.GetIl2CppType()?.Name ?? "?"}");
            return null;
        }

        /// </summary>
        private static string TryChildYgomTextAccessors(GameObject go)
        {
            try
            {
                var ytas = go.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(true);
                if (ytas == null) return null;

                foreach (var yta in ytas)
                {
                    if (yta == null) continue;
                    if (yta.gameObject == null || !yta.gameObject.activeInHierarchy) continue;
                    string t = StripRichText(yta.text);
                    if (IsValidLabel(t) && !IsPlaceholderText(t)) return t;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Strategy 4: Search children for Unity Text components.
        /// Inactive labels are ignored; stateful controls often retain stale text there.
        /// </summary>
        private static string TryChildUnityText(GameObject go)
        {
            try
            {
                var texts = go.GetComponentsInChildren<Text>(true);
                if (texts == null) return null;

                foreach (var text in texts)
                {
                    if (text == null) continue;
                    if (text.gameObject == null
                        || !text.gameObject.activeInHierarchy) continue;
                    string t = StripRichText(text.text);
                    if (IsValidLabel(t) && !IsPlaceholderText(t)) return t;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Strategy 5: Check parent and sibling elements for nearby text.
        /// Some buttons have their label in a sibling Text element rather than
        /// as a child. Walks up 1-2 parents and checks siblings.
        /// </summary>
        /// <summary>
        /// Strategy 4: HtjsonNode data — reads replaceParam dictionary for content keys.
        /// Htjson pages (ShopLineup, GiftTicket, etc.) store actual content in
        /// HtjsonNode dictionaries rather than in standard Text components.
        /// </summary>
        private static string TryHtjsonNodeData(GameObject go)
        {
            try
            {
                // Check the GO and up to 2 parent levels for HtjsonNode
                var current = go.transform;
                int depth = 0;
                while (current != null && depth < 3)
                {
                    var node = current.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>();
                    if (node != null)
                    {
                        var dict = node.replaceParam;
                        if (dict != null)
                        {
                            // Try common content keys
                            string[] keys = { "title", "name", "label", "text", "summary",
                                              "header", "desc", "caption", "content", "item_name" };
                            foreach (var key in keys)
                            {
                                try
                                {
                                    Il2CppSystem.Object val;
                                    if (dict.TryGetValue(key, out val) && val != null)
                                    {
                                        string text = val.ToString();
                                        if (IsValidLabel(text) && !IsPlaceholderText(text))
                                        {
                                            DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                                $"HtjsonNode replaceParam[{key}]=\"{text}\" on {go.name}");
                                            return StripRichText(text);
                                        }
                                    }
                                }
                                catch { }
                            }

                            // Try %iid% — card/item ID that can be resolved to a name
                            try
                            {
                                Il2CppSystem.Object iidVal;
                                if (dict.TryGetValue("%iid%", out iidVal) && iidVal != null)
                                {
                                    string iidStr = iidVal.ToString();
                                    if (int.TryParse(iidStr, out int iid) && iid > 0)
                                    {
                                        string cardName = CardFormatter.GetName(iid);
                                        if (IsValidLabel(cardName) && cardName != Loc.Get("duel_unknown_card"))
                                        {
                                            DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                                $"Card name from %%iid%%={iid}: \"{cardName}\" on {go.name}");
                                            return cardName;
                                        }
                                    }
                                }
                            }
                            catch { }

                            // Try %datapath% or %sublooppath% — query ClientWork data store
                            // for item name. Some Htjson templates (e.g. AnotherMissionDialog)
                            // use %sublooppath% instead of %datapath%.
                            try
                            {
                                Il2CppSystem.Object dpVal;
                                if ((!dict.TryGetValue("%datapath%", out dpVal) || dpVal == null)
                                    && !dict.TryGetValue("%sublooppath%", out dpVal))
                                    dpVal = null;
                                if (dpVal != null)
                                {
                                    string dataPath = dpVal.ToString();
                                    if (!string.IsNullOrEmpty(dataPath))
                                    {
                                        string found = TryClientWorkName(dataPath, go.name);
                                        if (found != null) return found;

                                        // Fallback: try product path lookup for items with empty titles
                                        Il2CppSystem.Object ppVal;
                                        Il2CppSystem.Object dnVal;
                                        if (dict.TryGetValue("%productpath%", out ppVal) && ppVal != null
                                            && dict.TryGetValue("%dataname%", out dnVal) && dnVal != null)
                                        {
                                            string productPath = ppVal.ToString() + "." + dnVal.ToString();
                                            found = TryClientWorkName(productPath, go.name);
                                            if (found != null) return found;
                                        }
                                    }
                                }
                            }
                            catch { }

                            // Debug: dump all keys when in debug mode to help discover content
                            if (Main.DebugMode)
                            {
                                try
                                {
                                    var enumerator = dict.GetEnumerator();
                                    var keyList = new List<string>();
                                    while (enumerator.MoveNext())
                                    {
                                        var entry = enumerator.Current;
                                        string k = entry.Key;
                                        string v = entry.Value?.ToString() ?? "null";
                                        if (v.Length > 60) v = v.Substring(0, 60) + "...";
                                        keyList.Add($"{k}={v}");
                                    }
                                    if (keyList.Count > 0)
                                    {
                                        DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                            $"HtjsonNode on {go.name}: [{string.Join(", ", keyList)}]");
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    current = current.parent;
                    depth++;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Strategy 5: ButtonSet → sibling TextArea association.
        /// On Htjson pages, a ButtonSet element is paired with a sibling TextArea
        /// that contains the item label. Checks the previous sibling for text content.
        /// </summary>
        /// <summary>
        /// Label for an Htjson ItemWidget row or cell: item name (from the id
        /// recorded by <see cref="ItemWidgetRegistry"/>), amount, bonus
        /// multiplier, the row's caption, and whether it is already received.
        /// </summary>
        private static string TryItemWidget(GameObject go)
        {
            var widget = ItemWidgetRegistry.FindOwningWidget(go);
            if (widget == null) return null;

            try
            {
                var parts = new List<string>();

                string name = ItemWidgetRegistry.GetItemName(widget)
                    ?? ActiveText(widget.itemName);
                string count = ActiveText(widget.itemNumber);
                string item = null;
                if (name != null)
                    item = count != null ? Loc.Get("item_with_count", name, count) : name;
                else if (count != null)
                    item = count;

                string caption = ActiveText(widget.label);
                if (caption != null && IsPlaceholderText(caption)) caption = null;
                if (caption != null)
                    caption = Regex.Replace(caption, @"\s*(\||\r?\n)\s*", ", ");

                // Mission rows: the objective is the row, the item its reward.
                // The world / character the mission belongs to ("GX",
                // "Téa Gardner (DM)") is only in the row data. Character
                // (Alt Style) missions show the objective beside the widget.
                bool mission = TryMissionOwner(widget.gameObject, out string owner);
                if (mission && caption == null)
                {
                    var rowTexts = MissionRowTexts(widget.gameObject);
                    if (rowTexts.Count > 0) caption = string.Join(", ", rowTexts);
                }
                if (caption == null) mission = false;
                string body = ActiveText(widget.body);
                if (body != null && IsPlaceholderText(body)) body = null;

                if (mission)
                {
                    // Objective, progress ("(0/3)"), then the reward.
                    if (owner != null && !ContainsIgnoringSpaces(caption, owner))
                        caption = Loc.Get("mission_owner", owner, caption);
                    parts.Add(caption);
                    if (body != null) parts.Add(body);
                    if (item != null) parts.Add(Loc.Get("mission_reward", item));
                }
                else if (item != null)
                    parts.Add(item);

                string bonus = ActiveText(widget.itemBonus);
                if (bonus != null) parts.Add(Loc.Get("item_bonus", bonus));

                if (!mission)
                {
                    if (caption != null) parts.Add(caption);
                    if (body != null) parts.Add(body);
                }

                if (widget.checkMark != null && widget.checkMark.activeInHierarchy)
                    parts.Add(Loc.Get("item_received"));

                if (parts.Count == 0) return null;
                string label = string.Join(", ", parts);
                DebugLogger.Log(LogCategory.Handler, "LabelEx", $"ItemWidget: \"{label}\"");
                return label;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelEx", $"ItemWidget label failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Case-insensitive Contains that ignores whitespace and invisible
        /// format characters: mission owner names use non-breaking spaces
        /// ("Weevil Underwood") where the displayed objective has plain ones.
        /// </summary>
        private static bool ContainsIgnoringSpaces(string text, string part)
        {
            string a = Regex.Replace(text, @"[\s\p{Cf}]", "");
            string b = Regex.Replace(part, @"[\s\p{Cf}]", "");
            return b.Length > 0 && a.IndexOf(b, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Texts shown beside a mission reward widget in its row: the
        /// objective and progress ("Win 10 Duel(s) using ...", "(0/10)") in
        /// the earlier text-only siblings of the widget (Character / Alt Style
        /// missions, AnotherMissionDialog).
        /// </summary>
        private static List<string> MissionRowTexts(GameObject widgetGo)
        {
            var texts = new List<string>();
            var row = widgetGo.transform.parent;
            if (row == null) return texts;
            for (int i = 0; i < widgetGo.transform.GetSiblingIndex(); i++)
            {
                var sib = row.GetChild(i);
                if (!sib.gameObject.activeInHierarchy) continue;
                if (sib.GetComponentInChildren<Selectable>(false) != null) continue;
                foreach (var yta in sib.GetComponentsInChildren<Il2CppYgomSystem.UI.YgomTextAccessor>(false))
                {
                    string t = StripRichText(yta.text)?.Trim();
                    if (!string.IsNullOrEmpty(t) && !IsPlaceholderText(t)) texts.Add(t);
                }
            }
            return texts;
        }

        /// <summary>
        /// True for a text that <see cref="MissionRowTexts"/> reads as part of
        /// a mission row's label, so dialog text doesn't repeat it.
        /// </summary>
        public static bool IsMissionRowText(Transform text)
        {
            try
            {
                // Row shape: hl { vl { text, text }, ItemWidget }, and the
                // widget has no caption of its own (else the text is not read
                // as part of the row: Missions dialog section headings).
                var container = text.parent;
                var row = container?.parent;
                if (row == null) return false;
                if (container.GetComponentInChildren<Selectable>(false) != null) return false;
                for (int i = container.GetSiblingIndex() + 1; i < row.childCount; i++)
                {
                    var widget = row.GetChild(i).GetComponent<Il2CppYgomGame.Htjson.ItemWidget>();
                    if (widget == null || !widget.gameObject.activeInHierarchy) continue;
                    return ActiveText(widget.label) == null
                        && TryMissionOwner(widget.gameObject, out _);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelEx", $"IsMissionRowText failed: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// True when <paramref name="go"/> (or one of its two parents) is an
        /// Htjson node bound to a mission row: Missions dialog ("RankMissions")
        /// or Character / Alt Style missions ("AnotherMissionDialog").
        /// <paramref name="owner"/> is the row's "name": the world or
        /// character the mission belongs to, or null (Events rows).
        /// </summary>
        private static bool TryMissionOwner(GameObject go, out string owner)
        {
            owner = null;
            try
            {
                var t = go.transform;
                for (int depth = 0; t != null && depth < 3; depth++, t = t.parent)
                {
                    var dict = t.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>()?.replaceParam;
                    if (dict == null) continue;
                    if ((!dict.TryGetValue("%datapath%", out Il2CppSystem.Object path) || path == null)
                        && !dict.TryGetValue("%sublooppath%", out path))
                        continue;
                    string dataPath = path?.ToString();
                    if (string.IsNullOrEmpty(dataPath)) continue;
                    if (!dataPath.Contains("RankMissions")
                        && !dataPath.Contains("AnotherMissionDialog")) return false;

                    string name = StripRichText(Il2CppYgomSystem.Utility.ClientWork
                        .getStringByJsonPath(dataPath + ".name", ""))?.Trim();
                    if (!string.IsNullOrEmpty(name) && !IsPlaceholderText(name))
                        owner = name;
                    return true;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelEx", $"Mission owner lookup failed: {ex.Message}");
            }
            return false;
        }

        /// <summary>
        /// Label for an Htjson CardWidget (e.g. a shop pack's featured card):
        /// the card's name from its card id.
        /// </summary>
        private static string TryCardWidget(GameObject go)
        {
            try
            {
                var card = go.GetComponent<Il2CppYgomGame.Htjson.CardWidget>();
                if (card == null) return null;

                int mrk = card.iid?.GetMrk() ?? 0;
                if (mrk <= 0) return null;

                string name = Il2CppYgomGame.Card.Content.Instance?.GetName(mrk);
                if (string.IsNullOrWhiteSpace(name)) return null;
                string label = Loc.Get("label_card", StripRichText(name));

                // Popularity Ranking: the card's link carries poss=true and
                // its corner number is how many copies the player owns.
                string link = NearestReplaceParam(go, "%link%");
                if (link != null && link.Contains("poss=true"))
                {
                    var num = FindChildText(go, "CardNum");
                    if (num != null) label = Loc.Get("label_card_owned", label, num);
                }

                // A short caption next to the card ("Rank: 1").
                string caption = CardCaption(go, StripRichText(name));
                return caption != null ? $"{caption}, {label}" : label;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelEx", $"CardWidget label failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Duel Studio → Decklists: a recipe panel (DeckRecipeItem) is one
        /// button whose first text is only the category tag ("KC Cup"). Read
        /// tag, deck name, skill, completion rate, date and in-use / favorite
        /// from its own text fields.
        /// </summary>
        private static string TryDeckRecipeItem(GameObject go)
        {
            try
            {
                var item = go.GetComponent<Il2CppYgomGame.Deck.DeckRecipeItem>();
                if (item == null) return null;

                var parts = new List<string>();
                void Add(Text t, string format = null)
                {
                    string s = ActiveText(t);
                    if (s == null) return;
                    s = Regex.Replace(s, @"\s+", " ");
                    parts.Add(format != null ? string.Format(format, s) : s);
                }

                Add(item.nameText);
                Add(item.deckText);
                Add(item.tag1Text);
                Add(item.tag2Text);
                Add(item.skillText, Loc.Get("recipe_skill"));
                Add(item.ratioText, Loc.Get("recipe_completion"));
                if (item.inSetIcon != null && item.inSetIcon.activeInHierarchy)
                    parts.Add(Loc.Get("deck_tag_in_use"));
                if (item.favIcon != null && item.favIcon.activeInHierarchy)
                    parts.Add(Loc.Get("deck_tag_favorite"));
                if (item.newIcon != null && item.newIcon.gameObject.activeInHierarchy)
                    parts.Add(Loc.Get("recipe_new"));
                Add(item.dateText);
                Add(item.evalText);

                return parts.Count > 0 ? string.Join(", ", parts) : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Duel Studio → Customization (CustomizeViewController): sleeves
        /// (SleeveBase, RawImage) and game mats (MatBase, Image) are pictures
        /// whose texture / sprite is named after the item id, so the game's
        /// ItemUtil names them. The section's two "Show List" buttons get the
        /// section title ("Card Sleeves").
        /// </summary>
        private static string TryCustomizeAccessory(GameObject go)
        {
            try
            {
                string n = go.name;
                bool sleeve = n.StartsWith("SleeveBase");
                bool mat = n.StartsWith("MatBase");
                if (!sleeve && !mat)
                {
                    if (n != "Collection") return null;
                    var area = go.transform.parent;
                    var title = area?.Find("Viewport/LabelFrame/Label")?.GetComponent<Text>();
                    string section = ActiveText(title);
                    return section != null ? Loc.Get("custom_show_list", section) : null;
                }
                if (go.GetComponentInParent<Il2CppYgomGame.Menu.CustomizeViewController>() == null)
                    return null;

                string texName = sleeve
                    ? go.GetComponent<RawImage>()?.texture?.name
                    : go.GetComponent<Image>()?.sprite?.name;
                string name = null;
                if (int.TryParse(texName, out int iid) && iid > 0)
                {
                    try { name = Il2CppYgomGame.Utility.ItemUtil.GetName(iid); } catch { }
                }
                if (string.IsNullOrWhiteSpace(name))
                    name = Loc.Get(sleeve ? "custom_sleeve" : "custom_mat");

                var parts = new List<string> { StripRichText(name).Trim() };
                var newTag = go.transform.Find("NewTag");
                if (newTag != null && newTag.gameObject.activeInHierarchy) parts.Add(Loc.Get("recipe_new"));
                var select = go.transform.Find("SelectBase(Clone)");
                if (select != null && select.gameObject.activeInHierarchy) parts.Add(Loc.Get("custom_selected"));
                return string.Join(", ", parts);
            }
            catch { return null; }
        }

        /// <summary>
        /// Picture-only world banners (Scene Album's world select): the button
        /// holds a GUI_T_GateLogo_sNNN image where NNN is the CharaUtil.SeriesID
        /// (1 = DM, 2 = GX, 3 = 5D's, 4 = DSOD …). Named through the game's
        /// SeriesIDExtend.GetDisplayName. Only for buttons without own text.
        /// </summary>
        private static string TrySeriesLogoButton(GameObject go)
        {
            try
            {
                if (go.GetComponent<Selectable>() == null) return null;
                foreach (var t in go.GetComponentsInChildren<Text>(false))
                    if (!string.IsNullOrWhiteSpace(t.text)) return null;

                foreach (var img in go.GetComponentsInChildren<Image>(false))
                {
                    string s = img.sprite?.name;
                    if (s == null || !s.StartsWith("GUI_T_GateLogo_s")) continue;
                    if (!int.TryParse(s.Substring("GUI_T_GateLogo_s".Length), out int id) || id <= 0)
                        continue;
                    string name = null;
                    try
                    {
                        name = Il2CppYgomGame.Utility.SeriesIDExtend.GetDisplayName(
                            (Il2CppYgomGame.Utility.CharaUtil.SeriesID)id);
                    }
                    catch { }
                    name = StripRichText(name)?.Trim();
                    // GetDisplayName gives the code ("DM", "DSOD")
                    name = string.IsNullOrEmpty(name)
                        ? Loc.Get("series_unknown", id) : HomeHandler.FriendlySeriesName(name);
                    if (IsWorldSwitchButton(go.transform))
                        return Loc.Get("series_switch_button", name);
                    // Gate world picker entries carry the logo too
                    return name + PullDownCheckSuffix(go);
                }
                return null;
            }
            catch { return null; }
        }

        /// <summary>
        /// Whether the logo belongs to a button that switches worlds (map
        /// footer, character screen) rather than to an entry of a list. The
        /// button only shows the logo of the current world.
        /// </summary>
        private static bool IsWorldSwitchButton(Transform logo)
        {
            const int maxDepth = 3;
            for (int depth = 0; logo != null && depth < maxDepth; depth++, logo = logo.parent)
                if (logo.name == "SeriesButton" || logo.name == "ChangeSeries") return true;
            return false;
        }

        /// <summary>
        /// KC Report rows: the button holds "Report No. 76" + title; the
        /// SPEED / RUSH badge is an image beside it (GUI_T_RuleIcon1_1 =
        /// Speed, GUI_T_RuleIcon1_2 = Rush). Reads all of the row's text plus
        /// the format.
        /// </summary>
        private static string TryRuleBadgeRow(GameObject go)
        {
            try
            {
                if (go.GetComponent<Selectable>() == null) return null;
                var parent = go.transform.parent;
                if (parent == null) return null;
                string rule = null;
                for (int i = 0; i < parent.childCount && rule == null; i++)
                {
                    var c = parent.GetChild(i);
                    if (c == go.transform || !c.gameObject.activeInHierarchy) continue;
                    foreach (var img in c.GetComponentsInChildren<Image>(false))
                    {
                        string n = img.sprite?.name;
                        if (n == "GUI_T_RuleIcon1_1") { rule = Loc.Get("skill_tag_speed"); break; }
                        if (n == "GUI_T_RuleIcon1_2") { rule = Loc.Get("skill_tag_rush"); break; }
                    }
                }
                if (rule == null) return null;

                var parts = new List<string>();
                foreach (var t in go.GetComponentsInChildren<Text>(false))
                {
                    string line = StripRichText(t.text)?.Trim();
                    if (!string.IsNullOrEmpty(line)) parts.Add(Regex.Replace(line, @"\s+", " "));
                }
                if (parts.Count == 0) return null;
                parts.Add(rule);
                return string.Join(", ", parts);
            }
            catch { return null; }
        }

        /// <summary>
        /// Scene Album scene rows: an icon-only play button (GUI_T_ComSeekIcon1)
        /// beside the scene name ("Link", "Pre-Duel"), grouped under a
        /// character heading (text on a GUI_T_MenuUseInfoBase2 plate) that is
        /// a previous sibling of the rows' container. A GUI_T_ComIcon5 icon in
        /// the row marks a voiced scene. Reads "Joey Wheeler, Link, voiced, play".
        /// </summary>
        private static string TryScenePlayButton(GameObject go)
        {
            try
            {
                if (go.GetComponent<Il2CppYgomSystem.Htjson.ButtonWidget>() == null) return null;
                if (TryChildUnityText(go) != null) return null;
                bool playIcon = false;
                foreach (var img in go.GetComponentsInChildren<Image>(false))
                    if (img.sprite != null && img.sprite.name == "GUI_T_ComSeekIcon1") { playIcon = true; break; }
                if (!playIcon) return null;

                var row = go.transform.parent;
                if (row == null) return null;
                string scene = null;
                bool voiced = false;
                for (int i = 0; i < row.childCount; i++)
                {
                    var c = row.GetChild(i);
                    if (c == go.transform || !c.gameObject.activeInHierarchy) continue;
                    var img = c.GetComponent<Image>();
                    if (img?.sprite != null && img.sprite.name == "GUI_T_ComIcon5") voiced = true;
                    if (scene == null) scene = ActiveText(c.GetComponentInChildren<Text>(false));
                }
                if (scene == null) return null;

                // Character heading: nearest previous sibling of the rows'
                // container that carries a GUI_T_MenuUseInfoBase2 plate.
                string heading = null;
                var container = row.parent;
                var groupParent = container?.parent;
                if (groupParent != null)
                {
                    for (int i = container.GetSiblingIndex() - 1; i >= 0 && heading == null; i--)
                    {
                        var sib = groupParent.GetChild(i);
                        if (!sib.gameObject.activeInHierarchy) continue;
                        foreach (var img in sib.GetComponentsInChildren<Image>(false))
                        {
                            if (img.sprite == null || img.sprite.name != "GUI_T_MenuUseInfoBase2") continue;
                            heading = ActiveText(img.GetComponentInChildren<Text>(false));
                            break;
                        }
                    }
                }

                var parts = new List<string>();
                if (heading != null) parts.Add(heading);
                parts.Add(Regex.Replace(scene, @"\s+", " "));
                if (voiced) parts.Add(Loc.Get("album_voiced"));
                parts.Add(Loc.Get("album_play"));
                return string.Join(", ", parts);
            }
            catch { return null; }
        }

        /// <summary>
        /// Scene Album scene entries (Htjson page "Album", one button per
        /// scene): the button holds a gold price "10000/9931" (price / your
        /// gold, %locknum% / %gold%) before the title, so the first-text rule
        /// read only the numbers. The "Event" / "Duel World" tag sits beside
        /// the button. Reads: title, tag, then locked + price when the lock
        /// icon shows.
        /// </summary>
        private static string TryAlbumScene(GameObject go)
        {
            try
            {
                if (go.GetComponent<Selectable>() == null) return null;
                if (go.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>() == null) return null;
                string price = NearestReplaceParam(go, "%locknum%");
                if (price == null) return null;

                var titles = new List<string>();
                foreach (var t in go.GetComponentsInChildren<Text>(false))
                {
                    string line = StripRichText(t.text)?.Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                    if (Regex.IsMatch(line, @"^\d+\s*/\s*\d+$")) continue;
                    titles.Add(Regex.Replace(line, @"\s+", " "));
                }

                bool locked = false;
                foreach (var img in go.GetComponentsInChildren<Image>(false))
                    if (img.sprite != null && img.sprite.name == "GUI_DeckSelect_Lock") { locked = true; break; }

                // Category tag: a text under a GUI_Customaize_SelectTitle_BG3
                // plate in the entry, outside the button itself.
                string tag = null;
                var cur = go.transform.parent;
                for (int d = 0; d < 3 && cur != null && tag == null; d++, cur = cur.parent)
                {
                    foreach (var img in cur.GetComponentsInChildren<Image>(false))
                    {
                        if (img.sprite == null || img.sprite.name != "GUI_Customaize_SelectTitle_BG3") continue;
                        if (img.transform.IsChildOf(go.transform)) continue;
                        tag = ActiveText(img.GetComponentInChildren<Text>(false));
                        if (tag != null) break;
                    }
                }

                var parts = new List<string>();
                if (titles.Count > 0) parts.Add(string.Join(" ", titles));
                if (tag != null) parts.Add(tag);
                if (locked)
                {
                    parts.Add(Loc.Get("deck_tag_locked"));
                    string gold = NearestReplaceParam(go, "%gold%");
                    parts.Add(Loc.Get("album_unlock_price", price, gold ?? "?"));
                }
                return parts.Count > 0 ? string.Join(", ", parts) : null;
            }
            catch { return null; }
        }

        /// <summary>
        /// The Speed / Rush format switch (Popularity Ranking and other
        /// Htjson pages): an empty-label button whose sprite
        /// GUI_T_ComRuleButton_N names the shown format (1 Speed, 2 Rush).
        /// </summary>
        private static string TryRuleButton(GameObject go)
        {
            try
            {
                string sprite = go.GetComponent<Image>()?.sprite?.name;
                if (sprite == null || !sprite.StartsWith("GUI_T_ComRuleButton_")) return null;
                string rule = sprite.EndsWith("_2") ? Loc.Get("skill_tag_rush") : Loc.Get("skill_tag_speed");
                return Loc.Get("label_rule_switch", rule);
            }
            catch { return null; }
        }

        /// <summary>
        /// Value of an HtjsonNode replaceParam key on the GO or its nearest
        /// ancestors (up to 4 levels).
        /// </summary>
        private static string NearestReplaceParam(GameObject go, string key)
        {
            var t = go.transform;
            for (int depth = 0; t != null && depth < 5; depth++, t = t.parent)
            {
                var node = t.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>();
                var dict = node?.replaceParam;
                Il2CppSystem.Object val;
                if (dict != null && dict.TryGetValue(key, out val) && val != null)
                    return val.ToString();
            }
            return null;
        }

        /// <summary>Active text of a named descendant, or null.</summary>
        private static string FindChildText(GameObject go, string childName)
        {
            foreach (var text in go.GetComponentsInChildren<Text>(false))
            {
                if (text != null && text.gameObject.name == childName)
                    return ActiveText(text);
            }
            return null;
        }

        /// <summary>
        /// Short text shown beside a card in its Htjson container, e.g.
        /// "Rank: 1" on Popularity Ranking: an active Text that is a direct
        /// child of one of the card's first three ancestors and sits outside
        /// the card itself.
        /// </summary>
        private static string CardCaption(GameObject card, string cardName)
        {
            var t = card.transform.parent;
            for (int depth = 0; t != null && depth < 3; depth++, t = t.parent)
            {
                for (int i = 0; i < t.childCount; i++)
                {
                    var child = t.GetChild(i);
                    if (card.transform.IsChildOf(child)) continue;
                    var text = ActiveText(child.GetComponent<Text>());
                    // KC Report rows wrap the rank ("2nd") in a div.
                    if (text == null && child.name == "div" && child.childCount == 1)
                        text = ActiveText(child.GetChild(0).GetComponent<Text>());
                    if (text == null || text.Length > 24) continue;
                    // The card's own name printed beside it is not a caption.
                    if (cardName != null && text.Trim() == cardName.Trim()) continue;
                    return text;
                }
            }
            return null;
        }

        /// <summary>
        /// Duel Studio menu banners (ListMenuBanner) show their title only as
        /// logo art, and the server list ($.CardCenter.list) carries just an
        /// id + url. Name them from the banner id; append the limited-time
        /// term text when the banner shows one.
        /// </summary>
        private static string TryListMenuBanner(GameObject go)
        {
            try
            {
                var banner = go.GetComponent<Il2CppYgomGame.Menu.ListMenuBanner>();
                if (banner == null) return null;

                int id = banner.BannerID;
                string key = "studio_banner_" + id;
                string name = Loc.Has(key) ? Loc.Get(key) : Loc.Get("studio_banner_unknown", id);

                string term = banner.TermText != null && banner.TermText.activeInHierarchy
                    ? ActiveText(banner.TermText.GetComponent<Text>())
                    : null;
                return string.IsNullOrWhiteSpace(term) ? name : $"{name}, {term.Trim()}";
            }
            catch { return null; }
        }

        /// <summary>
        /// Label for the page arrows of an Htjson SeekWidget (gift box pages,
        /// logs): direction plus the current "page/total" text.
        /// </summary>
        private static string TrySeekButton(GameObject go)
        {
            try
            {
                var parent = go.transform.parent;
                if (parent == null) return null;
                var seek = parent.GetComponent<Il2CppYgomGame.Htjson.SeekWidget>();
                if (seek == null) return null;

                string key = go.name switch
                {
                    "LLButton" => "seek_first",
                    "LButton" => "seek_previous",
                    "RButton" => "seek_next",
                    "RRButton" => "seek_last",
                    _ => null
                };
                if (key == null) return null;

                string direction = Loc.Get(key);
                string page = ActiveText(seek.label);
                if (page != null)
                {
                    var m = Regex.Match(page, @"^\s*(\d+)\s*/\s*(\d+)\s*$");
                    if (m.Success)
                        return Loc.Get("seek_with_page", direction,
                            Loc.Get("seek_page", m.Groups[1].Value, m.Groups[2].Value));
                }
                return direction;
            }
            catch { return null; }
        }

        /// <summary>
        /// Page arrows of an Htjson pager without a SeekWidget (Duel Column
        /// articles): two icon-only "btn"s (GUI_T_ComSeekIcon image) around a
        /// "1/17" counter. Direction comes from the side of the counter the
        /// button sits on. Without this the next arrow borrows the counter as
        /// its label and the user can't tell it turns the page.
        /// </summary>
        private static string TryPagerArrow(GameObject go)
        {
            try
            {
                if (go.GetComponent<Il2CppYgomSystem.Htjson.ButtonWidget>() == null) return null;
                if (TryChildUnityText(go) != null) return null;
                bool seekIcon = false;
                foreach (var img in go.GetComponentsInChildren<Image>(false))
                    if (img.sprite != null && img.sprite.name.StartsWith("GUI_T_ComSeekIcon")) { seekIcon = true; break; }
                if (!seekIcon) return null;

                var parent = go.transform.parent;
                if (parent == null) return null;
                int self = go.transform.GetSiblingIndex();
                for (int i = 0; i < parent.childCount; i++)
                {
                    var sib = parent.GetChild(i);
                    if (sib == go.transform || !sib.gameObject.activeInHierarchy) continue;
                    foreach (var t in sib.GetComponentsInChildren<Text>(false))
                    {
                        var m = Regex.Match(StripRichText(t.text) ?? "", @"^\s*(\d+)\s*/\s*(\d+)\s*$");
                        if (!m.Success) continue;
                        string direction = Loc.Get(self < i ? "seek_previous" : "seek_next");
                        return Loc.Get("seek_with_page", direction,
                            Loc.Get("seek_page", m.Groups[1].Value, m.Groups[2].Value));
                    }
                }
                return null;
            }
            catch { return null; }
        }

        /// <summary>
        /// The round "i" details button (sprite GUI_T_ComButton49*) carries no
        /// text; without this it inherits the neighbouring entry's label and
        /// reads as a duplicate of it (shop pack rows).
        /// </summary>
        private static string TryInfoIconButton(GameObject go)
        {
            try
            {
                var image = go.GetComponent<Image>();
                string sprite = image?.sprite?.name;
                if (sprite == null || !sprite.StartsWith("GUI_T_ComButton49")) return null;
                if (TryChildUnityText(go) != null) return null;
                return Loc.Get("label_info_button");
            }
            catch { return null; }
        }

        /// <summary>
        /// An "img" / "div" button sitting directly on an Htjson page root
        /// with no text of its own is the page-wide tap target that advances
        /// it (campaign banner pages, bonus-stamp NEXT).
        /// </summary>
        private static string TryPageTapTarget(GameObject go)
        {
            try
            {
                if (go.name != "img" && go.name != "div") return null;
                var parent = go.transform.parent;
                if (parent == null) return null;
                if (parent.GetComponent<Il2CppYgomGame.Htjson.HtjsonPageViewController>() == null) return null;
                if (TryChildUnityText(go) != null || TryChildYgomTextAccessors(go) != null) return null;
                return Loc.Get("label_page_continue");
            }
            catch { return null; }
        }

        /// <summary>Stripped text of an active Text component, or null.</summary>
        private static string ActiveText(Text text)
        {
            if (text == null || !text.gameObject.activeInHierarchy) return null;
            string s = StripRichText(text.text)?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        private static string TryButtonSetSiblingText(GameObject go)
        {
            try
            {
                // Only apply to elements named "ButtonSet" or "btn" that lack labels
                string goName = go.name;
                if (goName != "ButtonSet" && goName != "btn" && goName != "card") return null;

                var parent = go.transform.parent;
                if (parent == null) return null;

                // Find this GO's sibling index
                int myIndex = go.transform.GetSiblingIndex();

                // Check the previous sibling for text (TextArea typically comes before ButtonSet)
                if (myIndex > 0)
                {
                    var prevSibling = parent.GetChild(myIndex - 1);
                    if (prevSibling != null
                        && DialogControlPolicy.CanBorrowSiblingLabel(
                            goName,
                            selfHasOwnLabel: false,
                            prevSibling.name,
                            prevSibling.GetComponent<Selectable>() != null))
                    {
                        string text = ExtractTextFromTransform(prevSibling);
                        if (text != null && !IsPlaceholderText(text))
                        {
                            DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                $"ButtonSet sibling text: \"{text}\" from {prevSibling.name}");
                            return text;
                        }
                    }
                }

                // Also check next sibling
                if (myIndex < parent.childCount - 1)
                {
                    var nextSibling = parent.GetChild(myIndex + 1);
                    if (nextSibling != null
                        && DialogControlPolicy.CanBorrowSiblingLabel(
                            goName,
                            selfHasOwnLabel: false,
                            nextSibling.name,
                            nextSibling.GetComponent<Selectable>() != null))
                    {
                        string text = ExtractTextFromTransform(nextSibling);
                        if (text != null && !IsPlaceholderText(text))
                        {
                            DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                $"ButtonSet sibling text: \"{text}\" from {nextSibling.name}");
                            return text;
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Extracts text from a transform by checking its Text/YgomTextAccessor components.
        /// </summary>
        private static string ExtractTextFromTransform(Transform t)
        {
            try
            {
                // Check YgomTextAccessor
                var yta = t.GetComponent<Il2CppYgomSystem.UI.YgomTextAccessor>();
                if (yta != null)
                {
                    string text = StripRichText(yta.text);
                    if (IsValidLabel(text)) return text;
                }

                // Check Text component
                var textComp = t.GetComponent<Text>();
                if (textComp != null)
                {
                    string text = StripRichText(textComp.text);
                    if (IsValidLabel(text)) return text;
                }

                // Check children
                var childTexts = t.GetComponentsInChildren<Text>(false);
                if (childTexts != null)
                {
                    foreach (var ct in childTexts)
                    {
                        if (ct == null) continue;
                        string text = StripRichText(ct.text);
                        if (IsValidLabel(text)) return text;
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Checks if a string is placeholder text (e.g., Japanese "ああああ" placeholders).
        /// </summary>
        /// <summary>
        /// Tries to resolve a name from ClientWork data store at the given path.
        /// Checks common name keys (title, name, headline, summary).
        /// In debug mode, dumps the full data dictionary for unknown items.
        /// </summary>
        private static string TryClientWorkName(string dataPath, string goName)
        {
            // Debug: dump keys when in debug mode (helps discover new data fields)
            if (Main.DebugMode)
            {
                try
                {
                    var obj = Il2CppYgomSystem.Utility.ClientWork.getByJsonPath(dataPath);
                    if (obj != null)
                    {
                        var dataDict = obj.TryCast<Il2CppSystem.Collections.Generic
                            .Dictionary<string, Il2CppSystem.Object>>();
                        if (dataDict != null)
                        {
                            var keyList = new List<string>();
                            var enumerator = dataDict.GetEnumerator();
                            while (enumerator.MoveNext())
                            {
                                var entry = enumerator.Current;
                                string k = entry.Key;
                                var valObj = entry.Value;
                                string v = valObj?.ToString() ?? "null";

                                // Recursively dump sub-dictionaries (footer, icon)
                                if (v.Contains("Dictionary"))
                                {
                                    try
                                    {
                                        var subDict = valObj?.TryCast<Il2CppSystem.Collections.Generic
                                            .Dictionary<string, Il2CppSystem.Object>>();
                                        if (subDict != null)
                                        {
                                            var subKeys = new List<string>();
                                            var subEnum = subDict.GetEnumerator();
                                            while (subEnum.MoveNext())
                                            {
                                                var se = subEnum.Current;
                                                string sv = se.Value?.ToString() ?? "null";
                                                if (sv.Length > 150) sv = sv.Substring(0, 150) + "...";
                                                subKeys.Add($"{se.Key}={sv}");
                                            }
                                            v = "{" + string.Join(", ", subKeys) + "}";
                                        }
                                    }
                                    catch { }
                                }

                                if (v.Length > 200) v = v.Substring(0, 200) + "...";
                                keyList.Add($"{k}={v}");
                            }
                            DebugLogger.Log(LogCategory.Handler, "LabelEx",
                                $"[CW-DUMP] {dataPath}: [{string.Join(", ", keyList)}]");
                        }
                    }
                }
                catch { }
            }

            // Build composite label from available fields
            var parts = new List<string>();

            // Mission rows (RankMissions) carry BOTH a descriptive `label` (the
            // objective, e.g. "Summon Warrior-Type monsters 3 time(s).") and a
            // `name` (the world/character the mission belongs to, e.g. "GX").
            // The generic key order below would announce just the name and drop
            // the objective, so resolve missions here: prefer the objective and
            // use the name only as a qualifying prefix when it isn't already in
            // the text (progress from extext is appended further down).
            bool primaryResolved = false;
            if (dataPath.Contains("RankMissions"))
            {
                try
                {
                    string label = StripRichText(Il2CppYgomSystem.Utility.ClientWork
                        .getStringByJsonPath(dataPath + ".label", ""));
                    if (!string.IsNullOrEmpty(label) && !IsPlaceholderText(label))
                    {
                        string name = StripRichText(Il2CppYgomSystem.Utility.ClientWork
                            .getStringByJsonPath(dataPath + ".name", ""));
                        if (!string.IsNullOrEmpty(name) && !IsPlaceholderText(name)
                            && !label.Contains(name))
                            label = name + ": " + label;
                        parts.Add(label);
                        primaryResolved = true;
                    }
                }
                catch { }
            }

            // Primary name: title, name, label, or text. Login-bonus reward cells
            // store their item name in `text`, so it is included as a fallback.
            string[] primaryKeys = { "title", "name", "headline", "label", "text" };
            if (!primaryResolved)
            foreach (var key in primaryKeys)
            {
                try
                {
                    string value = Il2CppYgomSystem.Utility.ClientWork
                        .getStringByJsonPath(dataPath + "." + key, "");
                    if (!string.IsNullOrEmpty(value) && !IsPlaceholderText(value))
                    {
                        parts.Add(StripRichText(value));
                        break;
                    }
                }
                catch { }
            }

            // Description: footer.summary or summary — adds context like "Destruction Is Inevitable"
            string[] descKeys = { "footer.summary", "summary", "footer.title", "desc" };
            foreach (var key in descKeys)
            {
                try
                {
                    string value = Il2CppYgomSystem.Utility.ClientWork
                        .getStringByJsonPath(dataPath + "." + key, "");
                    if (!string.IsNullOrEmpty(value) && !IsPlaceholderText(value))
                    {
                        string cleaned = StripRichText(value);
                        if (!parts.Contains(cleaned))
                            parts.Add(cleaned);
                        break;
                    }
                }
                catch { }
            }

            // Sale/New flags from icon sub-dict
            try
            {
                string saleVal = Il2CppYgomSystem.Utility.ClientWork
                    .getStringByJsonPath(dataPath + ".icon.sale", "");
                string newVal = Il2CppYgomSystem.Utility.ClientWork
                    .getStringByJsonPath(dataPath + ".icon.new", "");
                if (saleVal == "True") parts.Add("Sale");
                if (newVal == "True") parts.Add("New");
            }
            catch { }

            // Mission progress from extext (e.g. "(0/1)", "(3/5)")
            try
            {
                string extext = Il2CppYgomSystem.Utility.ClientWork
                    .getStringByJsonPath(dataPath + ".extext", "");
                if (!string.IsNullOrEmpty(extext))
                {
                    string progress = StripRichText(extext);
                    if (!string.IsNullOrEmpty(progress))
                        parts.Add(progress);
                }
            }
            catch { }

            if (parts.Count > 0)
            {
                string result = string.Join(", ", parts);
                DebugLogger.Log(LogCategory.Handler, "LabelEx",
                    $"ClientWork composite: \"{result}\" on {goName}");
                return result;
            }

            return null;
        }

        /// <summary>
        /// Debug helper: dumps all Text components (including inactive) in a GO hierarchy.
        /// </summary>
        internal static void DumpChildTexts(GameObject go, string context)
        {
            try
            {
                // Check all Text components including inactive
                var texts = go.GetComponentsInChildren<Text>(true);
                if (texts != null && texts.Count > 0)
                {
                    for (int i = 0; i < texts.Count; i++)
                    {
                        var t = texts[i];
                        if (t == null) continue;
                        string val = t.text ?? "(null)";
                        bool active = t.gameObject?.activeInHierarchy ?? false;
                        string path = t.gameObject?.name ?? "?";
                        DebugLogger.Log(LogCategory.Handler, "LabelEx",
                            $"[ChildText] {context}: \"{val}\" active={active} go={path}");
                    }
                }
                else
                {
                    DebugLogger.Log(LogCategory.Handler, "LabelEx",
                        $"[ChildText] {context}: no Text components");
                }

                // Check for ShopListWidget in parents
                var shopWidget = go.GetComponentInParent<Il2CppYgomGame.Htjson.ShopListWidget>();
                if (shopWidget != null)
                {
                    DebugLogger.Log(LogCategory.Handler, "LabelEx",
                        $"[ShopWidget] Found ShopListWidget on parent of {go.name}");
                    var bannerParent = shopWidget.bannerParent;
                    if (bannerParent != null)
                        DebugLogger.Log(LogCategory.Handler, "LabelEx",
                            $"[ShopWidget] bannerParent={bannerParent.name}, children={bannerParent.transform.childCount}");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelEx",
                    $"[ChildText] dump error: {ex.Message}");
            }
        }

        /// <summary>
        /// Checks if text is Htjson placeholder content (e.g., repeated "ああああ").
        /// </summary>
        public static bool IsPlaceholderText(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            // "ああああ" pattern — repeating hiragana 'a' used as placeholder
            if (text.Length >= 4 && text.All(c => c == 'あ')) return true;
            return false;
        }

        private static string TryParentSiblingText(GameObject go)
        {
            try
            {
                var current = go.transform.parent;
                int depth = 0;
                while (current != null && depth < 2)
                {
                    // Check each sibling of the current level
                    for (int i = 0; i < current.childCount; i++)
                    {
                        var sibling = current.GetChild(i);
                        if (sibling == null) continue;
                        // Skip the button itself and its children
                        if (sibling == go.transform) continue;
                        if (go.transform.IsChildOf(sibling)) continue;

                        // Check for text on this sibling
                        try
                        {
                            var yta = sibling.GetComponent<Il2CppYgomSystem.UI.YgomTextAccessor>();
                            if (yta != null)
                            {
                                string t = StripRichText(yta.text);
                                if (IsValidLabel(t)) return t;
                            }

                            var text = sibling.GetComponent<Text>();
                            if (text != null)
                            {
                                string t = StripRichText(text.text);
                                if (IsValidLabel(t)) return t;
                            }
                        }
                        catch { }
                    }

                    current = current.parent;
                    depth++;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Deck panel on the pre-duel and character screens. It holds one
        /// entry per deck slot and shows only the selected one, so the first
        /// text found can belong to another deck. The panel and the icon on
        /// it get the same label; the scan then keeps just one of them.
        /// </summary>
        private static string TryHomeDeckPanel(GameObject go)
        {
            try
            {
                var panel = go.GetComponentInParent<Il2CppYgomGame.Menu.HomeDeckPanel>();
                if (panel == null) return null;
                if (go != panel.gameObject && go.name != "DeckIconBg") return null;

                var entries = panel.entrys;
                int index = panel.crntDeckIndex;
                if (entries == null || index < 0 || index >= entries.Length
                    || entries[index] == null)
                    return Loc.Get("deck_panel_empty");

                string name = null, skill = null;
                bool warning = false;
                foreach (var t in entries[index].GetComponentsInChildren<Transform>(false))
                {
                    if (t.name == "DeckName") name = StripRichText(t.GetComponent<Text>()?.text)?.Trim();
                    else if (t.name == "SkillName") skill = StripRichText(t.GetComponent<Text>()?.text)?.Trim();
                    else if (t.name == "WarningIcon") warning = true;
                }
                if (string.IsNullOrEmpty(name)) return Loc.Get("deck_panel_empty");

                string label = string.IsNullOrEmpty(skill)
                    ? Loc.Get("deck_panel", name) : Loc.Get("deck_panel_skill", name, skill);
                return warning ? label + ", " + Loc.Get("deck_panel_warning") : label;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelExtract",
                    $"Deck panel error: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Identifies BG buttons within the ShortCutPanel by matching against
        /// the panel's Buttons dictionary. These character-style buttons are
        /// image-only and need their key looked up for a readable label.
        /// </summary>
        // Cache: maps BG GO instance IDs to shortcut labels (built once per panel)
        private static readonly Dictionary<int, string> _shortcutBgCache = new();
        private static int _shortcutCacheFrame = -1;

        private static string TryShortCutPanelButton(GameObject go)
        {
            if (go.name != "BG") return null;
            try
            {
                var panel = Il2CppYgomGame.Single.OverLap.ShortCutPanel.spanel;
                if (panel == null) return null;

                // Verify this BG is under the shortcut panel
                if (!go.transform.IsChildOf(panel.transform)) return null;

                // Build cache once per frame: collect all PrefabCharaPinButton
                // children in order and match to character-style dictionary keys
                int frame = UnityEngine.Time.frameCount;
                if (frame != _shortcutCacheFrame)
                {
                    _shortcutCacheFrame = frame;
                    _shortcutBgCache.Clear();
                    BuildShortcutBgCache(panel);
                }

                int id = go.GetInstanceID();
                if (_shortcutBgCache.TryGetValue(id, out string cached))
                    return cached;
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelExtract",
                    $"ShortCutPanel BG match error: {ex.Message}");
            }
            return null;
        }

        // The 4 character-style shortcut keys that render as PrefabCharaPinButton
        // with BG image buttons. The remaining 5 keys use ShortCutButtonEntry icons.
        // Order matches the panel's creation order (dictionary iteration order).
        private static readonly string[] _charShortcutKeys =
            { "trader", "duelchallenge", "traderEx", "eve1004" };

        /// <summary>
        /// Builds a mapping from BG button instance IDs to shortcut labels.
        /// Finds all PrefabCharaPinButton containers anywhere in the panel
        /// hierarchy and matches them to the known character-style keys by order.
        /// </summary>
        private static void BuildShortcutBgCache(
            Il2CppYgomGame.Single.OverLap.ShortCutPanel panel)
        {
            try
            {
                // Find all PrefabCharaPinButton(Clone) GOs anywhere in the panel
                var allTransforms = panel.GetComponentsInChildren<Transform>(true);
                if (allTransforms == null) return;

                var bgButtons = new List<GameObject>();
                foreach (var tf in allTransforms)
                {
                    if (tf?.gameObject == null) continue;
                    if (!tf.gameObject.name.StartsWith("PrefabCharaPinButton")) continue;
                    if (!tf.gameObject.activeInHierarchy) continue;

                    // Find the BG button inside this container
                    var bgBtn = tf.Find("BG");
                    if (bgBtn?.gameObject != null)
                        bgButtons.Add(bgBtn.gameObject);
                }

                DebugLogger.Log(LogCategory.Handler, "LabelExtract",
                    $"Found {bgButtons.Count} PrefabCharaPinButton BG buttons");

                // Match by order to the known character-style keys
                int count = Math.Min(bgButtons.Count, _charShortcutKeys.Length);
                for (int i = 0; i < count; i++)
                {
                    string label = Loc.GetShortcutLabel(_charShortcutKeys[i]);
                    _shortcutBgCache[bgButtons[i].GetInstanceID()] = label;
                    DebugLogger.Log(LogCategory.Handler, "LabelExtract",
                        $"ShortCut mapped BG #{i} -> {_charShortcutKeys[i]} = \"{label}\"");
                }
            }
            catch (System.Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "LabelExtract",
                    $"BuildShortcutBgCache error: {ex.Message}");
            }
        }

        /// <summary>
        /// Duel Trials mode banners (Banner1/2/3): image-only buttons whose
        /// title art is GUI_T_ModeSelect_QuizTitle<id>. Label from the id,
        /// plus the red badge count when shown ("Duel Quizzes, 11 new").
        /// </summary>
        private static string TryDuelTrialsBanner(GameObject go)
        {
            if (!go.name.StartsWith("Banner")) return null;
            const string prefix = "GUI_T_ModeSelect_QuizTitle";
            string id = null;
            foreach (var img in go.GetComponentsInChildren<Image>(false))
            {
                string sprite = img?.sprite?.name;
                if (sprite != null && sprite.StartsWith(prefix))
                {
                    id = sprite.Substring(prefix.Length);
                    break;
                }
            }
            if (id == null) return null;

            string key = "duel_trials_banner_" + id;
            string label = Loc.Has(key)
                ? Loc.Get(key)
                : Loc.Get("duel_trials_banner_unknown", id);

            // Red badge: an active "badge" image with a number label
            foreach (var t in go.GetComponentsInChildren<Text>(false))
            {
                if (t?.transform.parent == null || t.transform.parent.name != "badge") continue;
                string n = StripRichText(t.text)?.Trim();
                if (!string.IsNullOrEmpty(n)) label = Loc.Get("duel_trials_banner_badge", label, n);
            }
            return label;
        }

        #endregion
    }
}
