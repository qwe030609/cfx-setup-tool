using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CfxSetup.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Exceptions;
using FlaUI.UIA3;

namespace CfxSetup.Automation
{
    /// <summary>以 UI Automation 操作機台視窗。直接對元素設值與觸發，不移動滑鼠，也不模擬鍵盤。</summary>
    public sealed class FlaUiConnector : IUiConnector
    {
        public IUiSession Connect(RecipeWindow window)
        {
            var automation = new UIA3Automation();
            try
            {
                var found = automation.GetDesktop()
                    .FindAllChildren(cf => cf.ByAutomationId(window.AutomationId))
                    .Where(e => IsProcess(e.Properties.ProcessId.ValueOrDefault, window.Process))
                    .ToList();
                if (found.Count == 0)
                    throw new CfxFileException(IssueCodes.WindowNotFound, window.AutomationId, window.Process);
                if (found.Count > 1)
                    throw new CfxFileException(IssueCodes.MultipleWindows, window.AutomationId);
                return new FlaUiSession(automation, found[0]);
            }
            catch (Exception ex)
            {
                automation.Dispose();
                if (ex is CfxFileException)
                    throw;
                throw new CfxFileException(IssueCodes.UiError, ex.Message);
            }
        }

        private static bool IsProcess(int id, string name)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException)
            {
                return false;   // 程序剛好結束
            }
        }
    }

    internal sealed class FlaUiSession : IUiSession
    {
        private const int UiaTimeout = unchecked((int)0x80131505);
        private const int AccessDenied = unchecked((int)0x80070005);

        private readonly UIA3Automation _automation;
        private readonly AutomationElement _window;
        private readonly int _processId;

        public FlaUiSession(UIA3Automation automation, AutomationElement window)
        {
            _automation = automation;
            _window = window;
            _processId = window.Properties.ProcessId.Value;
        }

        public string GetValue(string automationId) => Use(automationId, e => e.Patterns.Value.Pattern.Value.Value ?? "");

        public void SetValue(string automationId, string value) => Use(automationId, e =>
        {
            var pattern = e.Patterns.Value.Pattern;
            if (pattern.IsReadOnly.ValueOrDefault)
                throw new CfxFileException(IssueCodes.ElementDisabled, automationId);
            pattern.SetValue(value);
            return true;
        });

        public bool IsChecked(string automationId) =>
            Use(automationId, e => e.Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On);

        public bool IsEnabled(string automationId) => Use(automationId, e => e.Properties.IsEnabled.Value);

        public void Click(string automationId) => Use(automationId, e =>
        {
            try
            {
                e.Patterns.Invoke.Pattern.Invoke();
            }
            catch (Exception ex) when (ex is TimeoutException || ex.HResult == UiaTimeout)
            {
                // 按鈕已送出，但目標程式忙碌（例如正在連線）而來不及回應；結果由後續的狀態檢查判斷
            }
            return true;
        });

        public IReadOnlyDictionary<IntPtr, string> GetWindows()
        {
            try
            {
                var windows = new Dictionary<IntPtr, string>();
                foreach (var element in _automation.GetDesktop().FindAllChildren(cf => cf.ByProcessId(_processId)))
                {
                    var handle = element.Properties.NativeWindowHandle.ValueOrDefault;
                    if (handle != IntPtr.Zero)
                        windows[handle] = element.Properties.Name.ValueOrDefault ?? "";
                }
                return windows;
            }
            catch (Exception ex)
            {
                throw new CfxFileException(IssueCodes.UiError, ex.Message);
            }
        }

        /// <summary>每次都重新尋找元素，並確認剛好只有一個，再執行操作。</summary>
        private T Use<T>(string automationId, Func<AutomationElement, T> action)
        {
            try
            {
                var found = _window.FindAllDescendants(cf => cf.ByAutomationId(automationId));
                if (found.Length == 0)
                    throw new CfxFileException(IssueCodes.ElementNotFound, automationId);
                if (found.Length > 1)
                    throw new CfxFileException(IssueCodes.MultipleElements, automationId);
                return action(found[0]);
            }
            catch (PatternNotSupportedException)
            {
                throw new CfxFileException(IssueCodes.ElementNotFound, automationId);
            }
            catch (ElementNotEnabledException)
            {
                throw new CfxFileException(IssueCodes.ElementDisabled, automationId);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex.HResult == AccessDenied)
            {
                throw new CfxFileException(IssueCodes.AccessDenied, automationId);
            }
            catch (Exception ex) when (!(ex is CfxFileException))
            {
                // 目標程式可能隨時關閉；一律轉成可顯示的錯誤，讓執行流程停在這一步
                throw new CfxFileException(IssueCodes.UiError, automationId + ": " + ex.Message);
            }
        }

        public void Dispose() => _automation.Dispose();
    }
}
