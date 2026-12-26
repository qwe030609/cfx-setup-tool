using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>
    /// 對「使用者剛點選的輸入框」讀寫文字。滑鼠完全由使用者控制，這裡不移動也不點擊；
    /// 而且只在目標程式位於最前面時才送出按鍵。
    /// </summary>
    public interface IGuidedInput
    {
        /// <summary>等到使用者在目標程式中點了一下。取消時丟出 OperationCanceledException。</summary>
        void WaitClick(string process, CancellationToken cancel);

        /// <summary>複製目前輸入框的全部內容；游標不在輸入框裡時為 null。</summary>
        string? Read(string process);

        /// <summary>取代目前輸入框的全部內容。</summary>
        void Write(string process, string value);
    }

    /// <summary>逐步引導：需要填值的步驟由使用者點欄位、工具填寫並核對；其他步驟由使用者操作後按「完成」。</summary>
    public sealed class GuideViewModel : ObservableObject
    {
        private readonly IGuidedInput _input;
        private readonly IReadOnlyList<GuideStep> _steps;
        private readonly IReadOnlyList<string?> _values;
        private readonly string _process;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private TaskCompletionSource<bool>? _manual;
        private int _index;
        private string _status = "";
        private bool _isProblem;

        public Localizer Loc { get; }
        public RelayCommand DoneCommand { get; }
        public RelayCommand StopCommand { get; }

        /// <summary>與步驟相同順序；沒有填到的為 null。</summary>
        public string?[] Originals { get; }
        public string?[] Actuals { get; }

        /// <param name="values">每個步驟要填的值；由使用者操作的步驟為 null。</param>
        public GuideViewModel(IGuidedInput input, IReadOnlyList<GuideStep> steps, IReadOnlyList<string?> values, string process, Localizer loc)
        {
            _input = input;
            _steps = steps;
            _values = values;
            _process = process;
            Loc = loc;
            Originals = new string?[steps.Count];
            Actuals = new string?[steps.Count];
            DoneCommand = new RelayCommand(() => _manual?.TrySetResult(true), () => IsManual);
            StopCommand = new RelayCommand(Stop);
        }

        private GuideStep Step => _steps[Math.Min(_index, _steps.Count - 1)];
        public string Progress => Loc.Format("guide_progress", Math.Min(_index + 1, _steps.Count), _steps.Count);
        public string Title => Step.Label;
        public string Text => Step.TextFor(Loc.Language);
        public string Value => _values[Math.Min(_index, _steps.Count - 1)] ?? "";
        public bool IsManual => Step.Value == null;
        public bool IsFill => !IsManual;

        public string Status
        {
            get => _status;
            private set => Set(ref _status, value);
        }

        public bool IsProblem
        {
            get => _isProblem;
            private set => Set(ref _isProblem, value);
        }

        public void Stop()
        {
            _cancel.Cancel();
            _manual?.TrySetCanceled();
        }

        /// <summary>全部完成時回傳 true；使用者停止時回傳 false。</summary>
        public async Task<bool> RunAsync()
        {
            try
            {
                for (_index = 0; _index < _steps.Count; _index++)
                {
                    RaiseStep();
                    if (IsManual)
                    {
                        Show("", false);
                        _manual = new TaskCompletionSource<bool>();
                        DoneCommand.Refresh();
                        _cancel.Token.ThrowIfCancellationRequested();
                        await _manual.Task;
                    }
                    else
                    {
                        await FillAsync(_index);
                    }
                }
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private async Task FillAsync(int index)
        {
            string value = _values[index]!;
            string? doubtful = null;
            Show(Loc["guide_click"], false);
            while (true)
            {
                await Task.Run(() => _input.WaitClick(_process, _cancel.Token));
                _cancel.Token.ThrowIfCancellationRequested();
                string? original = await Task.Run(() => _input.Read(_process));
                if (original == null)
                {
                    Show(Loc["guide_not_text"], true);
                    continue;
                }
                // 剛填好的值出現在這裡，代表還停在上一格；直接覆寫會毀掉剛剛的設定
                int previous = Array.FindIndex(Actuals, 0, index, a => a != null && a.Length > 0 && a == original);
                if (previous >= 0 && original != value)
                {
                    Show(Loc.Format("guide_same_box", _steps[previous].Label), true);
                    continue;
                }
                if (original != value && original.Length > 0 && _steps[index].Expect is { } expect
                    && !Regex.IsMatch(original, expect, RegexOptions.CultureInvariant) && doubtful != original)
                {
                    doubtful = original;   // 再點一次相同內容的格子，視為使用者已確認
                    Show(Loc.Format("guide_doubt", original, _steps[index].Label), true);
                    continue;
                }

                string? actual = original;
                if (original != value)
                {
                    await Task.Run(() => _input.Write(_process, value));
                    actual = await Task.Run(() => _input.Read(_process));
                }
                Originals[index] = Originals[index] ?? original;
                if (actual == value)
                {
                    Actuals[index] = actual;
                    return;
                }
                Show(Loc.Format("guide_mismatch", actual ?? "?"), true);
            }
        }

        private void Show(string text, bool problem)
        {
            Status = text;
            IsProblem = problem;
        }

        private void RaiseStep()
        {
            foreach (string name in new[] { nameof(Progress), nameof(Title), nameof(Text), nameof(Value), nameof(IsManual), nameof(IsFill) })
                Raise(name);
            DoneCommand.Refresh();
        }
    }
}
