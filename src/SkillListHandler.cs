using System;
using System.Collections.Generic;
using Il2CppYgomGame.SkillList;
using UnityEngine;

namespace DuelLinksAccess
{
    /// <summary>
    /// Duel Studio → Skill List (SkillListViewController). The on-screen list
    /// is virtualized (only ~28 rows exist at a time) and each row shows the
    /// Speed / Rush tag and the owning character only as icons. This handler
    /// walks the controller's own data instead: skillIdList (current filter
    /// and sort order), GetSkillNameDic (name, text), skillList (possession,
    /// characters) and rCharas / sCharas (whether those characters are Rush
    /// or Speed duelists, for the format tag).
    /// Keys: Up/Down, PageUp/PageDown (10), Home/End, Enter = open the
    /// skill's detail (the game's OnClickItem), V = characters and text, Tab = sort
    /// and filter menu (handed to ScreenButtonHandler).
    /// </summary>
    public class SkillListHandler
    {
        private SkillListViewController _vc;
        private bool _wasActive;
        private int _focusIndex;
        private int _lastCount = -1;
        private float _waitUntil;
        private bool _announced;
        private bool _menuMode;
        private bool _tupleLogged;
        private ScreenButtonHandler _sbh;
        private const float LoadWaitSeconds = 10f;
        private int _lastFirstId = -1;
        private float _stableSince;
        private const float StableSeconds = 0.6f;

        /// <summary>True while this handler owns input on the Skill List.</summary>
        public bool IsActive { get; private set; }

        /// <summary>
        /// Supplies ScreenButtonHandler so Tab can hand it the sort / filter
        /// menu. Wired once by Main.
        /// </summary>
        public void SetScreenButtonHandler(ScreenButtonHandler sbh) => _sbh = sbh;

        /// <summary>Called each frame from Main.UpdateHandlers().</summary>
        public void Update()
        {
            var vc = FindSkillList();
            if (vc == null)
            {
                if (_wasActive) Deactivate();
                return;
            }

            if (!_wasActive || vc.Pointer != _vc?.Pointer)
                Activate(vc);

            if (_menuMode)
            {
                if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
                    ExitMenuMode();
                return;
            }

            int count = SkillCount();
            int firstId = SkillIdAt(0);
            if (!_announced)
            {
                if (count == 0 && Time.unscaledTime < _waitUntil) return;
                // The list fills unsorted, then the saved sort reorders it:
                // wait until the order has held still for a moment.
                if (count > 0 && (firstId != _lastFirstId || count != _lastCount))
                {
                    _lastFirstId = firstId;
                    _lastCount = count;
                    _stableSince = Time.unscaledTime;
                    return;
                }
                if (count > 0 && Time.unscaledTime - _stableSince < StableSeconds) return;
                _announced = true;
                _lastCount = count;
                _lastFirstId = firstId;
                ScreenReader.Say(Loc.Get("skill_list_intro", count));
                if (count > 0) AnnounceCurrent(queued: true);
                return;
            }

            // A filter or sort from the menu rebuilt or reordered the list.
            if (count != _lastCount || firstId != _lastFirstId)
            {
                _lastCount = count;
                _lastFirstId = firstId;
                _focusIndex = 0;
                ScreenReader.Say(Loc.Get("skill_list_count", count));
                if (count > 0) AnnounceCurrent(queued: true);
            }

            ProcessInput(count);
        }

        private void Activate(SkillListViewController vc)
        {
            _vc = vc;
            _wasActive = true;
            IsActive = true;
            _menuMode = false;
            _focusIndex = 0;
            _lastCount = -1;
            _lastFirstId = -1;
            _announced = false;
            _waitUntil = Time.unscaledTime + LoadWaitSeconds;
            DebugLogger.Log(LogCategory.Handler, "SkillList", "Activated");
        }

        private void Deactivate()
        {
            _vc = null;
            _wasActive = false;
            IsActive = false;
            _menuMode = false;
            DebugLogger.Log(LogCategory.Handler, "SkillList", "Deactivated");
        }

        private void EnterMenuMode()
        {
            _menuMode = true;
            IsActive = false;
            _sbh?.ForceRescan();
            ScreenReader.Say(Loc.Get("skill_zone_menu"));
        }

        private void ExitMenuMode()
        {
            _menuMode = false;
            IsActive = true;
            _sbh?.ForceRescan();
            _lastCount = SkillCount();
            _lastFirstId = SkillIdAt(0);
            _focusIndex = Mathf.Clamp(_focusIndex, 0, Math.Max(0, _lastCount - 1));
            ScreenReader.Say(Loc.Get("skill_list_count", _lastCount));
            if (_lastCount > 0) AnnounceCurrent(queued: true);
        }

        private void ProcessInput(int count)
        {
            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                EnterMenuMode();
                return;
            }
            if (count == 0) return;

            int move = 0;
            if (InputManager.TryConsumeKeyDown(KeyCode.DownArrow)) move = 1;
            else if (InputManager.TryConsumeKeyDown(KeyCode.UpArrow)) move = -1;
            else if (InputManager.TryConsumeKeyDown(KeyCode.PageDown)) move = 10;
            else if (InputManager.TryConsumeKeyDown(KeyCode.PageUp)) move = -10;
            else if (InputManager.TryConsumeKeyDown(KeyCode.Home)) move = -count;
            else if (InputManager.TryConsumeKeyDown(KeyCode.End)) move = count;

            if (move != 0)
            {
                _focusIndex = Mathf.Clamp(_focusIndex + move, 0, count - 1);
                AnnounceCurrent();
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.V))
            {
                AnnounceCurrent(verbose: true);
                return;
            }

            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                int id = SkillIdAt(_focusIndex);
                if (id <= 0) return;
                try { _vc.OnClickItem(id); }
                catch (Exception ex)
                {
                    DebugLogger.Log(LogCategory.Handler, "SkillList",
                        $"OnClickItem({id}) failed: {ex.Message}");
                    ScreenReader.Say(Loc.Get("skill_open_failed"));
                }
            }
        }

        private void AnnounceCurrent(bool queued = false, bool verbose = false)
        {
            int count = SkillCount();
            if (count == 0) return;
            _focusIndex = Mathf.Clamp(_focusIndex, 0, count - 1);
            int id = SkillIdAt(_focusIndex);
            string text = Loc.Get("ticket_card_position", _focusIndex + 1, count, FormatSkill(id, verbose));
            if (queued) ScreenReader.SayQueued(text); else ScreenReader.Say(text);
        }

        private string FormatSkill(int id, bool verbose)
        {
            var parts = new List<string>();
            var nameDic = NameDic(id);
            string name = DicValue(nameDic, "skillName");
            if (string.IsNullOrWhiteSpace(name))
            {
                try
                {
                    if (_vc.skillNames != null && _vc.skillNames.ContainsKey(id))
                        name = _vc.skillNames[id];
                }
                catch { }
            }
            name = LabelExtractor.StripRichText(name)?.Trim();
            parts.Add(string.IsNullOrWhiteSpace(name) ? Loc.Get("skill_unknown", id) : name);

            var data = SkillData(id);
            var charaIds = data != null ? CharaIds(data) : new List<int>();

            // Format from the skill's characters: Rush characters (rCharas)
            // vs Speed characters (sCharas). GetRushOrSpeedType reports both
            // for every skill, so it can't drive the tag.
            bool rush = false, speed = false;
            try
            {
                foreach (int cid in charaIds)
                {
                    if (_vc.rCharas != null && _vc.rCharas.Contains(cid)) rush = true;
                    if (_vc.sCharas != null && _vc.sCharas.Contains(cid)) speed = true;
                }
            }
            catch { }
            if (speed && rush) parts.Add(Loc.Get("skill_tag_both"));
            else if (rush) parts.Add(Loc.Get("skill_tag_rush"));
            else if (speed) parts.Add(Loc.Get("skill_tag_speed"));
            if (!_tupleLogged)
            {
                _tupleLogged = true;
                DebugLogger.Log(LogCategory.Handler, "SkillList",
                    $"Format for {id} '{name}': charas={charaIds.Count} rush={rush} speed={speed}");
            }

            if (data != null)
            {
                bool owned = false;
                try { owned = _vc.IsPosses(data); } catch { }
                parts.Add(owned ? Loc.Get("skill_owned") : Loc.Get("skill_not_owned"));
            }

            if (verbose)
            {
                var names = new List<string>();
                foreach (int cid in charaIds)
                {
                    string n = LabelExtractor.ResolveCharaName(cid);
                    if (!string.IsNullOrWhiteSpace(n) && !names.Contains(n)) names.Add(n);
                }
                parts.Add(names.Count > 0
                    ? Loc.Get("skill_charas", string.Join(", ", names))
                    : Loc.Get("skill_charas_none"));
                string desc = LabelExtractor.StripRichText(DicValue(nameDic, "textSearch"))?.Trim();
                if (!string.IsNullOrEmpty(desc)) parts.Add(desc);
            }
            return string.Join(", ", parts);
        }

        /// <summary>
        /// GetSkillNameDic: the row's own name source (skillName) and the
        /// skill text (textSearch). skillNames can lag behind the sorted list.
        /// </summary>
        private Il2CppSystem.Collections.Generic.Dictionary<string, string> NameDic(int id)
        {
            try { return _vc.GetSkillNameDic(id); }
            catch { return null; }
        }

        private static string DicValue(Il2CppSystem.Collections.Generic.Dictionary<string, string> dic, string key)
        {
            try
            {
                string v;
                if (dic != null && dic.TryGetValue(key, out v)) return v;
            }
            catch { }
            return null;
        }

        private Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> SkillData(int id)
        {
            try
            {
                var list = _vc.skillList;
                if (list == null) return null;
                Il2CppSystem.Object obj;
                if (!list.TryGetValue(id.ToString(), out obj) || obj == null) return null;
                return obj.TryCast<Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object>>();
            }
            catch { return null; }
        }

        /// <summary>The skill's character ids (SKILL_CHARAS, a List&lt;int&gt;).</summary>
        private static List<int> CharaIds(
            Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object> data)
        {
            var ids = new List<int>();
            try
            {
                Il2CppSystem.Object obj;
                if (!data.TryGetValue(SkillListViewController.SKILL_CHARAS, out obj) || obj == null)
                    return ids;
                var intList = obj.TryCast<Il2CppSystem.Collections.Generic.List<int>>();
                if (intList == null)
                {
                    DebugLogger.Log(LogCategory.Handler, "SkillList",
                        $"'{SkillListViewController.SKILL_CHARAS}' is {obj.GetIl2CppType()?.FullName}");
                    return ids;
                }
                for (int i = 0; i < intList.Count; i++) ids.Add(intList[i]);
            }
            catch { }
            return ids;
        }

        private int SkillCount()
        {
            try { return _vc?.skillIdList?.Count ?? 0; }
            catch { return 0; }
        }

        private int SkillIdAt(int index)
        {
            try
            {
                var ids = _vc?.skillIdList;
                if (ids == null || index < 0 || index >= ids.Count) return 0;
                return ids[index];
            }
            catch { return 0; }
        }

        private static SkillListViewController FindSkillList()
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null) return null;
                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (!named.TryGetValue("content", out contentMgr) || contentMgr == null) return null;
                var top = contentMgr.GetStackTopViewController();
                if (top == null || top.gameObject == null || top.gameObject.name != "SkillList") return null;
                return top.TryCast<SkillListViewController>();
            }
            catch { return null; }
        }
    }
}
