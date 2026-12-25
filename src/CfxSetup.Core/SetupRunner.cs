using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CfxSetup.Core
{
    public sealed class FieldDiff
    {
        public string Label { get; }
        public string AutomationId { get; }
        public RecipeFieldType Type { get; }
        public string Current { get; }
        public string New { get; }
        public bool Changed => Current != New;

        public FieldDiff(string label, string automationId, RecipeFieldType type, string current, string @new)
        {
            Label = label;
            AutomationId = automationId;
            Type = type;
            Current = current;
            New = @new;
        }

        public FieldDiff Reverse() => new FieldDiff(Label, AutomationId, Type, New, Current);
    }

    /// <summary>執行過程的一筆紀錄；文字由語言檔決定。</summary>
    public sealed class RunEvent
    {
        public string Key { get; }
        public object[] Args { get; }

        public RunEvent(string key, params object[] args)
        {
            Key = key;
            Args = args;
        }
    }

    public sealed class RunResult
    {
        /// <summary>null 表示成功。</summary>
        public Issue? Error { get; }

        /// <summary>是否已按過任何按鈕。還原時用來判斷只要改回欄位，還是需要重跑整個流程。</summary>
        public bool ButtonsPressed { get; }

        /// <summary>設定都已寫入，但最後沒有連上 SIE；只有允許離線設定時才會出現。</summary>
        public bool NotConnected { get; }

        public RunResult(Issue? error, bool buttonsPressed, bool notConnected = false)
        {
            NotConnected = notConnected;
            Error = error;
            ButtonsPressed = buttonsPressed;
        }
    }

    /// <summary>依 recipe 設定一台機台。任何一步不如預期就停止，不會跳過或自動重試。</summary>
    public sealed class SetupRunner
    {
        private const int PollMs = 200;
        private const int OfflineTimeoutMs = 10000;
        private const int DialogWaitMs = 1500;
        private const int MaxDialogs = 5;
        private bool _notConnected;
        private bool _clicked;
        private int _dialogs;
        private const int ReadBackTimeoutMs = 2000;
        private const int WindowSettleMs = 600;

        private readonly IUiSession _ui;
        private readonly Recipe _recipe;
        private readonly Action<RunEvent> _report;
        private readonly Action<int> _delay;

        public SetupRunner(IUiSession ui, Recipe recipe, Action<RunEvent> report, Action<int>? delay = null)
        {
            _ui = ui;
            _recipe = recipe;
            _report = report;
            _delay = delay ?? Thread.Sleep;
        }

        /// <summary>讀取目前值並算出差異，不做任何修改。</summary>
        public static IReadOnlyList<FieldDiff> Compare(IUiSession ui, Recipe recipe, DeviceFile device, DeviceSetup setup)
        {
            return recipe.Fields.Select(f => new FieldDiff(
                f.Label, f.AutomationId, f.Type, Read(ui, f.Type, f.AutomationId), Variables.Expand(f.Value, device, setup))).ToList();
        }

        /// <summary>執行結束後讀取實際值供顯示；讀不到的欄位為 null，不影響執行結果。</summary>
        public static IReadOnlyList<string?> ReadActual(IUiSession ui, IEnumerable<FieldDiff> fields) =>
            fields.Select(f =>
            {
                try
                {
                    return (string?)Read(ui, f.Type, f.AutomationId);
                }
                catch (CfxFileException)
                {
                    return null;
                }
            }).ToList();

        private static string Read(IUiSession ui, RecipeFieldType type, string automationId) =>
            type == RecipeFieldType.Text ? ui.GetValue(automationId)
            : ui.IsChecked(automationId) ? RecipeField.On : RecipeField.Off;

        /// <param name="fieldsOnly">只改欄位、不按按鈕。用於還原尚未生效的變更。</param>
        /// <param name="allowOffline">SIE 尚未架設：最後一步等不到連線時，不視為失敗。</param>
        public RunResult Run(IReadOnlyList<FieldDiff> fields, bool fieldsOnly, CancellationToken cancel, bool allowOffline = false)
        {
            _notConnected = _clicked = false;
            _dialogs = 0;
            bool pressed = false;
            try
            {
                var known = _ui.GetWindows();

                if (!fieldsOnly)
                    Execute(_recipe.Before, known, cancel, ref pressed, null);
                foreach (var field in fields.Where(f => f.Changed))
                {
                    Guard(known, cancel);
                    var unlock = _recipe.Fields.Single(f => f.AutomationId == field.AutomationId).Unlock;
                    if (unlock != null)
                    {
                        _report(new RunEvent("run_unlock", field.Label));
                        _ui.Unlock(field.AutomationId, unlock);
                        Guard(known, cancel);
                    }
                    if (!Poll(() => _ui.IsEnabled(field.AutomationId), ReadBackTimeoutMs, cancel))
                        throw new CfxFileException(IssueCodes.ElementDisabled, field.Label);
                    _report(new RunEvent("run_set", field.Label, field.New));
                    if (field.Type == RecipeFieldType.CheckBox)
                        _ui.SetChecked(field.AutomationId, field.New == RecipeField.On);
                    else
                        _ui.SetValue(field.AutomationId, field.New);
                    ReadBack(field, cancel);
                }

                // 按任何按鈕之前，全部欄位再核對一次，包含沒有變更的欄位
                VerifyAll(fields, known, cancel);

                if (!fieldsOnly)
                {
                    Execute(_recipe.Actions, known, cancel, ref pressed, allowOffline ? _recipe.Actions.LastOrDefault() : null);
                    VerifyAll(fields, known, cancel);
                    // 提示可能比連線狀態晚一點出現
                    for (int waited = 0; _recipe.DismissDialogs && waited < DialogWaitMs; waited += PollMs)
                    {
                        Guard(known, cancel);
                        _delay(PollMs);
                    }
                }
                return new RunResult(null, pressed, _notConnected);
            }
            catch (CfxFileException ex)
            {
                return new RunResult(ex.Issue, pressed);
            }
            catch (OperationCanceledException)
            {
                return new RunResult(Issue.Error(IssueCodes.Cancelled), pressed);
            }
        }

        private void Execute(IEnumerable<RecipeAction> actions, IReadOnlyDictionary<IntPtr, string> known,
            CancellationToken cancel, ref bool pressed, RecipeAction? optional)
        {
            foreach (var action in actions)
            {
                Guard(known, cancel);
                if ((action.OnlyIfChecked != null && !_ui.IsChecked(action.OnlyIfChecked))
                    || (action.OnlyIfEnabled && !_ui.IsEnabled(action.AutomationId)))
                {
                    _report(new RunEvent("run_skip", action.Label));
                }
                else if (action.Type == RecipeActionType.Click)
                {
                    WaitFor(() => _ui.IsEnabled(action.AutomationId), action, known, cancel, IssueCodes.ElementDisabled);
                    _report(new RunEvent("run_click", action.Label));
                    pressed = _clicked = true;
                    _ui.Click(action.AutomationId);
                }
                else if (action == optional)
                {
                    _report(new RunEvent("run_wait_offline", action.Label));
                    _notConnected = !Poll(() =>
                    {
                        Guard(known, cancel);
                        return action.Type == RecipeActionType.WaitEnabled ? _ui.IsEnabled(action.AutomationId)
                            : _ui.IsChecked(action.AutomationId) == (action.Type == RecipeActionType.WaitChecked);
                    }, Math.Min(action.TimeoutMs, OfflineTimeoutMs), cancel);
                }
                else if (action.Type == RecipeActionType.WaitEnabled)
                {
                    _report(new RunEvent("run_wait_enabled", action.Label));
                    WaitFor(() => _ui.IsEnabled(action.AutomationId), action, known, cancel, IssueCodes.WaitTimeout);
                }
                else
                {
                    bool expected = action.Type == RecipeActionType.WaitChecked;
                    _report(new RunEvent(expected ? "run_wait_on" : "run_wait_off", action.Label));
                    WaitFor(() => _ui.IsChecked(action.AutomationId) == expected, action, known, cancel, IssueCodes.WaitTimeout);
                }
            }
        }

        private void VerifyAll(IEnumerable<FieldDiff> fields, IReadOnlyDictionary<IntPtr, string> known, CancellationToken cancel)
        {
            Guard(known, cancel);
            _report(new RunEvent("run_verify"));
            foreach (var field in fields)
                ReadBack(field, cancel);
        }

        private void ReadBack(FieldDiff field, CancellationToken cancel)
        {
            string actual = "";
            if (!Poll(() => (actual = Read(_ui, field.Type, field.AutomationId)) == field.New, ReadBackTimeoutMs, cancel))
                throw new CfxFileException(IssueCodes.ReadBackMismatch, field.Label, field.New, actual);
        }

        private void WaitFor(Func<bool> condition, RecipeAction action, IReadOnlyDictionary<IntPtr, string> known,
            CancellationToken cancel, string code)
        {
            bool met = Poll(() =>
            {
                Guard(known, cancel);
                return condition();
            }, action.TimeoutMs, cancel);
            if (!met)
                throw new CfxFileException(code, action.Label);
        }

        private bool Poll(Func<bool> condition, int timeoutMs, CancellationToken cancel)
        {
            for (int waited = 0; ; waited += PollMs)
            {
                cancel.ThrowIfCancellationRequested();
                if (condition())
                    return true;
                if (waited >= timeoutMs)
                    return false;
                _delay(PollMs);
            }
        }

        /// <summary>每個動作前檢查：使用者是否要求停止、是否跳出新的視窗。</summary>
        private void Guard(IReadOnlyDictionary<IntPtr, string> known, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var extra = NewWindows(known);
            for (int waited = 0; extra.Count > 0; waited += PollMs)
            {
                if (extra.Keys.Any(TryDismiss))
                {
                    _delay(PollMs);
                    extra = NewWindows(known);
                    waited = 0;
                    continue;
                }
                if (waited >= WindowSettleMs)
                {
                    string message = _ui.ReadDialog(extra.Keys.First())?.Message ?? "";
                    throw new CfxFileException(IssueCodes.UnexpectedWindow, message.Length > 0 ? message : extra.Values.First());
                }
                // 對話框會一直停在畫面上；提示文字之類的短暫視窗則會自己消失
                _report(new RunEvent("run_window", extra.Values.First()));
                _delay(PollMs);
                cancel.ThrowIfCancellationRequested();
                extra = NewWindows(known);
            }
        }

        /// <summary>只處理按下按鈕之後的提示；其他時候跳出的視窗與這次設定無關，要由人判斷。</summary>
        private bool TryDismiss(IntPtr window)
        {
            if (!_recipe.DismissDialogs || !_clicked || _dialogs >= MaxDialogs)
                return false;
            var dialog = _ui.ReadDialog(window);
            if (dialog?.ConfirmButton == null || dialog.LooksFailed)
                return false;
            _dialogs++;
            _report(new RunEvent("run_dialog", dialog.ConfirmButton, dialog.Message));
            _ui.PressDialog(window, dialog.ConfirmButton);
            return true;
        }

        private Dictionary<IntPtr, string> NewWindows(IReadOnlyDictionary<IntPtr, string> known) =>
            _ui.GetWindows().Where(w => !known.ContainsKey(w.Key)).ToDictionary(w => w.Key, w => w.Value);
    }
}
