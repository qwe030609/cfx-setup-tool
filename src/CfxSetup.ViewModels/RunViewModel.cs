using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>設定檔清單的一項。</summary>
    public sealed class ConfigFile
    {
        public string Path { get; }
        public string EquipmentId { get; }
        public bool IsThisComputer { get; }
        public string Text { get; }

        public ConfigFile(string path, DeviceFile device, bool isThisComputer)
        {
            Path = path;
            EquipmentId = device.EquipmentId;
            IsThisComputer = isThisComputer;
            Text = $"{(isThisComputer ? "★ " : "")}{device.EquipmentId}    {device.Setup!.MachineType}    {device.LineName}    {AmqpEndpoint.Parse(device.NetworkUri)?.Host}{(device.CreatedFrom == null ? "" : "    *")}";
        }

        public override string ToString() => Text;
    }

    /// <summary>核對表的一列。執行後加上實際讀回的結果。</summary>
    public sealed class FieldRow
    {
        public FieldDiff Diff { get; }
        public bool IsCorrect { get; }
        public bool IsWrong { get; }
        public string ResultText { get; } = "";

        public FieldRow(FieldDiff diff) => Diff = diff;

        public FieldRow(FieldDiff diff, string? actual) : this(diff)
        {
            IsCorrect = actual == diff.New;
            IsWrong = !IsCorrect;
            ResultText = (IsCorrect ? "✓ " : "✕ ") + (actual ?? "?");
        }
    }

    /// <summary>執行設定：選擇檔案 → 比對 → 確認停機 → 執行 → 核對。</summary>
    public sealed class RunViewModel : ObservableObject
    {
        private readonly RecipeStore _recipes;
        private readonly IUiConnector _connector;
        private readonly IDialogs _dialogs;
        private readonly Func<IReadOnlyCollection<string>> _localNames;
        private readonly string _logFolder;
        private readonly Action<int>? _delay;

        private ConfigFile? _selectedFile;
        private DeviceFile? _device;
        private Recipe? _recipe;
        private IReadOnlyList<FieldDiff> _fields = Array.Empty<FieldDiff>();
        private IReadOnlyList<FieldDiff> _backup = Array.Empty<FieldDiff>();
        private bool _backupNeedsButtons;
        private IReadOnlyList<string?>? _actual;
        private bool _isCompared;
        private bool _isStopped;
        private bool _allowOffline;
        private bool _isBusy;
        private bool? _succeeded;
        private bool _notConnected;
        private string _resultText = "";
        private CancellationTokenSource? _cancel;

        public Localizer Loc { get; }
        public ObservableCollection<string> Log { get; } = new ObservableCollection<string>();
        public RelayCommand OpenCommand { get; }
        public RelayCommand CompareCommand { get; }
        public RelayCommand StartCommand { get; }
        public RelayCommand StopCommand { get; }
        public RelayCommand RestoreCommand { get; }

        /// <param name="localNames">這台電腦的名稱與 IP，用來確認檔案沒有拿錯。</param>
        public RunViewModel(RecipeStore recipes, IUiConnector connector, IDialogs dialogs, Localizer loc,
            Func<IReadOnlyCollection<string>> localNames, string logFolder, Action<int>? delay = null)
        {
            _recipes = recipes;
            _connector = connector;
            _dialogs = dialogs;
            _localNames = localNames;
            _logFolder = logFolder;
            _delay = delay;
            Loc = loc;
            OpenCommand = new RelayCommand(async () => await BrowseAsync(), () => !IsBusy);
            CompareCommand = new RelayCommand(async () => await CompareAsync(), () => !IsBusy && _device != null);
            StartCommand = new RelayCommand(async () => await StartAsync(), () => !IsBusy && IsStopped && _isCompared);
            StopCommand = new RelayCommand(() => _cancel?.Cancel(), () => IsBusy && _cancel != null);
            RestoreCommand = new RelayCommand(async () => await RestoreAsync(), () => !IsBusy && _backup.Any(f => f.Changed));
            loc.LanguageChanged += (_, _) => RaiseAll();
        }

        /// <summary>設定檔資料夾中的檔案，屬於這台電腦的排在最前面。</summary>
        public IReadOnlyList<ConfigFile> ConfigFiles { get; private set; } = Array.Empty<ConfigFile>();

        /// <summary>選擇後立即讀取並比對。</summary>
        public ConfigFile? SelectedFile
        {
            get => _selectedFile;
            set
            {
                if (IsBusy || !Set(ref _selectedFile, value) || value == null)
                    return;
                _ = OpenAsync(value.Path);
            }
        }

        /// <summary>選取並重新讀取檔案，即使它原本就是選取的項目（內容可能剛重新產生）。</summary>
        public void Open(ConfigFile file)
        {
            if (IsBusy)
                return;
            _selectedFile = file;
            Raise(nameof(SelectedFile));
            _ = OpenAsync(file.Path);
        }

        public bool IsIdle => !IsBusy;

        /// <summary>列出資料夾中已加入 SIE 資訊的檔案；其他 JSON 不顯示。</summary>
        public void LoadFolder(string folder)
        {
            if (IsBusy)
                return;
            var names = _localNames();
            var files = new List<ConfigFile>();
            foreach (string path in ListJson(folder))
            {
                try
                {
                    var device = DeviceFile.Load(path);
                    if (device.Setup != null)
                        files.Add(new ConfigFile(path, device, IsLocal(device, names)));
                }
                catch (Exception ex) when (ex is CfxFileException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 資料夾裡可能有其他用途的 JSON，讀不懂的直接略過
                }
            }
            ConfigFiles = files.OrderByDescending(f => f.IsThisComputer).ThenBy(f => f.EquipmentId, StringComparer.OrdinalIgnoreCase).ToList();
            _selectedFile = ConfigFiles.FirstOrDefault(f => f.Path == _selectedFile?.Path && _device != null);
            Raise(nameof(ConfigFiles));
            Raise(nameof(SelectedFile));
        }

        private static IEnumerable<string> ListJson(string folder)
        {
            try
            {
                return folder.Length > 0 && Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        private static bool IsLocal(DeviceFile device, IEnumerable<string> names) =>
            AmqpEndpoint.Parse(device.NetworkUri) is { } local && names.Contains(local.Host, StringComparer.OrdinalIgnoreCase);

        private async Task BrowseAsync()
        {
            string? path = _dialogs.OpenJsonFile();
            if (path != null)
                await OpenPathAsync(path);
        }

        /// <summary>開啟任意位置的設定檔；它也在清單中時一併選取。</summary>
        public async Task OpenPathAsync(string path)
        {
            _selectedFile = ConfigFiles.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
            Raise(nameof(SelectedFile));
            await OpenAsync(path);
        }

        public string DeviceText => _device == null ? Loc["run_no_file"]
            : $"{_device.Handle}    {_device.Setup?.MachineType}    {_device.LineName}    SIE {_device.Setup?.Sie}"
              + (_device.CreatedFrom == null ? "" : "\n" + Loc.Format("run_from_template", _device.CreatedFrom));

        public IReadOnlyList<FieldDiff> Fields
        {
            get => _fields;
            private set
            {
                _fields = value;
                _actual = null;
                RaiseAll();
            }
        }

        /// <summary>核對表。執行結束後保留，並顯示每個欄位實際讀回的值。</summary>
        public IReadOnlyList<FieldRow> Rows => _actual == null
            ? Fields.Select(f => new FieldRow(f)).ToList()
            : Fields.Zip(_actual, (f, a) => new FieldRow(f, a)).ToList();

        public string ChangeText => Fields.Count == 0 ? ""
            : !_isCompared && !IsBusy ? Loc["run_compare_again"]
            : Fields.Any(f => f.Changed) ? Loc.Format("run_changes", Fields.Count(f => f.Changed)) : Loc["run_no_changes"];

        /// <summary>使用者確認機台已停止生產。每次重新比對後都要再確認一次。</summary>
        public bool IsStopped
        {
            get => _isStopped;
            set
            {
                if (Set(ref _isStopped, value))
                    StartCommand.Refresh();
            }
        }

        /// <summary>SIE 尚未架設：設定寫入後，不要求連線成功。</summary>
        public bool AllowOffline
        {
            get => _allowOffline;
            set => Set(ref _allowOffline, value);
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (Set(ref _isBusy, value))
                    RaiseAll();
            }
        }

        public string ResultText
        {
            get => _resultText;
            private set => Set(ref _resultText, value);
        }

        public bool IsSuccess => _succeeded == true && !_notConnected;

        /// <summary>設定完成但尚未連線，畫面以黃色與真正的成功區分。</summary>
        public bool IsOffline => _succeeded == true && _notConnected;
        public bool IsFailure => _succeeded == false;

        public async Task OpenAsync(string path)
        {
            _device = null;
            _recipe = null;
            _backup = Array.Empty<FieldDiff>();
            _isCompared = false;
            Log.Clear();
            ClearResult();
            Fields = Array.Empty<FieldDiff>();
            try
            {
                var device = DeviceFile.Load(path);
                if (device.Setup == null)
                    throw new CfxFileException(IssueCodes.NoSetup, device.FileName);
                if (device.Name != device.Handle || device.PropsHandle != device.Handle)
                    throw new CfxFileException(IssueCodes.HandleMismatch, device.Name, device.PropsHandle, device.Handle);
                CheckComputer(device);
                _recipe = _recipes.Find(device.Setup.MachineType);
                _device = device;
                AllowOffline = device.CreatedFrom != null;   // 還沒有正式檔案，SIE 多半也還沒架好
            }
            catch (CfxFileException ex)
            {
                ShowFailure(ex.Issue);
                return;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _dialogs.ShowError(ex.Message);
                return;
            }
            await CompareAsync();
        }

        /// <summary>防止把 A 機台的設定寫進 B 機台。</summary>
        private void CheckComputer(DeviceFile device)
        {
            var local = AmqpEndpoint.Parse(device.NetworkUri)
                ?? throw new CfxFileException(IssueCodes.InvalidNetworkUri, device.NetworkUri);
            var names = _localNames();
            if (!names.Contains(local.Host, StringComparer.OrdinalIgnoreCase))
                throw new CfxFileException(IssueCodes.WrongComputer, local.Host, names.FirstOrDefault() ?? "");
        }

        public async Task CompareAsync()
        {
            IsStopped = false;
            _isCompared = false;
            ClearResult();
            IsBusy = true;
            try
            {
                Fields = await Task.Run(() => ReadFields());
                _isCompared = true;
            }
            catch (CfxFileException ex)
            {
                Fields = Array.Empty<FieldDiff>();
                ShowFailure(ex.Issue);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private IReadOnlyList<FieldDiff> ReadFields()
        {
            using var ui = _connector.Connect(_recipe!.Window);
            return SetupRunner.Compare(ui, _recipe, _device!, _device!.Setup!);
        }

        public Task StartAsync()
        {
            // 每次開始都要重新確認停機，避免隔一段時間後直接再按一次
            IsStopped = false;
            return ExecuteAsync(Fields, fieldsOnly: false, isRestore: false);
        }

        public Task RestoreAsync()
        {
            if (!_dialogs.Confirm(Loc["run_confirm_restore"]))
                return Task.CompletedTask;
            return ExecuteAsync(_backup.Select(f => f.Reverse()).ToList(), !_backupNeedsButtons, isRestore: true);
        }

        private async Task ExecuteAsync(IReadOnlyList<FieldDiff> fields, bool fieldsOnly, bool isRestore)
        {
            bool allowOffline = AllowOffline;
            _isCompared = false;   // 執行後必須重新比對才能再次執行
            Fields = fields;
            ClearResult();
            Log.Clear();
            _cancel = new CancellationTokenSource();
            IsBusy = true;
            var progress = new Progress<RunEvent>(e => Log.Add(Loc.Format(e.Key, e.Args)));
            var history = new List<RunEvent>();
            IReadOnlyList<string?>? actual = null;
            RunResult result;
            try
            {
                var token = _cancel.Token;
                result = await Task.Run(() =>
                {
                    using var ui = _connector.Connect(_recipe!.Window);
                    if (!isRestore)
                    {
                        // 比對之後若有人改過欄位，畫面上確認的內容就不算數
                        var now = SetupRunner.Compare(ui, _recipe, _device!, _device!.Setup!);
                        if (!now.Select(f => f.Current).SequenceEqual(fields.Select(f => f.Current)))
                            throw new CfxFileException(IssueCodes.ValuesChanged);
                        SaveLog("backup", fields, history, null);   // 備份寫不成功就不開始
                    }
                    var runner = new SetupRunner(ui, _recipe, e =>
                    {
                        history.Add(e);
                        ((IProgress<RunEvent>)progress).Report(e);
                    }, _delay);
                    var outcome = runner.Run(fields, fieldsOnly, token, allowOffline);
                    actual = SetupRunner.ReadActual(ui, fields);
                    return outcome;
                });
                if (!isRestore)
                {
                    _backup = fields;
                    _backupNeedsButtons = result.ButtonsPressed;
                }
                else if (result.Error == null)
                {
                    _backup = Array.Empty<FieldDiff>();
                }
            }
            catch (CfxFileException ex)
            {
                result = new RunResult(ex.Issue, false);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                result = new RunResult(Issue.Error(IssueCodes.LogFailed, ex.Message), false);
            }
            finally
            {
                _cancel.Dispose();
                _cancel = null;
                IsBusy = false;
            }

            _actual = actual;
            if (result.Error == null)
            {
                _succeeded = true;
                _notConnected = result.NotConnected;
                ResultText = result.NotConnected ? "⚠ " + Loc["run_done_offline"] : "✓ " + Loc[isRestore ? "run_restored" : _recipe!.RequiresRestart ? "run_done_restart" : "run_done"];
                RaiseAll();
            }
            else
            {
                ShowFailure(result.Error, result.ButtonsPressed);
            }

            try
            {
                SaveLog(result.NotConnected ? "offline" : result.Error == null ? "ok" : "failed", fields, history, result.Error);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _dialogs.ShowError(Loc.Format(Issue.Error(IssueCodes.LogFailed, ex.Message)));
            }
        }

        private void SaveLog(string kind, IEnumerable<FieldDiff> fields, IEnumerable<RunEvent> history, Issue? error)
        {
            Directory.CreateDirectory(_logFolder);
            var text = new StringBuilder();
            text.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {_device!.Handle}  {Environment.MachineName}  {kind}");
            foreach (var f in fields)
                text.AppendLine($"  {f.Label} ({f.AutomationId}): \"{f.Current}\" -> \"{f.New}\"");
            foreach (var e in history)
                text.AppendLine("  " + e.Key + " " + string.Join(" ", e.Args));
            if (error != null)
                text.AppendLine("  " + error.Code + " " + string.Join(" | ", error.Args));
            File.WriteAllText(Path.Combine(_logFolder, $"{DateTime.Now:yyyyMMdd-HHmmssfff}_{_device.EquipmentId}_{kind}.txt"),
                text.ToString(), Encoding.UTF8);
        }

        private void ShowFailure(Issue issue, bool buttonsPressed = false)
        {
            _succeeded = false;
            ResultText = "✕ " + Loc.Format(issue) + (buttonsPressed ? Environment.NewLine + Loc["run_partly_applied"] : "");
            RaiseAll();
        }

        private void ClearResult()
        {
            _succeeded = null;
            _notConnected = false;
            ResultText = "";
            RaiseAll();
        }

        private void RaiseAll()
        {
            Raise(nameof(IsIdle));
            Raise(nameof(DeviceText));
            Raise(nameof(Fields));
            Raise(nameof(Rows));
            Raise(nameof(ChangeText));
            Raise(nameof(IsSuccess));
            Raise(nameof(IsOffline));
            Raise(nameof(IsFailure));
            OpenCommand.Refresh();
            CompareCommand.Refresh();
            StartCommand.Refresh();
            StopCommand.Refresh();
            RestoreCommand.Refresh();
        }
    }
}
