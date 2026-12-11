using System;
using System.Collections.Generic;
using System.Text;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;

namespace DuelLinksAccess
{
    /// <summary>
    /// Debug-only diagnostics (F5): writes the full UI hierarchy of the top
    /// dialog and content view controllers to the log — active state, texts,
    /// sprites, interactable state and Htjson replaceParam data — plus the
    /// ClientWork data behind an Htjson page's "src" argument. Used to find
    /// where a screen keeps the text a label should come from.
    /// </summary>
    public static class HierarchyDumper
    {
        private const int MaxLines = 2500;
        private const int MaxValueLength = 100;
        private const int MaxDataDepth = 7;
        private const int MaxListItems = 8;

        /// <summary>Dumps the top dialog and content VCs. Debug mode only.</summary>
        public static void DumpCurrentScreen(bool silent = false)
        {
            try
            {
                var named = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (named == null)
                {
                    if (!silent) ScreenReader.Say(Loc.Get("debug_dump_failed"));
                    return;
                }

                int total = 0;
                try
                {
                    var managers = new System.Collections.Generic.List<string>();
                    foreach (var kv in named)
                        managers.Add($"{kv.Key}={kv.Value?.GetStackTopViewController()?.gameObject?.name ?? "-"}");
                    MelonLogger.Msg($"[Dump] managers: {string.Join(", ", managers)}");
                }
                catch (Exception ex) { MelonLogger.Msg($"[Dump] managers error: {ex.Message}"); }

                // "sub" / "subcontent": the PC side pane (Gate rewards,
                // Home information list).
                foreach (var name in new[] { "dialog", "content", "base", "sub", "subcontent" })
                {
                    Il2CppYgomSystem.UI.ViewControllerManager mgr;
                    if (!named.TryGetValue(name, out mgr) || mgr == null) continue;
                    var vc = mgr.GetStackTopViewController();
                    if (vc == null || vc.gameObject == null) continue;
                    total += DumpVc(name, vc);

                    // Overlays pushed over the real page (NPC guide bubble,
                    // tutorial arrow): dump the page underneath as well.
                    string top = vc.gameObject.name;
                    if (name == "content" && (top == "DDGuide" || top.StartsWith("TutorialArrow"))
                        && mgr.GetStackCount() >= 2)
                    {
                        var below = mgr.GetStackViewController(mgr.GetStackCount() - 2);
                        if (below?.gameObject != null) total += DumpVc(name + " (below)", below);
                    }
                }

                MelonLogger.Msg($"[Dump] ===== end ({total} nodes) =====");
                if (!silent) ScreenReader.Say(Loc.Get("debug_dump_done", total));
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dump] error: {ex.Message}");
                if (!silent) ScreenReader.Say(Loc.Get("debug_dump_failed"));
            }
        }

        private static int DumpVc(string manager, Il2CppYgomSystem.UI.ViewController vc)
        {
            MelonLogger.Msg($"[Dump] ===== {manager}: {vc.gameObject.name} ({vc.GetIl2CppType()?.Name}) =====");
            DumpArgs(vc);
            DumpListMenu(vc);
            int lines = 0;
            DumpNode(vc.transform, 0, ref lines);
            return lines;
        }

        // ClientWork subtrees backing the reward / gift screens whose labels
        // live only in data (login bonus sheets, bonus stamps, gift box).
        private static readonly string[] DataRoots = { "LoginBonus", "Logbo", "Box", "Shop.product_list", "DuelChallenge.top.data.list", "Information.page.top.now.list", "Information.page.top.old.list" };
        private const int MaxDictEntries = 40;

        /// <summary>
        /// Debug only (F6): dumps the ClientWork top-level keys and the
        /// reward-related subtrees to the log.
        /// </summary>
        public static void DumpClientWork()
        {
            try
            {
                var root = Il2CppYgomSystem.Utility.ClientWork.getByJsonPath("")
                    ?.TryCast<Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object>>();
                if (root != null)
                {
                    var keys = new List<string>();
                    foreach (var e in root) keys.Add(e.Key);
                    MelonLogger.Msg($"[Dump] ClientWork keys: {string.Join(", ", keys)}");
                }
                foreach (var path in DataRoots)
                    DumpData(path, Il2CppYgomSystem.Utility.ClientWork.getByJsonPath(path), 0);
                ScreenReader.Say(Loc.Get("debug_dump_done", DataRoots.Length));
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dump] ClientWork error: {ex.Message}");
                ScreenReader.Say(Loc.Get("debug_dump_failed"));
            }
        }

        /// <summary>
        /// Banner menus (Duel Studio etc.): logs the ClientWork list behind
        /// the menu and each banner's id fields — the banners are image-only.
        /// </summary>
        private static void DumpListMenu(Il2CppYgomSystem.UI.ViewController vc)
        {
            try
            {
                var menu = vc.TryCast<Il2CppYgomGame.Menu.ListMenuViewController>();
                if (menu == null) return;
                string listPath = menu.GetJsonPathList();
                string settingPath = menu.GetJsonPathSetting();
                MelonLogger.Msg($"[Dump] ListMenu list={listPath} setting={settingPath}");
                if (!string.IsNullOrEmpty(listPath))
                    DumpData(listPath, Il2CppYgomSystem.Utility.ClientWork.getByJsonPath(listPath), 0);
                if (!string.IsNullOrEmpty(settingPath))
                    DumpData(settingPath, Il2CppYgomSystem.Utility.ClientWork.getByJsonPath(settingPath), 0);
                foreach (var b in vc.GetComponentsInChildren<Il2CppYgomGame.Menu.ListMenuBanner>(false))
                {
                    int infos = b.InfoList?.Count ?? -1;
                    MelonLogger.Msg($"[Dump] banner id={b.BannerID} image={b.ImageID} type={b.OpenType} info={b.IsInformation} infoList={infos}");
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dump] list menu error: {ex.Message}");
            }
        }

        private static void DumpArgs(Il2CppYgomSystem.UI.ViewController vc)
        {
            try
            {
                var args = vc.Args;
                if (args == null) return;
                foreach (var entry in args)
                {
                    string v = entry.Value?.ToString() ?? "null";
                    MelonLogger.Msg($"[Dump] arg {entry.Key} = {Clip(v)}");
                    if (entry.Key == "src" && v.StartsWith("cwork://"))
                    {
                        string path = v.Substring("cwork://".Length);
                        DumpData(path, Il2CppYgomSystem.Utility.ClientWork.getByJsonPath(path), 0);
                    }
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Msg($"[Dump] args error: {ex.Message}");
            }
        }

        /// <summary>
        /// Writes a ClientWork value (dictionary / list / scalar) to the log,
        /// depth- and size-limited.
        /// </summary>
        public static void DumpData(string path, Il2CppSystem.Object obj, int depth)
        {
            string indent = new string(' ', depth * 2);
            if (obj == null)
            {
                MelonLogger.Msg($"[Dump] data {indent}{path} = null");
                return;
            }

            var dict = obj.TryCast<Il2CppSystem.Collections.Generic.Dictionary<string, Il2CppSystem.Object>>();
            if (dict != null)
            {
                MelonLogger.Msg($"[Dump] data {indent}{path} {{{dict.Count}}}");
                if (depth >= MaxDataDepth) return;
                int n = 0;
                foreach (var e in dict)
                {
                    if (n++ >= MaxDictEntries) { MelonLogger.Msg($"[Dump] data {indent}  ..."); break; }
                    DumpData(e.Key, e.Value, depth + 1);
                }
                return;
            }

            var list = obj.TryCast<Il2CppSystem.Collections.Generic.List<Il2CppSystem.Object>>();
            if (list != null)
            {
                MelonLogger.Msg($"[Dump] data {indent}{path} [{list.Count}]");
                if (depth >= MaxDataDepth) return;
                for (int i = 0; i < list.Count && i < MaxListItems; i++)
                    DumpData($"[{i}]", list[i], depth + 1);
                return;
            }

            MelonLogger.Msg($"[Dump] data {indent}{path} = {Clip(ScalarText(obj))}");
        }

        /// <summary>Boxed numbers print as pointers through ToString; unbox them.</summary>
        private static string ScalarText(Il2CppSystem.Object obj)
        {
            try
            {
                switch (obj.GetIl2CppType()?.Name)
                {
                    case "Int32": return obj.Unbox<int>().ToString();
                    case "Int64": return obj.Unbox<long>().ToString();
                    case "UInt32": return obj.Unbox<uint>().ToString();
                    case "Boolean": return obj.Unbox<bool>().ToString();
                    case "Single": return obj.Unbox<float>().ToString();
                    case "Double": return obj.Unbox<double>().ToString();
                }
            }
            catch { }
            return obj.ToString();
        }

        private static void DumpNode(Transform t, int depth, ref int lines)
        {
            if (t == null || lines >= MaxLines) return;
            lines++;

            var go = t.gameObject;
            var sb = new StringBuilder();
            sb.Append(new string(' ', depth * 2)).Append(go.name);
            if (!go.activeSelf) sb.Append(" [off]");

            try
            {
                var text = go.GetComponent<Text>();
                if (text != null && !string.IsNullOrEmpty(text.text))
                    sb.Append($" text=\"{Clip(text.text)}\"");
                var accessor = go.GetComponent<Il2CppYgomSystem.UI.YgomTextAccessor>();
                if (accessor != null && !string.IsNullOrEmpty(accessor.text))
                    sb.Append($" yta=\"{Clip(accessor.text)}\"");
                var image = go.GetComponent<Image>();
                if (image != null && image.sprite != null)
                    sb.Append($" sprite={image.sprite.name}");
                var raw = go.GetComponent<RawImage>();
                if (raw != null && raw.texture != null)
                    sb.Append($" tex={raw.texture.name}");
                var comps = go.GetComponents<Component>();
                var names = new List<string>();
                foreach (var c in comps)
                {
                    string n = c?.GetIl2CppType()?.Name;
                    if (n != null && n != "RectTransform" && n != "Transform" && n != "CanvasRenderer")
                        names.Add(n);
                }
                if (names.Count > 0) sb.Append($" <{string.Join(",", names)}>");
                var sel = go.GetComponent<Selectable>();
                if (sel != null)
                    sb.Append(sel.interactable ? " [sel]" : " [sel-disabled]");
                var node = go.GetComponent<Il2CppYgomSystem.Htjson.HtjsonNode>();
                if (node != null && node.replaceParam != null && node.replaceParam.Count > 0)
                {
                    var kv = new List<string>();
                    foreach (var e in node.replaceParam)
                        kv.Add($"{e.Key}={Clip(e.Value?.ToString() ?? "null")}");
                    sb.Append($" rp{{{string.Join(", ", kv)}}}");
                }
            }
            catch (Exception ex)
            {
                sb.Append($" (read error: {ex.Message})");
            }

            MelonLogger.Msg("[Dump] " + sb);

            if (!go.activeSelf) return; // children of inactive nodes are noise
            for (int i = 0; i < t.childCount; i++)
                DumpNode(t.GetChild(i), depth + 1, ref lines);
        }

        private static string Clip(string s)
        {
            if (s == null) return "";
            s = s.Replace("\r", " ").Replace("\n", " | ");
            return s.Length > MaxValueLength ? s.Substring(0, MaxValueLength) + "…" : s;
        }
    }
}
