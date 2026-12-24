using System;
using System.Collections.Generic;
using System.Linq;

namespace CfxSetup.Core
{
    /// <summary>機台程式的其他視窗，用來尋找開啟設定視窗的選單，以及密碼鍵盤。</summary>
    public sealed class RelatedWindow
    {
        public string AutomationId { get; }
        public ElementInfo Root { get; }

        public RelatedWindow(string automationId, ElementInfo root)
        {
            AutomationId = automationId;
            Root = root;
        }
    }

    public static class RelatedWindows
    {
        private static readonly string[] WindowWords = { "form", "frm", "window", "dialog", "wnd" };
        private static readonly string[] EnterNames = { "enter", "ok", "確定", "确定", "確認", "确认" };
        private static readonly string[] CancelNames = { "cancel", "取消", "esc" };

        /// <summary>列出所有可以直接觸發的選單項目；看起來會讓設備動作或關閉程式的不列入。</summary>
        public static IReadOnlyList<RecipeOpen> Menus(IEnumerable<RelatedWindow> windows)
        {
            var result = new List<RecipeOpen>();
            foreach (var window in windows.Where(w => w.AutomationId.Length > 0))
            {
                var all = window.Root.SelfAndDescendants().ToList();
                foreach (var menu in all.Where(e => e.ControlType == "MenuBar" && e.AutomationId.Length > 0 && e.AutomationId != "SystemMenuBar"))
                {
                    if (all.Count(e => e.AutomationId == menu.AutomationId) == 1)
                        Collect(window.AutomationId, menu, menu, new List<string>(), result);
                }
            }
            return result;
        }

        private static void Collect(string windowId, ElementInfo menu, ElementInfo parent, List<string> path, List<RecipeOpen> result)
        {
            foreach (var item in parent.Children.Where(c => c.ControlType == "MenuItem"))
            {
                string name = item.Name.Trim();
                if (parent.Children.Count(c => c.Name.Trim() == name) != 1)
                    continue;   // 同一層有相同名稱，無法確定要選哪一個
                var here = path.Concat(new[] { name }).ToList();
                if (item.Children.Any(c => c.ControlType == "MenuItem"))
                    Collect(windowId, menu, item, here, result);
                else if (item.IsEnabled && !CandidateFinder.LooksDangerous(name))
                    result.Add(new RecipeOpen { WindowId = windowId, MenuId = menu.AutomationId, Path = here });
            }
        }

        /// <summary>名稱與視窗相同的選單，例如 "Machine Setup" 與 Form_MachineSetup。剛好一個才算找到。</summary>
        public static RecipeOpen? FindOpener(IEnumerable<RecipeOpen> menus, string windowId, string windowTitle)
        {
            var targets = new[] { windowId, windowTitle }.Select(Core).Where(n => n.Length >= 3).ToList();
            var found = menus.Where(m => targets.Contains(Core(m.Path.Last()))).ToList();
            return found.Count == 1 ? found[0] : null;
        }

        private static string Core(string name)
        {
            string text = StepPlanner.Normalize(name);
            foreach (string word in WindowWords)
            {
                if (text.StartsWith(word, StringComparison.Ordinal))
                    text = text.Substring(word.Length);
                if (text.EndsWith(word, StringComparison.Ordinal))
                    text = text.Substring(0, text.Length - word.Length);
            }
            return text;
        }

        /// <summary>辨識密碼鍵盤：有 0 到 9 的按鈕，以及確定與取消。密碼由呼叫端填入。</summary>
        public static RecipeUnlock? FindKeypad(IEnumerable<RelatedWindow> windows)
        {
            foreach (var window in windows.Where(w => w.AutomationId.Length > 0))
            {
                var names = window.Root.SelfAndDescendants().Where(e => e.ControlType == "Button").Select(e => e.Name.Trim()).ToList();
                bool hasDigits = Enumerable.Range(0, 10).All(d => names.Count(n => n == d.ToString()) == 1);
                string? enter = names.FirstOrDefault(n => EnterNames.Contains(StepPlanner.Normalize(n)));
                string? cancel = names.FirstOrDefault(n => CancelNames.Contains(StepPlanner.Normalize(n)));
                if (hasDigits && enter != null && cancel != null)
                    return new RecipeUnlock { WindowId = window.AutomationId, EnterButton = enter, CancelButton = cancel };
            }
            return null;
        }
    }
}
