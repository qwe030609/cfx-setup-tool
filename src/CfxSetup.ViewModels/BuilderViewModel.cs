using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>掃描到的一個元素。Value 為空白表示不使用。</summary>
    public sealed class BuilderRow : ObservableObject
    {
        private readonly Localizer _loc;
        private string _label;
        private string _value;

        public Candidate Candidate { get; }

        public BuilderRow(Candidate candidate, Localizer loc)
        {
            Candidate = candidate;
            _loc = loc;
            _label = candidate.Label;
            _value = candidate.Suggestion;
        }

        public string KindText => _loc["build_kind_" + Candidate.Kind.ToString().ToLowerInvariant()];
        public string Current => Candidate.Current;
        public string LocatorText => Candidate.Locator ?? _loc["build_no_locator"];
        public bool CanUse => Candidate.Locator != null;
        public bool CanSetValue => CanUse && Candidate.Kind != CandidateKind.Button;

        public IReadOnlyList<string> ValueOptions => Candidate.Kind == CandidateKind.CheckBox
            ? new[] { "", RecipeField.On, RecipeField.Off }
            : new[] { "" }.Concat(Variables.All.Select(v => "{" + v + "}")).ToArray();

        public string Label
        {
            get => _label;
            set => Set(ref _label, value ?? "");
        }

        public string Value
        {
            get => _value;
            set => Set(ref _value, CanSetValue ? (value ?? "").Trim() : "");
        }

        /// <summary>填寫這個欄位前要輸入的密碼鍵盤資訊；密碼本身不顯示。</summary>
        public RecipeUnlock? Unlock { get; internal set; }

        internal void RefreshText()
        {
            Raise(nameof(KindText));
            Raise(nameof(LocatorText));
        }
    }

    public sealed class BuilderStep : ObservableObject
    {
        private readonly Localizer _loc;

        public RecipeAction Action { get; }
        public bool IsBefore { get; }

        public BuilderStep(RecipeAction action, bool isBefore, Localizer loc)
        {
            Action = action;
            IsBefore = isBefore;
            _loc = loc;
        }

        public bool IsClick => Action.Type == RecipeActionType.Click;

        public bool SkipIfDisabled
        {
            get => Action.OnlyIfEnabled;
            set
            {
                Action.OnlyIfEnabled = value;
                Raise();
            }
        }

        public string Text => _loc[IsBefore ? "build_before" : "build_after"] + "　"
            + _loc.Format("build_step_" + Action.Type.ToString().ToLowerInvariant(), Action.Label);

        internal void RefreshText() => Raise(nameof(Text));
    }

    /// <summary>步驟清單最上方的說明列（開啟視窗、密碼解鎖），順序固定，不能移動。</summary>
    public sealed class FixedStep
    {
        public string Text { get; }
        public bool IsClick => false;
        public bool SkipIfDisabled { get; set; }

        public FixedStep(string text) => Text = text;
    }

    /// <summary>如何開啟設定視窗的選項；Open 為 null 表示由使用者自行開啟。</summary>
    public sealed class OpenOption
    {
        private readonly Localizer _loc;
        public RecipeOpen? Open { get; }

        public OpenOption(RecipeOpen? open, Localizer loc)
        {
            Open = open;
            _loc = loc;
        }

        /// <summary>只以圖示顯示的選單沒有名稱，以文字說明代替。</summary>
        public override string ToString() => Open == null ? _loc["build_open_manual"]
            : Open.Steps != null ? string.Join(" → ", Open.Steps.Select(s => s.Name.Length > 0 ? s.Name : s.AutomationId))
            : string.Join(" → ", Open.Path.Select(n => n.Trim().Length > 0 ? n.Trim() : _loc["build_open_icon"])
                .Concat(Open.Via == null ? Array.Empty<string>() : new[] { Open.Via.Button.Trim() }));

        internal bool SameAs(RecipeOpen other) => Open != null && Open.WindowId == other.WindowId && Open.MenuId == other.MenuId
            && (Open.Steps ?? new List<RecipeOpenStep>()).Count == (other.Steps ?? new List<RecipeOpenStep>()).Count
            && (Open.Steps == null || Open.Steps.Zip(other.Steps!, (a, b) => a.SameAs(b)).All(same => same))
            && Open.Via?.Window == other.Via?.Window && Open.Via?.Button == other.Via?.Button
            && Open.Path.Select(n => n.Trim()).SequenceEqual(other.Path.Select(n => n.Trim()));
    }

    /// <summary>建立 Recipe：掃描機台視窗 → 確認欄位對應 → 加入步驟 → 驗證並儲存。</summary>
    public sealed class BuilderViewModel : ObservableObject
    {
        private readonly IWindowScanner _scanner;
        private readonly IUiConnector _connector;
        private readonly RecipeStore _recipes;
        private readonly IDialogs _dialogs;
        private readonly FieldLabels? _labels;

        private WindowInfo? _window;
        private WindowInfo? _scannedWindow;
        private DeviceFile? _sample;
        private BuilderRow? _selectedRow;
        private BuilderStep? _selectedStep;
        private StepPlan? _plan;
        private RecipeRestart? _restart;
        private OpenOption? _selectedOpen;
        private readonly IClickRecorder? _recorder;
        private readonly List<RecordedClick> _clicks = new List<RecordedClick>();
        private HashSet<IntPtr> _windowsBefore = new HashSet<IntPtr>();
        private IDisposable? _recording;
        private bool _dismissDialogs;
        private bool _isAdvanced;
        private bool _requiresRestart;
        private bool _isBusy;

        public Localizer Loc { get; }
        public IReadOnlyList<WindowInfo> Windows { get; private set; } = Array.Empty<WindowInfo>();
        public IReadOnlyList<BuilderRow> Rows { get; private set; } = Array.Empty<BuilderRow>();
        public ObservableCollection<BuilderStep> Steps { get; } = new ObservableCollection<BuilderStep>();

        public RelayCommand RefreshCommand { get; }
        public RelayCommand SampleCommand { get; }
        public RelayCommand ScanCommand { get; }
        public RelayCommand ClickBeforeCommand { get; }
        public RelayCommand ClickAfterCommand { get; }
        public RelayCommand WaitCheckedCommand { get; }
        public RelayCommand WaitUncheckedCommand { get; }
        public RelayCommand UpCommand { get; }
        public RelayCommand DownCommand { get; }
        public RelayCommand DeleteCommand { get; }
        public RelayCommand SaveCommand { get; }
        public RelayCommand PasswordCommand { get; }
        public RelayCommand RecordCommand { get; }

        public BuilderViewModel(IWindowScanner scanner, IUiConnector connector, RecipeStore recipes, IDialogs dialogs, Localizer loc, FieldLabels? labels = null, IClickRecorder? recorder = null)
        {
            _recorder = recorder;
            _labels = labels;
            _scanner = scanner;
            _connector = connector;
            _recipes = recipes;
            _dialogs = dialogs;
            Loc = loc;
            RefreshCommand = new RelayCommand(async () => await RefreshAsync(), () => !IsBusy);
            SampleCommand = new RelayCommand(() => LoadSample(_dialogs.OpenJsonFile()), () => !IsBusy);
            ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsBusy && Window != null && _sample != null);
            ClickBeforeCommand = new RelayCommand(() => AddClick(true), () => CanAdd(CandidateKind.Button));
            ClickAfterCommand = new RelayCommand(() => AddClick(false), () => CanAdd(CandidateKind.Button));
            WaitCheckedCommand = new RelayCommand(() => AddWait(RecipeActionType.WaitChecked), () => CanAdd(CandidateKind.CheckBox));
            WaitUncheckedCommand = new RelayCommand(() => AddWait(RecipeActionType.WaitUnchecked), () => CanAdd(CandidateKind.CheckBox));
            UpCommand = new RelayCommand(() => Move(-1), () => CanMove(-1));
            DownCommand = new RelayCommand(() => Move(1), () => CanMove(1));
            DeleteCommand = new RelayCommand(() => Steps.Remove(SelectedStep!), () => !IsBusy && SelectedStep != null);
            SaveCommand = new RelayCommand(async () => await SaveAsync(), () => !IsBusy && Rows.Count > 0);
            PasswordCommand = new RelayCommand(async () => await SetPasswordAsync(), () => CanAdd(CandidateKind.Text));
            RecordCommand = new RelayCommand(async () => await ToggleRecordingAsync(), () => _recorder != null && _sample != null && (!IsBusy || IsRecording));
            Steps.CollectionChanged += (_, _) => RaiseSteps();
            loc.LanguageChanged += (_, _) =>
            {
                foreach (var row in Rows)
                    row.RefreshText();
                foreach (var step in Steps)
                    step.RefreshText();
                Raise(nameof(SampleText));
                RaiseRecording();
                OpenOptions = OpenOptions.ToList();   // 重新產生顯示文字
                Raise(nameof(OpenOptions));
                RaiseSteps();
                RaisePlan();
            };
        }

        public WindowInfo? Window
        {
            get => _window;
            set
            {
                if (Set(ref _window, value))
                    RefreshCommands();
            }
        }

        public BuilderRow? SelectedRow
        {
            get => _selectedRow;
            set
            {
                if (Set(ref _selectedRow, value))
                    RefreshCommands();
            }
        }

        public BuilderStep? SelectedStep
        {
            get => _selectedStep;
            set
            {
                if (!Set(ref _selectedStep, value))
                    return;
                Raise(nameof(SelectedItem));
                RefreshCommands();
            }
        }

        /// <summary>儲存後使用者選擇前往執行；參數為設定檔路徑。</summary>
        public event EventHandler<string>? RunRequested;

        public bool HasSample => _sample != null;

        /// <summary>進階模式才顯示未使用的項目與手動編輯步驟的按鈕。</summary>
        public bool IsAdvanced
        {
            get => _isAdvanced;
            set
            {
                if (!Set(ref _isAdvanced, value))
                    return;
                SelectedRow = null;
                Raise(nameof(VisibleRows));
            }
        }

        public IReadOnlyList<BuilderRow> VisibleRows => IsAdvanced ? Rows : Rows.Where(r => r.Value.Length > 0).ToList();

        public string PlanText => _plan == null ? "" : Loc.Format("build_plan", Rows.Count(r => r.Value.Length > 0), AllSteps.Count);

        public IReadOnlyList<OpenOption> OpenOptions { get; private set; } = Array.Empty<OpenOption>();

        public OpenOption? SelectedOpen
        {
            get => _selectedOpen;
            set
            {
                // 更換選項清單時 WPF 會短暫寫回 null，不能因此清掉選擇
                if (value != null && Set(ref _selectedOpen, value))
                    RaiseSteps();
            }
        }

        /// <summary>顯示用的完整流程：開啟視窗、密碼解鎖，接著是可編輯的步驟。</summary>
        public IReadOnlyList<object> AllSteps
        {
            get
            {
                var all = new List<object>();
                if (SelectedOpen?.Open != null)
                    all.Add(new FixedStep(Loc.Format("build_step_open", SelectedOpen)));
                all.AddRange(UsedUnlocks.Select(r => new FixedStep(Loc.Format("build_step_unlock", r.Label))));
                all.AddRange(Steps);
                return all;
            }
        }

        /// <summary>清單的選取項目；說明列不能編輯，所以選到時視為沒有選取。</summary>
        public object? SelectedItem
        {
            get => SelectedStep;
            set => SelectedStep = value as BuilderStep;
        }

        private IEnumerable<BuilderRow> UsedUnlocks => Rows.Where(r => r.Unlock != null && r.Value.Length > 0);

        private void RaiseSteps()
        {
            Raise(nameof(AllSteps));
            Raise(nameof(PlanText));
        }

        /// <summary>自動產生時無法確定的部分。</summary>
        public string PlanNotes => _plan == null ? "" : string.Join(Environment.NewLine, _plan.Notes.Select(key => "• " + Loc[key]));

        private void RaisePlan()
        {
            Raise(nameof(PlanText));
            Raise(nameof(PlanNotes));
        }

        public bool DismissDialogs
        {
            get => _dismissDialogs;
            set => Set(ref _dismissDialogs, value);
        }

        public bool IsRecording => _recording != null;
        public string RecordText => Loc[IsRecording ? "build_record_stop" : "build_record"];

        /// <summary>錄製中顯示目前記下的步驟，讓使用者確認有沒有點到。</summary>
        public string RecordStatus => !IsRecording ? "" : _clicks.Count == 0 ? Loc["build_record_hint"]
            : Loc.Format("build_recorded", string.Join(" → ", _clicks.Select(c => c.Step.Name.Trim().Length > 0 ? c.Step.Name.Trim() : c.Step.AutomationId.Length > 0 ? c.Step.AutomationId : "?")));

        /// <summary>開始錄製；再按一次停止，並自動選好新開啟的視窗、產生 recipe。</summary>
        public async Task ToggleRecordingAsync()
        {
            if (!IsRecording)
            {
                _clicks.Clear();
                try
                {
                    _windowsBefore = new HashSet<IntPtr>((await Task.Run(() => _scanner.GetWindows())).Select(w => w.Handle));
                }
                catch (Exception ex)
                {
                    _dialogs.ShowError(ex.Message);
                    return;
                }
                IsBusy = true;
                IProgress<RecordedClick> progress = new Progress<RecordedClick>(c =>
                {
                    _clicks.Add(c);
                    Raise(nameof(RecordStatus));
                });
                _recording = _recorder!.Start(progress.Report);
                RaiseRecording();
                return;
            }

            var recording = _recording!;
            await Task.Run(() => recording.Dispose());
            _recording = null;
            IsBusy = false;
            RaiseRecording();
            await RefreshAsync();
            var danger = _clicks.FirstOrDefault(c => c.Step.Name.Trim().Length > 0 && CandidateFinder.LooksDangerous(c.Step.Name));
            if (danger != null && !_dialogs.Confirm(Loc.Format("build_record_danger", danger.Step.Name.Trim())))
            {
                _clicks.Clear();
                return;
            }
            Window = FindOpened() ?? Window;
            if (Window == null || OpenRecording.Build(_clicks, Window.ProcessName, Window.Handle) == null)
            {
                _dialogs.ShowInfo(Loc["build_record_none"]);
                return;
            }
            await ScanAsync();
        }

        /// <summary>錄製期間新出現、而且沒有在裡面點過的視窗，就是最後開啟的設定畫面；無法確定時為 null。</summary>
        private WindowInfo? FindOpened()
        {
            var opened = Windows.Where(w => !_windowsBefore.Contains(w.Handle)
                && _clicks.Any(c => string.Equals(c.Process, w.ProcessName, StringComparison.OrdinalIgnoreCase))).ToList();
            var untouched = opened.Where(w => _clicks.All(c => c.Window != w.Handle)).ToList();
            if (untouched.Count != 1)
                untouched = opened.Where(w => (w.Title + w.AutomationId).IndexOf("cfx", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            return untouched.Count == 1 ? untouched[0] : null;
        }

        private void RaiseRecording()
        {
            Raise(nameof(IsRecording));
            Raise(nameof(RecordText));
            Raise(nameof(RecordStatus));
            RefreshCommands();
        }

        public bool RequiresRestart
        {
            get => _requiresRestart;
            set => Set(ref _requiresRestart, value);
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (Set(ref _isBusy, value))
                    RefreshCommands();
            }
        }

        public string SampleText => _sample == null ? Loc["build_no_sample"]
            : $"{_sample.Handle}    {_sample.Setup!.MachineType}    SIE {_sample.Setup.Sie}";

        public Task RefreshAsync() => RunAsync(async () =>
        {
            Windows = await Task.Run(() => _scanner.GetWindows());
            Raise(nameof(Windows));
            Window = null;
            SelectKnownWindow();
        });

        /// <summary>這台機台的設定檔，用來決定機台類型，並推測每個欄位對應的變數。</summary>
        public void LoadSample(string? path)
        {
            if (path == null)
                return;
            try
            {
                var device = DeviceFile.Load(path);
                if (device.Setup == null)
                    throw new CfxFileException(IssueCodes.NoSetup, device.FileName);
                _sample = device;
                Raise(nameof(SampleText));
                SelectKnownWindow();
                RefreshCommands();
            }
            catch (CfxFileException ex)
            {
                _dialogs.ShowError(Loc.Format(ex.Issue));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _dialogs.ShowError(ex.Message);
            }
        }

        /// <summary>這種機台已有 recipe 時，直接選好它使用的視窗。</summary>
        private void SelectKnownWindow()
        {
            if (_sample == null || Window != null)
                return;
            if (CurrentRecipe() is { Window: var known })
                Window = Windows.FirstOrDefault(w => (known.AutomationId.Length > 0 ? w.AutomationId == known.AutomationId : w.Title == known.Title)
                    && string.Equals(w.ProcessName, known.Process, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>這種機台目前的 recipe；沒有或讀不懂時為 null。</summary>
        private Recipe? CurrentRecipe()
        {
            try
            {
                string type = _sample!.Setup!.MachineType;
                return _recipes.Exists(type) ? _recipes.Find(type) : null;
            }
            catch (Exception ex) when (ex is CfxFileException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
        }

        public Task ScanAsync() => RunAsync(async () =>
        {
            var window = Window!;
            var sample = _sample!;
            var found = await Task.Run(() => CandidateFinder.Find(_scanner.Scan(window), sample, _labels));
            var menus = await Task.Run(() => RelatedWindows.Menus(_scanner.ScanRelated(window)));
            _scannedWindow = window;
            Rows = found.Select(c => new BuilderRow(c, Loc)).ToList();
            Steps.Clear();
            _plan = StepPlanner.Plan(found);
            _restart = StepPlanner.PlanRestart(window.ProcessName, found);
            if (_restart != null)
                _plan.Notes.Add(StepPlanner.CanRestart);
            foreach (var row in Rows.Where(r => _plan.TurnOn.Contains(r.Candidate)))
                row.Value = RecipeField.On;
            foreach (var action in _plan.Before)
                Steps.Add(new BuilderStep(action, isBefore: true, Loc));
            foreach (var action in _plan.After)
                Steps.Add(new BuilderStep(action, isBefore: false, Loc));
            RequiresRestart = _plan.RequiresRestart;
            SelectedRow = null;
            SelectedStep = null;
            var old = CurrentRecipe();
            foreach (var row in Rows)
                row.Unlock = old?.Fields.FirstOrDefault(f => f.AutomationId == row.Candidate.Locator)?.Unlock;
            SetOpenOptions(window, menus, old);
            DismissDialogs = old?.DismissDialogs == true || _labels?.HasDialogs(window.Title) == true;
            Raise(nameof(Rows));
            Raise(nameof(VisibleRows));
            RaisePlan();
            RaiseSteps();
        });

        /// <summary>優先沿用目前 recipe 的開啟方式，其次是名稱相符的選單；都沒有時由使用者選擇。</summary>
        private void SetOpenOptions(WindowInfo window, IReadOnlyList<RecipeOpen> menus, Recipe? old)
        {
            var options = new List<OpenOption> { new OpenOption(null, Loc) };
            options.AddRange(menus.Select(m => new OpenOption(m, Loc)));
            var recorded = OpenRecording.Build(_clicks, window.ProcessName, window.Handle);
            var wanted = recorded ?? (old?.Window.Open is { } open && old.Window.AutomationId == window.AutomationId
                    && (window.AutomationId.Length > 0 || old.Window.Title == window.Title) ? open
                : _labels?.OpenerOf(window.Title) ?? RelatedWindows.FindOpener(menus, window.AutomationId, window.Title));
            var selected = wanted == null ? options[0] : options.FirstOrDefault(o => o.SameAs(wanted));
            if (selected == null)
            {
                selected = new OpenOption(wanted, Loc);   // 這次沒讀到主視窗，但舊設定仍然有效
                options.Add(selected);
            }
            OpenOptions = options;
            Raise(nameof(OpenOptions));
            _selectedOpen = selected;
            Raise(nameof(SelectedOpen));
        }

        /// <summary>設定選取欄位的解鎖密碼。第一次設定時，要從開著的密碼鍵盤取得它的資訊。</summary>
        private Task SetPasswordAsync() => RunAsync(async () =>
        {
            var row = SelectedRow!;
            var pad = row.Unlock ?? await Task.Run(() => RelatedWindows.FindKeypad(_scanner.ScanRelated(_scannedWindow!)));
            if (pad == null)
            {
                _dialogs.ShowError(Loc.Format("build_password_open", row.Label));
                return;
            }
            string? password = _dialogs.AskPassword(Loc.Format(row.Unlock == null ? "build_password_new" : "build_password_change", row.Label));
            if (password == null)
                return;
            if (password.Length > 0 && !password.All(c => c >= '0' && c <= '9'))
            {
                _dialogs.ShowError(Loc["build_password_digits"]);
                return;
            }
            row.Unlock = password.Length == 0 ? null : new RecipeUnlock
            {
                WindowId = pad.WindowId, EnterButton = pad.EnterButton, CancelButton = pad.CancelButton, Password = password,
            };
            RaiseSteps();
        });

        private bool CanAdd(CandidateKind kind) => !IsBusy && SelectedRow is { CanUse: true } row && row.Candidate.Kind == kind;

        private void AddClick(bool before)
        {
            var row = SelectedRow!;
            if (CandidateFinder.LooksDangerous(row.Candidate.Label)
                && !_dialogs.Confirm(Loc.Format("build_confirm_danger", row.Label, row.LocatorText)))
                return;
            Add(new RecipeAction
            {
                Type = RecipeActionType.Click, Label = row.Label, AutomationId = row.Candidate.Locator!,
                // 填寫前的按鈕（例如斷線）在不需要時會是停用狀態，直接略過
                OnlyIfEnabled = before,
            }, before);
        }

        private void AddWait(RecipeActionType type) => Add(new RecipeAction
        {
            Type = type, Label = SelectedRow!.Label, AutomationId = SelectedRow.Candidate.Locator!, TimeoutMs = 30000,
        }, before: false);

        /// <summary>填寫前的步驟永遠排在填寫後的步驟之前。</summary>
        private void Add(RecipeAction action, bool before)
        {
            var step = new BuilderStep(action, before, Loc);
            Steps.Insert(before ? Steps.Count(s => s.IsBefore) : Steps.Count, step);
            SelectedStep = step;
            RefreshCommands();
        }

        private bool CanMove(int offset)
        {
            if (IsBusy || SelectedStep == null)
                return false;
            int target = Steps.IndexOf(SelectedStep) + offset;
            return target >= 0 && target < Steps.Count && Steps[target].IsBefore == SelectedStep.IsBefore;
        }

        private void Move(int offset)
        {
            int index = Steps.IndexOf(SelectedStep!);
            var step = SelectedStep;
            Steps.Move(index, index + offset);
            SelectedStep = step;   // 清單更新時畫面會取消選取
            RefreshCommands();
        }

        public Task SaveAsync() => RunAsync(async () =>
        {
            if (Steps.Count == 0 && !_dialogs.Confirm(Loc["build_confirm_no_steps"]))
                return;
            var recipe = Build();
            Recipe.Parse(recipe.ToJson(), recipe.MachineType);   // 與載入時相同的檢查

            // 實際到視窗上找一次所有元素；只讀取，不會修改或按下任何按鈕
            var sample = _sample!;
            await Task.Run(() =>
            {
                using var ui = _connector.Connect(recipe.Window);
                SetupRunner.Compare(ui, recipe, sample, sample.Setup!);
                foreach (var action in recipe.Before.Concat(recipe.Actions))
                    ui.IsEnabled(action.AutomationId);
            });

            if (_recipes.Exists(recipe.MachineType) && !_dialogs.Confirm(Loc.Format("build_confirm_overwrite", recipe.MachineType)))
                return;
            _recipes.Save(recipe);
            if (_dialogs.Confirm(Loc.Format("build_saved", recipe.MachineType, recipe.Fields.Count, recipe.Before.Count + recipe.Actions.Count)))
                RunRequested?.Invoke(this, sample.Path);
        });

        private Recipe Build() => new Recipe
        {
            SchemaVersion = 1,
            MachineType = _sample!.Setup!.MachineType,
            RequiresRestart = RequiresRestart,
            Restart = _restart,
            DismissDialogs = DismissDialogs,
            Window = new RecipeWindow
            {
                AutomationId = _scannedWindow!.AutomationId, Title = _scannedWindow.AutomationId.Length > 0 ? null : _scannedWindow.Title,
                Process = _scannedWindow.ProcessName, Open = SelectedOpen?.Open,
            },
            Fields = Rows.Where(r => r.Value.Length > 0).Select(r => new RecipeField
            {
                Type = r.Candidate.Kind == CandidateKind.CheckBox ? RecipeFieldType.CheckBox : RecipeFieldType.Text,
                Label = r.Label, AutomationId = r.Candidate.Locator!, Value = r.Value, Unlock = r.Unlock,
            }).OrderBy(f => f.Type == RecipeFieldType.CheckBox ? 0 : 1).ToList(),   // 先勾選「啟用」，欄位才可能變成可編輯
            Before = Steps.Where(s => s.IsBefore).Select(s => s.Action).ToList(),
            Actions = Steps.Where(s => !s.IsBefore).Select(s => s.Action).ToList(),
        };

        private async Task RunAsync(Func<Task> work)
        {
            IsBusy = true;
            try
            {
                await work();
            }
            catch (CfxFileException ex)
            {
                _dialogs.ShowError(Loc.Format(ex.Issue));
            }
            catch (Exception ex)
            {
                _dialogs.ShowError(Loc["scan_failed"] + Environment.NewLine + ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void RefreshCommands()
        {
            foreach (var command in new[]
                     {
                         RefreshCommand, SampleCommand, ScanCommand, ClickBeforeCommand, ClickAfterCommand, WaitCheckedCommand,
                         WaitUncheckedCommand, UpCommand, DownCommand, DeleteCommand, SaveCommand, PasswordCommand, RecordCommand,
                     })
                command.Refresh();
        }
    }
}
