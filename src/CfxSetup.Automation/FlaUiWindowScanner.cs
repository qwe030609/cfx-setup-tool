using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CfxSetup.Core;
using CfxSetup.ViewModels;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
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
            return Read(automation.FromHandle(window.Handle), ref remaining);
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
                    var root = Read(automation.FromHandle(other.Handle), ref remaining);
                    result.Add(new RelatedWindow(root.AutomationId, root));
                }
                catch (Exception)
                {
                    // 讀不到的視窗略過；找不到選單或鍵盤時，使用者仍可手動處理
                }
            }
            return result;
        }

        private static ElementInfo Read(AutomationElement element, ref int remaining)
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

            foreach (var child in element.FindAllChildren())
            {
                if (remaining <= 0)
                {
                    info.Children.Add(new ElementInfo { ControlType = "...(truncated)", IsEnabled = true });
                    break;
                }
                try
                {
                    info.Children.Add(Read(child, ref remaining));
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
