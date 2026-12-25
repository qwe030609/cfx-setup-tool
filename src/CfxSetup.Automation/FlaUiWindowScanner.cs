using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using CfxSetup.Core;
using CfxSetup.ViewModels;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CfxSetup.Automation
{
    internal static class RectangleExtensions
    {
        public static Box ToBox(this System.Drawing.Rectangle r) => new Box(r.Left, r.Top, r.Width, r.Height);
    }

    /// <summary>以 Windows UI Automation 讀取視窗內容。這個類別只讀取屬性，不呼叫任何會改變目標程式的方法。</summary>
    public sealed class FlaUiWindowScanner : IWindowScanner
    {
        private const int MaxElements = 5000;

        public IReadOnlyList<WindowInfo> GetWindows()
        {
            int self = Process.GetCurrentProcess().Id;
            using var automation = new UIA3Automation();
            return ProcessWindows.GetAll()
                .Where(w => w.ProcessId != self)
                .Select(w => new WindowInfo(w.Handle, w.Title, AutomationId(automation, w.Handle), ProcessName(w.ProcessId)))
                .OrderBy(w => w.ProcessName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private static string AutomationId(UIA3Automation automation, IntPtr handle)
        {
            try
            {
                return automation.FromHandle(handle).Properties.AutomationId.ValueOrDefault ?? "";
            }
            catch (Exception)
            {
                return "";   // 列出清單時視窗可能剛好關閉，不影響其他視窗
            }
        }

        public ElementInfo Scan(WindowInfo window)
        {
            using var automation = new UIA3Automation();
            int remaining = MaxElements;
            return Read(automation.FromHandle(window.Handle), ref remaining, ControlChildren);
        }

        public IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window)
        {
            using var automation = new UIA3Automation();
            var windows = ProcessWindows.GetAll();
            var target = windows.FirstOrDefault(w => w.Handle == window.Handle);
            var result = new List<RelatedWindow>();
            if (target == null)
                return result;
            foreach (var other in windows.Where(w => w.ProcessId == target.ProcessId && w.Handle != window.Handle))
            {
                try
                {
                    int remaining = MaxElements;
                    var root = Read(automation.FromHandle(other.Handle), ref remaining, ControlChildren);
                    result.Add(new RelatedWindow(root.AutomationId, root));
                }
                catch (Exception)
                {
                    // 讀不到的視窗略過；找不到選單或鍵盤時，使用者仍可手動處理
                }
            }
            return result;
        }

        public string Diagnose(WindowInfo window)
        {
            var text = new StringBuilder();
            using var automation = new UIA3Automation();
            var walker = automation.TreeWalkerFactory.GetRawViewWalker();

            Section(text, "Cursor", () =>
            {
                GetCursorPos(out var point);
                return Chain(automation.FromPoint(new System.Drawing.Point(point.X, point.Y)), walker);
            });
            Section(text, "Focus", () => Chain(automation.FocusedElement(), walker));
            Section(text, "Config files", () =>
            {
                string? exe = ProcessWindows.ExePath(window.Handle);
                if (exe == null)
                    return "(program path unavailable)";
                var folders = SearchFolders(exe);
                var found = ConfigFileSearch.Find(folders, ConfigFileSearch.CfxKeywords, TimeSpan.FromSeconds(60));
                return "Searched: " + string.Join(" ; ", folders) + Environment.NewLine + (found.Count == 0 ? "(none)" : string.Join(Environment.NewLine, found));
            });
            Section(text, "Raw tree", () =>
            {
                int remaining = MaxElements;
                return Read(automation.FromHandle(window.Handle), ref remaining, e => RawChildren(e, walker)).ToText();
            });
            return text.ToString();
        }

        /// <summary>程式資料夾、它的上一層，以及程式常用來存設定的位置。</summary>
        private static List<string> SearchFolders(string exe)
        {
            var folder = new DirectoryInfo(Path.GetDirectoryName(exe)!);
            var folders = new List<string> { folder.FullName };
            if (folder.Parent?.Parent != null)   // 上一層是磁碟根目錄時範圍太大
                folders.Add(folder.Parent.FullName);
            folders.AddRange(new[]
            {
                Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.MyDocuments,
            }.Select(Environment.GetFolderPath).Where(f => f.Length > 0));
            return folders;
        }

        public IDisposable StartTracking(out Func<string> report)
        {
            var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName);
            var tracker = new FileChangeTracker(drives);
            report = () => tracker.Report(ConfigFileSearch.CfxKeywords);
            return tracker;
        }

        /// <summary>各項互相獨立，其中一項失敗仍保留其他結果。</summary>
        private static void Section(StringBuilder text, string title, Func<string> read)
        {
            text.AppendLine("=== " + title + " ===");
            try
            {
                text.AppendLine(read());
            }
            catch (Exception ex)
            {
                text.AppendLine("(failed: " + ex.Message + ")");
            }
        }

        /// <summary>元素本身與所有上層，由內而外。</summary>
        private static string Chain(AutomationElement? element, ITreeWalker walker)
        {
            var text = new StringBuilder();
            for (int depth = 0; element != null && depth < 40; depth++, element = walker.GetParent(element))
            {
                int remaining = 1;
                var info = Read(element, ref remaining, _ => new AutomationElement[0]);
                string patterns = string.Join(",", element.GetSupportedPatterns().Select(p => p.Name));
                text.Append(info.ToText().TrimEnd()).Append(" Framework=").Append(element.Properties.FrameworkId.ValueOrDefault)
                    .Append(" Patterns=").AppendLine(patterns);
            }
            return text.ToString();
        }

        private static AutomationElement[] ControlChildren(AutomationElement element) => element.FindAllChildren();

        /// <summary>原始檢視：包含一般檢視會隱藏的元素。</summary>
        private static AutomationElement[] RawChildren(AutomationElement element, ITreeWalker walker)
        {
            var children = new List<AutomationElement>();
            for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
                children.Add(child);
            return children.ToArray();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint
        {
            public int X, Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out CursorPoint point);

        /// <summary>輸入框樣板裡的標題只有原始檢視看得到；沒有或讀不到時為空字串。</summary>
        private static string InnerTitle(AutomationElement edit, string? value)
        {
            try
            {
                var walker = edit.Automation.TreeWalkerFactory.GetRawViewWalker();
                var pending = new Queue<AutomationElement>(RawChildren(edit, walker));
                for (int visited = 0; pending.Count > 0 && visited < 50; visited++)
                {
                    var element = pending.Dequeue();
                    string name = (element.Properties.Name.ValueOrDefault ?? "").Trim();
                    if (element.Properties.ControlType.ValueOrDefault == ControlType.Text && name.Length > 0 && name != value)
                        return name;
                    foreach (var child in RawChildren(element, walker))
                        pending.Enqueue(child);
                }
            }
            catch (Exception ex) when (ex is COMException || ex is TimeoutException)
            {
                // 標題只是輔助資訊，讀不到時改用其他方式命名
            }
            return "";
        }

        private static ElementInfo Read(AutomationElement element, ref int remaining, Func<AutomationElement, AutomationElement[]> children)
        {
            remaining--;
            var properties = element.Properties;
            bool isPassword = properties.IsPassword.ValueOrDefault;
            var info = new ElementInfo
            {
                ControlType = properties.ControlType.ValueOrDefault.ToString(),
                AutomationId = properties.AutomationId.ValueOrDefault ?? "",
                Name = properties.Name.ValueOrDefault ?? "",
                ClassName = properties.ClassName.ValueOrDefault ?? "",
                IsEnabled = properties.IsEnabled.ValueOrDefault,
                Bounds = properties.BoundingRectangle.ValueOrDefault.ToBox(),
                Value = isPassword ? "***" : element.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault,
                ToggleState = element.Patterns.Toggle.PatternOrDefault?.ToggleState.ValueOrDefault.ToString(),
            };

            if (info.ControlType == "Edit" && info.AutomationId.Length == 0 && !isPassword)
                info.Title = InnerTitle(element, info.Value);

            foreach (var child in children(element))
            {
                if (remaining <= 0)
                {
                    info.Children.Add(new ElementInfo { ControlType = "...(truncated)", IsEnabled = true });
                    break;
                }
                try
                {
                    info.Children.Add(Read(child, ref remaining, children));
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is TimeoutException)
                {
                    // 掃描途中消失的元素，記錄下來並繼續
                    info.Children.Add(new ElementInfo { ControlType = "(unavailable)", Name = ex.Message, IsEnabled = true });
                }
            }
            return info;
        }

        private static string ProcessName(int id)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return "?";
            }
        }
    }
}
