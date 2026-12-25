using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CfxSetup.Core
{
    /// <summary>使用者在機台程式上點的一下，已換算成可以重新找到的元素。</summary>
    public sealed class RecordedClick
    {
        public string Process { get; }
        public IntPtr Window { get; }
        public RecipeOpenStep Step { get; }

        public RecordedClick(string process, IntPtr window, RecipeOpenStep step)
        {
            Process = process;
            Window = window;
            Step = step;
        }
    }

    /// <summary>將錄到的點擊整理成開啟設定視窗的步驟。</summary>
    public static class OpenRecording
    {
        // 標題後面的版本號每次更新都會變，只保留前面的文字
        private static readonly Regex VersionSuffix = new Regex(@"\s*[Vv]?[0-9]+(\.[0-9]+)+.*\z", RegexOptions.CultureInvariant);

        /// <summary>只取目標程式中、點進目標視窗之前的點擊；沒有可用的步驟時為 null。</summary>
        public static RecipeOpen? Build(IEnumerable<RecordedClick> clicks, string process, IntPtr target)
        {
            var steps = new List<RecipeOpenStep>();
            foreach (var click in clicks
                         .Where(c => string.Equals(c.Process, process, StringComparison.OrdinalIgnoreCase))
                         .TakeWhile(c => c.Window != target))
            {
                var step = click.Step;
                if (step.AutomationId.Length == 0 && step.Name.Trim().Length == 0)
                    continue;   // 點在空白處，或沒有名稱的元素，無法重新找到
                var clean = new RecipeOpenStep
                {
                    Window = TitlePrefix(step.Window), Type = step.Type, AutomationId = step.AutomationId, Name = step.Name.Trim(),
                };
                if (steps.Count == 0 || !steps[steps.Count - 1].SameAs(clean))   // 連點兩下只算一次
                    steps.Add(clean);
            }
            return steps.Count == 0 ? null : new RecipeOpen { Steps = steps };
        }

        internal static string TitlePrefix(string title)
        {
            string prefix = VersionSuffix.Replace(title, "").Trim();
            return prefix.Length >= 3 ? prefix : title.Trim();
        }
    }

    /// <summary>機台程式跳出的提示視窗。</summary>
    public sealed class UiDialog
    {
        private static readonly string[] ConfirmNames = { "ok", "確定", "确定", "確認", "确认" };
        private static readonly string[] FailureWords =
        {
            "fail", "error", "timeout", "timed out", "unable", "cannot", "can't", "refused", "invalid", "unsuccess", "not ",
            "失敗", "失败", "錯誤", "错误", "逾時", "超时", "無法", "无法", "異常", "异常", "不成功", "未成功",
        };

        /// <summary>讀不到文字時為空字串。</summary>
        public string Message { get; }

        /// <summary>只有一個確定鈕、沒有其他選擇時才有值；有「是／否」之類的選擇必須由人決定。</summary>
        public string? ConfirmButton { get; }
        public bool LooksFailed { get; }

        public UiDialog(string message, IReadOnlyCollection<string> buttons)
        {
            Message = message;
            ConfirmButton = buttons.Count == 1 && ConfirmNames.Contains(StepPlanner.Normalize(buttons.First())) ? buttons.First() : null;
            LooksFailed = FailureWords.Any(w => message.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }

    public enum TidyResult { None, Closed, Minimized }

    public static class WindowTidy
    {
        /// <summary>
        /// 由主程式開啟的設定頁可以關閉；獨立的 CFX 客戶端關閉就會斷線，只能縮小；
        /// 其他視窗可能是機台主程式，不處理。
        /// </summary>
        public static TidyResult Decide(RecipeWindow window, string title) =>
            window.Open != null ? TidyResult.Closed
            : new[] { title, window.Title ?? "", window.AutomationId, window.Process }
                .Any(n => n.IndexOf("cfx", StringComparison.OrdinalIgnoreCase) >= 0) ? TidyResult.Minimized
            : TidyResult.None;
    }
}
