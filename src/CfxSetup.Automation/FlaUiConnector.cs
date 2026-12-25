using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        private const int OpenTimeoutMs = 10000;

        public IUiSession Connect(RecipeWindow window)
        {
            var automation = new UIA3Automation();
            try
            {
                string shown = window.AutomationId.Length > 0 ? window.AutomationId : window.Title ?? "";
                var found = Find(automation, window);
                if (found == null && window.Open != null)
                {
                    Open(automation, window.Open, window.Process, shown);
                    found = WaitUntil(() => Find(automation, window), OpenTimeoutMs)
                        ?? throw new CfxFileException(IssueCodes.OpenFailed, shown);
                }
                if (found == null)
                    throw new CfxFileException(IssueCodes.WindowNotFound, shown, window.Process);
                return new FlaUiSession(automation, found);
            }
            catch (Exception ex)
            {
                automation.Dispose();
                if (ex is CfxFileException)
                    throw;
                throw new CfxFileException(IssueCodes.UiError, ex.Message);
            }
        }

        private static void Open(UIA3Automation automation, RecipeOpen open, string process, string target)
        {
            if (open.Via == null)
            {
                ClickMenu(FindMenu(automation, open, process, target), open, target);
                return;
            }
            var via = FindVia(automation, open.Via, process);
            if (via == null)
            {
                ClickMenu(FindMenu(automation, open, process, target), open, target);
                via = WaitUntil(() => FindVia(automation, open.Via, process), OpenTimeoutMs)
                    ?? throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + open.Via.Window + ")");
            }
            var buttons = via.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .Where(b => (b.Properties.Name.ValueOrDefault ?? "").Trim() == open.Via.Button.Trim()).ToList();
            if (buttons.Count != 1 || !buttons[0].Properties.IsEnabled.ValueOrDefault)
                throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + open.Via.Button + ")");
            InvokeLater(buttons[0]);
        }

        private static AutomationElement? FindVia(UIA3Automation automation, RecipeVia via, string process)
        {
            var found = Owned(automation, process, e => (e.Properties.Name.ValueOrDefault ?? "").StartsWith(via.Window, StringComparison.Ordinal));
            if (found.Count > 1)
                throw new CfxFileException(IssueCodes.MultipleWindows, via.Window);
            return found.FirstOrDefault();
        }

        private static AutomationElement FindMenu(UIA3Automation automation, RecipeOpen open, string process, string target)
        {
            if (open.WindowId.Length > 0)
            {
                var main = Find(automation, open.WindowId, process)
                    ?? throw new CfxFileException(IssueCodes.WindowNotFound, open.WindowId, process);
                var byId = main.FindAllDescendants(cf => cf.ByAutomationId(open.MenuId));
                return byId.Length == 1 ? byId[0] : throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + open.MenuId + ")");
            }
            // 主視窗沒有 ID 也可能沒有標題：找出唯一一個第一層名稱相符的選單
            foreach (var window in Owned(automation, process, _ => true))
            {
                var menus = window.FindAllDescendants(cf => cf.ByControlType(ControlType.Menu).Or(cf.ByControlType(ControlType.MenuBar)))
                    .Where(m => ChildrenNamed(m, open.Path[0]).Length == 1).ToList();
                if (menus.Count == 1)
                {
                    // 視窗不在最前面時，展開的選單會立刻收合
                    ProcessWindows.BringToFront(window.Properties.NativeWindowHandle.ValueOrDefault);
                    return menus[0];
                }
            }
            throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + open.Path[0] + ")");
        }

        private static AutomationElement[] ChildrenNamed(AutomationElement parent, string name) => parent.FindAllChildren()
            .Where(e => (e.Properties.Name.ValueOrDefault ?? "").Trim() == name.Trim()).ToArray();

        private static AutomationElement? Find(UIA3Automation automation, RecipeWindow window)
        {
            if (window.AutomationId.Length > 0)
                return Find(automation, window.AutomationId, window.Process);
            var found = automation.GetDesktop().FindAllChildren()
                .Where(e => (e.Properties.Name.ValueOrDefault ?? "") == window.Title && IsProcess(e.Properties.ProcessId.ValueOrDefault, window.Process))
                .ToList();
            if (found.Count == 0)
                found = Owned(automation, window.Process, e => (e.Properties.Name.ValueOrDefault ?? "") == window.Title);
            if (found.Count > 1)
                throw new CfxFileException(IssueCodes.MultipleWindows, window.Title ?? "");
            return found.FirstOrDefault();
        }

        private static AutomationElement? Find(UIA3Automation automation, string automationId, string process)
        {
            var found = automation.GetDesktop()
                .FindAllChildren(cf => cf.ByAutomationId(automationId))
                .Where(e => IsProcess(e.Properties.ProcessId.ValueOrDefault, process))
                .ToList();
            if (found.Count == 0)
                found = Owned(automation, process, e => (e.Properties.AutomationId.ValueOrDefault ?? "") == automationId);
            if (found.Count > 1)
                throw new CfxFileException(IssueCodes.MultipleWindows, automationId);
            return found.FirstOrDefault();
        }

        /// <summary>附屬在其他視窗底下的視窗不在桌面清單中，改由 Windows 的視窗清單尋找，與掃描使用的來源相同。</summary>
        private static List<AutomationElement> Owned(UIA3Automation automation, string process, Func<AutomationElement, bool> matches)
        {
            var found = new List<AutomationElement>();
            foreach (var window in ProcessWindows.GetAll().Where(w => IsProcess(w.ProcessId, process)))
            {
                try
                {
                    var element = automation.FromHandle(window.Handle);
                    if (matches(element))
                        found.Add(element);
                }
                catch (Exception)
                {
                    // 視窗剛好關閉，不影響其他視窗
                }
            }
            return found;
        }

        /// <summary>依名稱逐層找到選單項目並直接觸發，不使用座標。WPF 的下一層要展開後才存在，找不到時才展開。</summary>
        private static void ClickMenu(AutomationElement menu, RecipeOpen open, string target)
        {
            var item = menu;
            foreach (string name in open.Path)
            {
                var parent = item;
                var found = ChildrenNamed(parent, name);
                if (found.Length == 0 && parent.Patterns.ExpandCollapse.PatternOrDefault is { } expander)
                {
                    expander.Expand();
                    found = WaitUntil(() => ChildrenNamed(parent, name) is { Length: > 0 } shown ? shown : null, 3000) ?? found;
                }
                item = Single(found, name);
            }
            if (!item.Properties.IsEnabled.ValueOrDefault)
                throw new CfxFileException(IssueCodes.OpenFailed, target);

            InvokeLater(item);

            AutomationElement Single(AutomationElement[] found, string name) =>
                found.Length == 1 ? found[0] : throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + name + ")");
        }

        private static void InvokeLater(AutomationElement item)
        {
            // 若開啟的是強制回應視窗，觸發動作要等視窗關閉才會返回，所以不在這裡等它；
            // 是否成功由視窗有沒有出現來判斷
            Task.Run(() =>
            {
                var invoke = item.Patterns.Invoke.PatternOrDefault;
                if (invoke != null)
                    invoke.Invoke();
                else
                    item.Patterns.LegacyIAccessible.Pattern.DoDefaultAction();
            }).ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }

        internal static T? WaitUntil<T>(Func<T?> find, int timeoutMs) where T : class
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var result = find();
                if (result != null || watch.ElapsedMilliseconds > timeoutMs)
                    return result;
                Thread.Sleep(200);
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

        /// <summary>剛填寫、可能還沒交給程式的欄位。</summary>
        private AutomationElement? _pending;

        public FlaUiSession(UIA3Automation automation, AutomationElement window)
        {
            _automation = automation;
            _window = window;
            _processId = window.Properties.ProcessId.Value;
        }

        public string GetValue(string automationId) => Use(automationId, e => e.Patterns.Value.Pattern.Value.Value ?? "");

        public void Unlock(string automationId, RecipeUnlock unlock)
        {
            var handle = Use(automationId, e =>
            {
                e.Focus();
                return e.Properties.NativeWindowHandle.ValueOrDefault;
            });
            try
            {
                var pad = FlaUiConnector.WaitUntil(() => FindPad(unlock), 1000);
                if (pad == null && handle != IntPtr.Zero)
                {
                    ProcessWindows.PostClick(handle);   // 有些欄位要收到點擊才會要求密碼
                    pad = FlaUiConnector.WaitUntil(() => FindPad(unlock), 3000);
                }
                if (pad == null)
                    throw new InvalidOperationException("Keypad not shown");

                foreach (char digit in unlock.Password)
                    PressPad(pad, digit.ToString());
                PressPad(pad, unlock.EnterButton);
                if (FlaUiConnector.WaitUntil(() => FindPad(unlock) == null ? "closed" : null, 3000) == null)
                    throw new InvalidOperationException("Keypad still open");
            }
            catch (Exception)
            {
                // 原始例外可能含有按鍵內容，所以不往外傳
                ClosePad(unlock);
                throw new CfxFileException(IssueCodes.UnlockFailed, automationId);
            }
        }

        /// <summary>鍵盤是附屬視窗，可能在設定視窗底下，也可能直接在桌面底下。</summary>
        private AutomationElement? FindPad(RecipeUnlock unlock) =>
            _window.FindAllChildren(cf => cf.ByAutomationId(unlock.WindowId)).FirstOrDefault()
            ?? _automation.GetDesktop().FindAllChildren(cf => cf.ByAutomationId(unlock.WindowId))
                .FirstOrDefault(e => e.Properties.ProcessId.ValueOrDefault == _processId);

        private static void PressPad(AutomationElement pad, string name)
        {
            var found = pad.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .Where(b => (b.Properties.Name.ValueOrDefault ?? "").Trim() == name).ToList();
            if (found.Count != 1)
                throw new InvalidOperationException("Button not found");
            Send(() => found[0].Patterns.Invoke.Pattern.Invoke());
        }

        private void ClosePad(RecipeUnlock unlock)
        {
            try
            {
                var pad = FindPad(unlock);
                if (pad != null)
                    PressPad(pad, unlock.CancelButton);
            }
            catch (Exception)
            {
                // 已經要回報解鎖失敗；關不掉時由使用者自行處理
            }
        }

        public void SetValue(string automationId, string value) => Use(automationId, e =>
        {
            var pattern = e.Patterns.Value.Pattern;
            if (pattern.IsReadOnly.ValueOrDefault)
                throw new CfxFileException(IssueCodes.ElementDisabled, automationId);
            if (IsWpf(e))
            {
                // 取得焦點失敗時還沒有寫入任何內容，直接停止最安全
                if (!TryFocus(e))
                    throw new CfxFileException(IssueCodes.FocusFailed);
                _pending = e;
            }
            pattern.SetValue(value);
            return true;
        });

        public bool IsChecked(string automationId) =>
            Use(automationId, e => e.Patterns.Toggle.Pattern.ToggleState.Value == ToggleState.On);

        public void SetChecked(string automationId, bool value) => Use(automationId, e =>
        {
            var pattern = e.Patterns.Toggle.Pattern;
            if ((pattern.ToggleState.Value == ToggleState.On) != value)
                Send(() => pattern.Toggle());
            return true;
        });

        public bool IsEnabled(string automationId) => Use(automationId, e => e.Properties.IsEnabled.Value);

        public void Click(string automationId) => Use(automationId, e =>
        {
            if (IsWpf(e))
                CommitPending(e);
            Send(() => e.Patterns.Invoke.Pattern.Invoke());
            return true;
        });

        /// <summary>
        /// WPF 的輸入框通常在失去焦點時才把內容交給程式，所以要讓焦點實際移動。
        /// WinForms 不需要，而且移動焦點可能會觸發密碼鍵盤之類的行為。
        /// </summary>
        private static bool IsWpf(AutomationElement element) => element.Properties.FrameworkId.ValueOrDefault == "WPF";

        /// <summary>
        /// 視窗不在最前面時，WPF 會拒絕取得焦點，所以先把它帶到前面再試幾次。
        /// 視窗剛切換到前景時需要一點時間，第一次失敗是正常的。
        /// </summary>
        private bool TryFocus(AutomationElement element)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    element.Focus();
                    return true;
                }
                catch (Exception)
                {
                    ProcessWindows.BringToFront(_window.Properties.NativeWindowHandle.ValueOrDefault);
                    Thread.Sleep(200);
                }
            }
            return false;
        }

        /// <summary>確保上一個填寫的欄位已失去焦點。按鈕不能取得焦點時，改移到其他輸入框。</summary>
        private void CommitPending(AutomationElement button)
        {
            bool moved = TryFocus(button);
            if (!moved && _pending != null)
            {
                moved = OfTypes("Edit").Any(e => e.Properties.IsEnabled.ValueOrDefault
                    && !e.Equals(_pending) && TryFocus(e));
                if (!moved)
                    throw new CfxFileException(IssueCodes.FocusFailed);
            }
            _pending = null;
        }

        private static void Send(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) when (ex is TimeoutException || ex.HResult == UiaTimeout)
            {
                // 動作已送出，但目標程式忙碌（例如正在連線）而來不及回應；結果由後續的狀態檢查判斷
            }
        }

        public IReadOnlyDictionary<IntPtr, string> GetWindows() => ProcessWindows.Get(_processId);

        /// <summary>規則與 CandidateFinder 相同，見 Locator 的說明。</summary>
        private AutomationElement[] Resolve(string locator)
        {
            if (locator.StartsWith(Locator.NamePrefix, StringComparison.Ordinal))
            {
                string name = locator.Substring(Locator.NamePrefix.Length);
                return OfTypes(Locator.NamedTypes).Where(e => NameOf(e) == name).ToArray();
            }
            if (locator.StartsWith(Locator.EditPrefix, StringComparison.Ordinal))
            {
                var edits = OfTypes("Edit");
                int number = Locator.EditIndex(locator, edits.Length);
                return number < 0 ? Array.Empty<AutomationElement>() : new[] { edits[number] };
            }
            if (!locator.StartsWith(Locator.LabelPrefix, StringComparison.Ordinal))
                return _window.FindAllDescendants(cf => cf.ByAutomationId(locator));

            string text = locator.Substring(Locator.LabelPrefix.Length);
            var labels = OfTypes("Text").Where(e => NameOf(e) == text).ToArray();
            if (labels.Length != 1)
                return labels;   // 沒有或重複，由呼叫端回報
            var inputs = OfTypes(Locator.InputTypes);
            int index = Locator.NearestInput(labels[0].Properties.BoundingRectangle.ValueOrDefault.ToBox(),
                inputs.Select(e => e.Properties.BoundingRectangle.ValueOrDefault.ToBox()).ToList());
            return index < 0 ? Array.Empty<AutomationElement>() : new[] { inputs[index] };
        }

        private AutomationElement[] OfTypes(params string[] types) => types
            .SelectMany(t => _window.FindAllDescendants(cf => cf.ByControlType((ControlType)Enum.Parse(typeof(ControlType), t))))
            .ToArray();

        private static string NameOf(AutomationElement element) => (element.Properties.Name.ValueOrDefault ?? "").Trim();

        /// <summary>每次都重新尋找元素，並確認剛好只有一個，再執行操作。</summary>
        private T Use<T>(string automationId, Func<AutomationElement, T> action)
        {
            try
            {
                var found = Resolve(automationId);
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
