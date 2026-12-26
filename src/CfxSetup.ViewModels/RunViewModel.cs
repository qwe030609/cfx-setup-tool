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
        public string MachineType { get; }
        public bool IsThisComputer { get; }
        public string Text { get; }

        public ConfigFile(string path, DeviceFile device, bool isThisComputer)
        {
            Path = path;
            EquipmentId = device.EquipmentId;
            MachineType = device.Setup!.MachineType;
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
        private readonly IProgramHost _host;
        private readonly IGuidedInput? _guided;
        private readonly IDialogs _dialogs;
        private readonly Func<IReadOnlyCollection<string>> _localNames;
        private readonly IReadOnlyList<string> _logFolders;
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
        private RunEvent? _warning;
        private string _resultText = "";
        private CancellationTokenSource? _cancel;

        public Localizer Loc { get; }
        public ObservableCollection<string> Log { get; } = new ObservableCollection<string>();
        public RelayCommand OpenCommand { get; }
        public RelayCommand CompareCommand { get; }
        public RelayCommand StartCommand { get; }
        public RelayCommand StopCommand { get; }
        public RelayCommand RestoreCommand { get; }
        public RelayCommand RestartCommand { get; }

        /// <param name="logFolders">依序嘗試；前面的寫不進去（例如唯讀的共用資料夾）才用下一個。</param>
        /// <param name="localNames">這台電腦的名稱與 IP，用來確認檔案沒有拿錯。</param>
        public RunViewModel(RecipeStore recipes, IUiConnector connector, IProgramHost host, IDialogs dialogs, Localizer loc,
            Func<IReadOnlyCollection<string>> localNames, IReadOnlyList<string> logFolders, Action<int>? delay = null, IGuidedInput? guided = null)
        {
            _guided = guided;
            _recipes = recipes;
            _connector = connector;
            _host = host;
            _dialogs = dialogs;
            _localNames = localNames;
            _logFolders = logFolders;
            _delay = delay;
            Loc = loc;
            OpenCommand = new RelayCommand(async () => await BrowseAsync(), () => !IsBusy);
            CompareCommand = new RelayCommand(async () => await CompareAsync(), () => !IsBusy && _device != null);
            StartCommand = new RelayCommand(async () => await StartAsync(), () => !IsBusy && IsStopped && _isCompared);
            StopCommand = new RelayCommand(() => _cancel?.Cancel(), () => IsBusy && _cancel != null);
            RestoreCommand = new RelayCommand(async () => await RestoreAsync(), () => !IsBusy && _backup.Any(f => f.Changed));
            RestartCommand = new RelayCommand(async () => await RestartAsync(), () => !IsBusy && CanRestart);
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

        public bool HasRecipe(ConfigFile file) => _recipes.Types().Contains(file.MachineType);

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

        public bool IsSuccess => _succeeded == true && !IsWarning;

        /// <summary>設定完成，但尚未連線或設備資料進不來；畫面以黃色與真正的成功區分。</summary>
        public bool IsWarning => _succeeded == true && (_notConnected || _warning != null);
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
            // 引導流程的機台讀不到畫面，原值要等使用者點到欄位時才知道
            if (_recipe!.Guide != null)
                return GuideFields(_ => "");
            using var ui = _connector.Connect(_recipe.Window);
            return SetupRunner.Compare(ui, _recipe, _device!, _device!.Setup!);
        }

        public Task StartAsync()
        {
            // 每次開始都要重新確認停機，避免隔一段時間後直接再按一次
            IsStopped = false;
            if (_recipe!.Guide != null)
                return RunGuideAsync();
            return ExecuteAsync(Fields, fieldsOnly: false, isRestore: false);
        }

        private IReadOnlyList<FieldDiff> GuideFields(Func<int, string> original) => _recipe!.Guide!
            .Select((step, index) => new { step, index }).Where(g => g.step.Value != null)
            .Select(g => new FieldDiff(g.step.Label, "guide:" + (g.index + 1), RecipeFieldType.Text, original(g.index),
                Variables.Expand(g.step.Value!, _device!, _device!.Setup!))).ToList();

        /// <summary>由使用者點選欄位，工具填寫並讀回。中途停止時，已填的內容是否儲存由使用者在機台上決定。</summary>
        private async Task RunGuideAsync()
        {
            if (_guided == null)
                return;
            var steps = _recipe!.Guide!;
            _isCompared = false;
            ClearResult();
            Log.Clear();
            IsBusy = true;
            var guide = new GuideViewModel(_guided, steps,
                steps.Select(s => s.Value == null ? null : Variables.Expand(s.Value, _device!, _device!.Setup!)).ToList(), _recipe.Window.Process, Loc);
            bool completed;
            try
            {
                using (_dialogs.ShowGuide(guide))
                    completed = await guide.RunAsync();
            }
            finally
            {
                IsBusy = false;
            }
            Fields = GuideFields(i => guide.Originals[i] ?? "");
            _actual = steps.Select((step, index) => new { step, index }).Where(g => g.step.Value != null).Select(g => guide.Actuals[g.index]).ToList();
            Issue? error = completed ? null : Issue.Error(IssueCodes.Cancelled);
            TrySaveLog(completed ? "ok" : "failed", Fields, new List<RunEvent>(), error);
            if (error != null)
            {
                ShowFailure(error);
                ResultText += Environment.NewLine + Loc["run_guide_stopped"];
                return;
            }
            _succeeded = true;
            ResultText = "✓ " + Loc["run_guide_done"];
            RaiseAll();
        }

        public Task RestoreAsync()
        {
            if (!_dialogs.Confirm(Loc["run_confirm_restore"]))
                return Task.CompletedTask;
            return ExecuteAsync(_backup.Select(f => f.Reverse()).ToList(), !_backupNeedsButtons, isRestore: true);
        }

        /// <summary>設定已經成功，視窗收不起來只記錄，不影響結果。</summary>
        private void ReportTidy(IUiSession ui, Action<RunEvent> report)
        {
            try
            {
                var result = ui.Tidy(_recipe!.Window);
                if (result != TidyResult.None)
                    report(new RunEvent(result == TidyResult.Closed ? "run_closed" : "run_minimized"));
            }
            catch (CfxFileException)
            {
                report(new RunEvent("run_tidy_failed"));
            }
        }

        /// <summary>recipe 允許時才顯示重新啟動的按鈕。</summary>
        public bool CanRestart => _recipe?.Restart != null;
        public string RestartText => Loc.Format("run_restart", _recipe?.Window.Process ?? "");

        /// <summary>重新啟動機台的 CFX 程式。視窗讀不到（卡住、開了兩個）時也能執行。</summary>
        public async Task RestartAsync()
        {
            string process = _recipe!.Window.Process;
            IsBusy = true;
            string? listenIp = null;
            int? listenPort = null;
            bool addressMissing;
            try
            {
                addressMissing = await Task.Run(() =>
                {
                    ReadListenAddress(out listenIp, out listenPort);
                    return ProgramRestarter.IsAddressMissing(_host, listenIp);
                });
            }
            finally
            {
                IsBusy = false;
            }
            string question = (addressMissing ? Loc.Format("restart_no_address", listenIp!) + Environment.NewLine + Environment.NewLine : "")
                + Loc.Format("restart_confirm", process);
            if (!_dialogs.Confirm(question))
                return;

            _isCompared = false;
            IsStopped = false;
            ClearResult();
            Log.Clear();
            IsBusy = true;
            var history = new List<RunEvent>();
            var progress = new Progress<RunEvent>(e => Log.Add(Loc.Format(e.Key, e.Args)));
            Issue? error = null;
            try
            {
                var ports = new List<int>();
                if (AmqpEndpoint.Parse(_device!.NetworkUri) is { } local)
                    ports.Add(local.Port);
                if (listenPort != null)
                    ports.Add(listenPort.Value);
                await Task.Run(() => new ProgramRestarter(_host, e =>
                {
                    history.Add(e);
                    ((IProgress<RunEvent>)progress).Report(e);
                }, _delay).Restart(process, ports.Distinct().ToList(), listenPort));
            }
            catch (CfxFileException ex)
            {
                error = ex.Issue;
            }
            finally
            {
                IsBusy = false;
            }

            TrySaveLog("restart", Array.Empty<FieldDiff>(), history, error);
            if (error != null)
            {
                ShowFailure(error);
                return;
            }
            await CompareAsync();   // 重新開啟後，欄位要重新讀取
            if (IsFailure)
                return;
            _succeeded = true;
            ResultText = "✓ " + Loc.Format("restart_done", process);
            RaiseAll();
        }

        /// <summary>讀不到視窗時改用掃描時存下的值；兩者都沒有時，只是少了檢查，不擋住重新啟動。</summary>
        private void ReadListenAddress(out string? ip, out int? port)
        {
            ip = _recipe!.Restart!.ListenIp;
            port = _recipe.Restart.ListenPort;
            try
            {
                using var ui = _connector.Connect(_recipe.Window);
                ReadListenAddress(ui, ref ip, ref port);
            }
            catch (CfxFileException)
            {
                // 視窗卡住或開了兩個時會讀不到，這正是需要重新啟動的時候
            }
        }

        private void ReadListenAddress(IUiSession ui, ref string? ip, ref int? port)
        {
            var restart = _recipe!.Restart!;
            string shownIp = restart.ListenIpId == null ? "" : ui.GetValue(restart.ListenIpId).Trim();
            if (shownIp.Length > 0)
                ip = shownIp;
            if (restart.ListenPortId != null)
                port = RecipeRestart.ParsePort(ui.GetValue(restart.ListenPortId).Trim()) ?? port;
        }

        /// <summary>
        /// CFX 設定成功不代表設備的資料進得來：設備是連到 CFX 程式監聽的埠，與 SIE 連線是兩回事。
        /// 回傳要提醒使用者的事項；正常時為 null。
        /// </summary>
        private RunEvent? CheckListening(IUiSession ui)
        {
            if (_recipe!.Restart == null)
                return null;
            try
            {
                string? ip = _recipe.Restart.ListenIp;
                int? port = _recipe.Restart.ListenPort;
                ReadListenAddress(ui, ref ip, ref port);
                if (port == null)
                    return null;
                string process = _recipe.Window.Process;
                string? owner = _host.PortOwner(port.Value);
                if (owner != null)
                    return ProgramRestarter.IsOwnedBy(owner, process) ? null : new RunEvent("listen_taken", port.Value.ToString(), owner, process);
                return ProgramRestarter.IsAddressMissing(_host, ip) ? new RunEvent("listen_no_address", port.Value.ToString(), ip!)
                    : new RunEvent("listen_off", port.Value.ToString(), process);
            }
            catch (CfxFileException ex)
            {
                return new RunEvent("listen_unknown", Loc.Format(ex.Issue));
            }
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
            RunEvent? warning = null;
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
                    if (outcome.Error == null && !isRestore)
                        warning = CheckListening(ui);
                    if (warning != null)
                        history.Add(warning);
                    else if (outcome.Error == null && !outcome.NotConnected)
                        ReportTidy(ui, e =>
                        {
                            history.Add(e);
                            ((IProgress<RunEvent>)progress).Report(e);
                        });   // 有問題時保留視窗，方便查看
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
                _warning = warning;
                ResultText = result.NotConnected ? "⚠ " + Loc["run_done_offline"] : "✓ " + Loc[isRestore ? "run_restored" : _recipe!.RequiresRestart ? "run_done_restart" : "run_done"];
                if (warning != null)
                    ResultText += Environment.NewLine + "⚠ " + Loc.Format(warning.Key, warning.Args);
                RaiseAll();
            }
            else
            {
                ShowFailure(result.Error, result.ButtonsPressed);
            }

            TrySaveLog(result.NotConnected ? "offline" : result.Error == null ? "ok" : "failed", fields, history, result.Error);
        }

        private void TrySaveLog(string kind, IReadOnlyList<FieldDiff> fields, List<RunEvent> history, Issue? error)
        {
            try
            {
                Log.Add(Loc.Format("run_log_saved", SaveLog(kind, fields, history, error)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _dialogs.ShowError(Loc.Format(Issue.Error(IssueCodes.LogFailed, ex.Message)));
            }
        }

        /// <summary>回傳實際存放的路徑；所有資料夾都寫不進去時丟出例外。</summary>
        private string SaveLog(string kind, IEnumerable<FieldDiff> fields, IEnumerable<RunEvent> history, Issue? error)
        {
            var text = new StringBuilder();
            text.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {_device!.Handle}  {Environment.MachineName}  {kind}");
            foreach (var f in fields)
                text.AppendLine($"  {f.Label} ({f.AutomationId}): \"{f.Current}\" -> \"{f.New}\"");
            foreach (var e in history)
                text.AppendLine("  " + e.Key + " " + string.Join(" ", e.Args));
            if (error != null)
                text.AppendLine("  " + error.Code + " " + string.Join(" | ", error.Args));
            string name = $"{DateTime.Now:yyyyMMdd-HHmmssfff}_{_device.EquipmentId}_{kind}.txt";
            for (int i = 0; ; i++)
            {
                try
                {
                    Directory.CreateDirectory(_logFolders[i]);
                    string path = Path.Combine(_logFolders[i], name);
                    File.WriteAllText(path, text.ToString(), Encoding.UTF8);
                    return path;
                }
                catch (Exception ex) when (i < _logFolders.Count - 1 && (ex is IOException || ex is UnauthorizedAccessException))
                {
                    // 改用下一個資料夾
                }
            }
        }

        private void ShowFailure(Issue issue, bool buttonsPressed = false)
        {
            _succeeded = false;
            ResultText = "✕ " + Loc.Format(issue) + (buttonsPressed ? Environment.NewLine + Loc["run_partly_applied"] : "")
                + (CanRestart && issue.Code == IssueCodes.WaitTimeout ? Environment.NewLine + Loc.Format("run_try_restart", RestartText) : "");
            RaiseAll();
        }

        private void ClearResult()
        {
            _succeeded = null;
            _notConnected = false;
            _warning = null;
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
            Raise(nameof(IsWarning));
            Raise(nameof(IsFailure));
            OpenCommand.Refresh();
            CompareCommand.Refresh();
            StartCommand.Refresh();
            StopCommand.Refresh();
            RestoreCommand.Refresh();
            Raise(nameof(CanRestart));
            Raise(nameof(RestartText));
            RestartCommand.Refresh();
        }
    }
}
