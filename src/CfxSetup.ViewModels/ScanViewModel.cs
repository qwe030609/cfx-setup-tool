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

        public Localizer Loc { get; }
        public IReadOnlyList<WindowInfo> Windows { get; private set; } = Array.Empty<WindowInfo>();
        public RelayCommand RefreshCommand { get; }
        public RelayCommand ScanCommand { get; }
        public RelayCommand SaveCommand { get; }

        public ScanViewModel(IWindowScanner scanner, IDialogs dialogs, Localizer loc)
        {
            _scanner = scanner;
            _dialogs = dialogs;
            Loc = loc;
            RefreshCommand = new RelayCommand(async () => await RefreshAsync(), () => !IsBusy);
            ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsBusy && Selected != null);
            SaveCommand = new RelayCommand(Save, () => !IsBusy && Result.Length > 0);
            loc.LanguageChanged += (_, _) => Raise(nameof(StatusText));
        }

        public WindowInfo? Selected
        {
            get => _selected;
            set
            {
                if (Set(ref _selected, value))
                    ScanCommand.Refresh();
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
                SaveCommand.Refresh();
            }
        }

        public string Result
        {
            get => _result;
            private set => Set(ref _result, value);
        }

        public string StatusText =>
            IsBusy ? Loc["scan_busy"] : Result.Length > 0 ? Loc.Format("scan_count", _count) : "";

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
            // 讀取大型視窗可能需要數秒，放到背景執行，畫面才不會停住
            var root = await Task.Run(() => _scanner.Scan(window));
            _count = root.Count;
            Result = "Window: " + window + Environment.NewLine + root.ToText();
        });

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
