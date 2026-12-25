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
                if (ProcessWindows.RestoreIfMinimized(found.Properties.NativeWindowHandle.ValueOrDefault))
                    Thread.Sleep(500);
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
            if (open.Steps != null)
            {
                RunSteps(automation, open.Steps, process, target);
                return;
            }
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

        /// <summary>執行錄製的步驟。中間視窗可能已經開著，所以從最後一個看得到的步驟開始。</summary>
        private static void RunSteps(UIA3Automation automation, IReadOnlyList<RecipeOpenStep> steps, string process, string target)
        {
            int start = steps.Count - 1;
            while (start > 0 && FindStep(automation, steps[start], process, target) == null)
                start--;
            for (int i = start; i < steps.Count; i++)
            {
                var step = steps[i];
                var element = WaitUntil(() => FindStep(automation, step, process, target), OpenTimeoutMs)
                    ?? throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + (step.Name.Length > 0 ? step.Name : step.AutomationId) + ")");
                if (step.Type == "MenuItem" && i == start)
                    BringWindowToFront(automation, element);   // 視窗不在最前面時，展開的選單會立刻收合
                bool hasNextMenu = i + 1 < steps.Count && step.Type == "MenuItem" && steps[i + 1].Type == "MenuItem";
                if (hasNextMenu && element.Patterns.ExpandCollapse.PatternOrDefault is { } expander)
                    expander.Expand();
                else
                    InvokeLater(element);
            }
        }

        /// <summary>可以操作且唯一的元素；同名的有多個時，以視窗標題區分。</summary>
        private static AutomationElement? FindStep(UIA3Automation automation, RecipeOpenStep step, string process, string target)
        {
            var type = (ControlType)Enum.Parse(typeof(ControlType), step.Type);
            var found = new List<KeyValuePair<AutomationElement, string>>();
            foreach (var window in Owned(automation, process, _ => true))
            {
                string title = window.Properties.Name.ValueOrDefault ?? "";
                foreach (var element in window.FindAllDescendants(cf => cf.ByControlType(type)))
                {
                    bool matches = step.AutomationId.Length > 0 ? element.Properties.AutomationId.ValueOrDefault == step.AutomationId
                        : (element.Properties.Name.ValueOrDefault ?? "").Trim() == step.Name && (step.Name.Length > 0 || IsAtPosition(automation, element, step));
                    // 附屬視窗的元素也會出現在主視窗底下，同一個元素只算一次；以附屬視窗的標題為準
                    int same = matches && element.Properties.IsEnabled.ValueOrDefault ? found.FindIndex(f => f.Key.Equals(element)) : -2;
                    if (same == -1)
                        found.Add(new KeyValuePair<AutomationElement, string>(element, title));
                    else if (same >= 0 && step.Window.Length > 0 && title.StartsWith(step.Window, StringComparison.Ordinal))
                        found[same] = new KeyValuePair<AutomationElement, string>(element, title);
                }
            }
            if (found.Count > 1)
                found = found.Where(f => step.Window.Length == 0 ? f.Value.Length == 0 : f.Value.StartsWith(step.Window, StringComparison.Ordinal)).ToList();
            if (found.Count > 1)
                throw new CfxFileException(IssueCodes.OpenFailed, target + " (" + step.Name + ")");
            return found.Select(f => f.Key).FirstOrDefault();
        }

        private static bool IsAtPosition(UIA3Automation automation, AutomationElement element, RecipeOpenStep step) =>
            automation.TreeWalkerFactory.GetControlViewWalker().GetParent(element) is { } parent
            && (step.Parent.Length == 0 || parent.Properties.AutomationId.ValueOrDefault == step.Parent)
            && ClickRecorder.PositionOf(element, parent) == step.Position;

        private static void BringWindowToFront(UIA3Automation automation, AutomationElement element)
        {
            var walker = automation.TreeWalkerFactory.GetControlViewWalker();
            for (AutomationElement? e = element; e != null; e = walker.GetParent(e))
            {
                if (e.Properties.ControlType.ValueOrDefault == ControlType.Window)
                {
                    ProcessWindows.BringToFront(e.Properties.NativeWindowHandle.ValueOrDefault);
                    return;
                }
            }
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
                else if (item.Patterns.SelectionItem.PatternOrDefault is { } selection)
                    selection.Select();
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

        public UiDialog? ReadDialog(IntPtr window)
        {
            if (!ProcessWindows.IsWindow(window))
                return null;
            try
            {
                var root = _automation.FromHandle(window);
                var buttons = DialogButtons(root).Select(NameOf).ToList();
                return new UiDialog(DialogText(root, buttons), buttons);
            }
            catch (Exception)
            {
                return null;   // 讀到一半關閉；仍然存在時會由呼叫端視為未預期的視窗
            }
        }

        /// <summary>有名稱的按鈕，不含標題列的關閉與縮放。</summary>
        private static List<AutomationElement> DialogButtons(AutomationElement root)
        {
            var titleBar = root.FindAllDescendants(cf => cf.ByControlType(ControlType.TitleBar))
                .SelectMany(t => t.FindAllDescendants()).ToList();
            return root.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
                .Where(b => NameOf(b).Length > 0 && !titleBar.Any(t => t.Equals(b))).ToList();
        }

        /// <summary>有些提示的文字畫在樣板裡，只有原始檢視讀得到，所以一律用原始檢視。</summary>
        private string DialogText(AutomationElement root, ICollection<string> buttons)
        {
            var walker = _automation.TreeWalkerFactory.GetRawViewWalker();
            var texts = new List<string>();
            var pending = new Queue<AutomationElement>(new[] { root });
            for (int visited = 0; pending.Count > 0 && visited < 200; visited++)
            {
                var element = pending.Dequeue();
                var type = element.Properties.ControlType.ValueOrDefault;
                string name = NameOf(element);
                if ((type == ControlType.Text || type == ControlType.Document || type == ControlType.Edit)
                    && name.Length > 0 && !buttons.Contains(name) && !texts.Contains(name))
                    texts.Add(name);
                for (var child = walker.GetFirstChild(element); child != null; child = walker.GetNextSibling(child))
                    pending.Enqueue(child);
            }
            string text = string.Join(" ", texts);
            return text.Length > 200 ? text.Substring(0, 200) : text;
        }

        public void PressDialog(IntPtr window, string button)
        {
            try
            {
                var found = DialogButtons(_automation.FromHandle(window)).Where(b => NameOf(b) == button).ToList();
                if (found.Count == 1)
                    Send(() => found[0].Patterns.Invoke.Pattern.Invoke());
            }
            catch (Exception)
            {
                // 視窗剛好關閉就已達到目的；沒有關閉時，呼叫端會再次發現它並停止
            }
        }

        public TidyResult Tidy(RecipeWindow window)
        {
            try
            {
                var handle = _window.Properties.NativeWindowHandle.ValueOrDefault;
                var result = WindowTidy.Decide(window, NameOf(_window));
                if (result == TidyResult.Minimized)
                    ProcessWindows.Minimize(handle);
                if (result != TidyResult.Closed)
                    return result;

                Send(() => _window.Patterns.Window.Pattern.Close());
                if (FlaUiConnector.WaitUntil(() => ProcessWindows.IsWindow(handle) && ProcessWindows.Get(_processId).ContainsKey(handle) ? null : "closed", 3000) == null)
                    throw new CfxFileException(IssueCodes.UiError, NameOf(_window));
                // 附屬在主視窗底下的中間視窗可以關閉；獨立的視窗可能是另一個主畫面，只縮小
                foreach (string title in window.Open!.IntermediateWindows())
                {
                    foreach (var other in ProcessWindows.GetAll().Where(w => w.ProcessId == _processId && w.Title.StartsWith(title, StringComparison.Ordinal)))
                    {
                        if (ProcessWindows.HasOwner(other.Handle))
                            Send(() => _automation.FromHandle(other.Handle).Patterns.Window.Pattern.Close());
                        else
                            ProcessWindows.Minimize(other.Handle);
                    }
                }
                return result;
            }
            catch (Exception ex) when (!(ex is CfxFileException))
            {
                throw new CfxFileException(IssueCodes.UiError, ex.Message);
            }
        }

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
