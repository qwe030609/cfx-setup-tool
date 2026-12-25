using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    public sealed class WindowInfo
    {
        public IntPtr Handle { get; }
        public string Title { get; }
        public string AutomationId { get; }
        public string ProcessName { get; }

        public WindowInfo(IntPtr handle, string title, string automationId, string processName)
        {
            Handle = handle;
            Title = title;
            AutomationId = automationId;
            ProcessName = processName;
        }

        /// <summary>有些機台程式的主視窗沒有標題，這時改用 AutomationId 辨識。</summary>
        public override string ToString()
        {
            string name = Title.Trim().Length > 0 ? Title : AutomationId.Length > 0 ? "[" + AutomationId + "]" : "[-]";
            return $"{name}  ({ProcessName})";
        }
    }

    /// <summary>讀取其他程式的視窗內容。只讀取，不點擊也不輸入。</summary>
    public interface IWindowScanner
    {
        IReadOnlyList<WindowInfo> GetWindows();
        ElementInfo Scan(WindowInfo window);

        /// <summary>同一個程式的其他視窗，不包含 window 本身。</summary>
        IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window);

        /// <summary>收集判斷「為什麼讀不到欄位」所需的資訊，包含滑鼠所指與目前焦點的元素。只讀取。</summary>
        string Diagnose(WindowInfo window);

        /// <summary>開始記錄這台電腦上被寫入的檔案；呼叫 report 取得結果，Dispose 停止。</summary>
        IDisposable StartTracking(out Func<string> report);
    }

    /// <summary>記錄使用者在其他程式上點了哪些元素。只觀察，不攔截也不送出輸入。</summary>
    public interface IClickRecorder
    {
        /// <summary>clicked 與 opened（新出現的視窗）會從背景執行緒呼叫；Dispose 停止。</summary>
        IDisposable Start(Action<RecordedClick> clicked, Action<WindowInfo> opened);
    }

    /// <summary>視窗掃描：列出目標視窗的所有元素，用來建立 recipe 的定位資訊。</summary>
    public sealed class ScanViewModel : ObservableObject
    {
        private readonly IWindowScanner _scanner;
        private readonly IDialogs _dialogs;
        private WindowInfo? _selected;
        private bool _isBusy;
        private string _result = "";
        private int _count;
        private int _secondsLeft;
        private string _countdownKey = "scan_countdown";
        private bool _isDiagnosis;
        private readonly Func<int, Task> _delay;

        public Localizer Loc { get; }
        public IReadOnlyList<WindowInfo> Windows { get; private set; } = Array.Empty<WindowInfo>();
        public RelayCommand RefreshCommand { get; }
        public RelayCommand ScanCommand { get; }
        public RelayCommand DiagnoseCommand { get; }
        public RelayCommand TrackCommand { get; }
        public RelayCommand SaveCommand { get; }

        public ScanViewModel(IWindowScanner scanner, IDialogs dialogs, Localizer loc, Func<int, Task>? delay = null)
        {
            _delay = delay ?? Task.Delay;
            _scanner = scanner;
            _dialogs = dialogs;
            Loc = loc;
            RefreshCommand = new RelayCommand(async () => await RefreshAsync(), () => !IsBusy);
            ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsBusy && Selected != null);
            DiagnoseCommand = new RelayCommand(async () => await DiagnoseAsync(), () => !IsBusy && Selected != null);
            TrackCommand = new RelayCommand(async () => await TrackAsync(), () => !IsBusy);
            SaveCommand = new RelayCommand(Save, () => !IsBusy && Result.Length > 0);
            loc.LanguageChanged += (_, _) => Raise(nameof(StatusText));
        }

        public WindowInfo? Selected
        {
            get => _selected;
            set
            {
                if (Set(ref _selected, value))
                {
                    ScanCommand.Refresh();
                    DiagnoseCommand.Refresh();
                }
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (!Set(ref _isBusy, value))
                    return;
                Raise(nameof(StatusText));
                RefreshCommand.Refresh();
                ScanCommand.Refresh();
                DiagnoseCommand.Refresh();
                TrackCommand.Refresh();
                SaveCommand.Refresh();
            }
        }

        public string Result
        {
            get => _result;
            private set => Set(ref _result, value);
        }

        public string StatusText =>
            _secondsLeft > 0 ? Loc.Format(_countdownKey, _secondsLeft) : IsBusy ? Loc["scan_busy"] : _isDiagnosis ? Loc["scan_diagnosed"] : Result.Length > 0 ? Loc.Format("scan_count", _count) : "";

        public Task RefreshAsync() => RunAsync(async () =>
        {
            Windows = await Task.Run(() => _scanner.GetWindows());
            Raise(nameof(Windows));
            Selected = null;
        });

        public Task ScanAsync() => RunAsync(async () =>
        {
            var window = Selected!;
            Result = "";
            _isDiagnosis = false;
            // 讀取大型視窗可能需要數秒，放到背景執行，畫面才不會停住
            var root = await Task.Run(() => _scanner.Scan(window));
            _count = root.Count;
            Result = "Window: " + window + Environment.NewLine + root.ToText();
        });

        /// <summary>先倒數，讓使用者切到機台畫面並點選要檢查的欄位。</summary>
        public Task DiagnoseAsync() => RunAsync(async () =>
        {
            var window = Selected!;
            Result = "";
            _isDiagnosis = true;
            await CountdownAsync("scan_countdown", 8);
            Result = await Task.Run(() => _scanner.Diagnose(window));
        });

        /// <summary>使用者在倒數期間於機台程式按 Save，藉此找出設定寫到哪個檔案。</summary>
        public Task TrackAsync() => RunAsync(async () =>
        {
            Result = "";
            _isDiagnosis = true;
            using (_scanner.StartTracking(out var report))
            {
                await CountdownAsync("scan_track_countdown", 30);
                Result = await Task.Run(report);
            }
        });

        private async Task CountdownAsync(string key, int seconds)
        {
            _countdownKey = key;
            try
            {
                for (_secondsLeft = seconds; _secondsLeft > 0; _secondsLeft--)
                {
                    Raise(nameof(StatusText));
                    await _delay(1000);
                }
            }
            finally
            {
                _secondsLeft = 0;
                Raise(nameof(StatusText));
            }
        }

        private async Task RunAsync(Func<Task> work)
        {
            IsBusy = true;
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                // 目標程式可能隨時關閉或拒絕存取，任何失敗都只影響這次掃描
                _dialogs.ShowError(Loc["scan_failed"] + Environment.NewLine + ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void Save()
        {
            string? path = _dialogs.SaveTextFile("scan.txt");
            if (path == null)
                return;
            try
            {
                File.WriteAllText(path, Result, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _dialogs.ShowError(ex.Message);
            }
        }
    }
}
