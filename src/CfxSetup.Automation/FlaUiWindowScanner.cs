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
    /// <summary>以 Windows UI Automation 讀取視窗內容。這個類別只讀取屬性，不呼叫任何會改變目標程式的方法。</summary>
    public sealed class FlaUiWindowScanner : IWindowScanner
    {
        private const int MaxElements = 5000;

        public IReadOnlyList<WindowInfo> GetWindows()
        {
            int self = Process.GetCurrentProcess().Id;
            using var automation = new UIA3Automation();
            return automation.GetDesktop().FindAllChildren()
                .Where(e => e.Properties.ProcessId.ValueOrDefault != self && IsVisible(e))
                .Select(e => new WindowInfo(
                    e.Properties.NativeWindowHandle.ValueOrDefault,
                    e.Properties.Name.ValueOrDefault ?? "",
                    e.Properties.AutomationId.ValueOrDefault ?? "",
                    ProcessName(e.Properties.ProcessId.ValueOrDefault)))
                .Where(w => w.Handle != IntPtr.Zero)
                .OrderBy(w => w.ProcessName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        public ElementInfo Scan(WindowInfo window)
        {
            using var automation = new UIA3Automation();
            int remaining = MaxElements;
            return Read(automation.FromHandle(window.Handle), ref remaining);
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
                Bounds = Format(properties.BoundingRectangle.ValueOrDefault),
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

        /// <summary>只排除沒有大小的隱藏視窗；沒有標題的視窗要保留。</summary>
        private static bool IsVisible(AutomationElement element)
        {
            var bounds = element.Properties.BoundingRectangle.ValueOrDefault;
            return bounds.Width > 0 && bounds.Height > 0;
        }

        private static string Format(System.Drawing.Rectangle r) => $"{r.Left},{r.Top},{r.Width}x{r.Height}";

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
