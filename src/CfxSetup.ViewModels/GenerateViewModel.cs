using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    public sealed class GeneratedEventArgs : EventArgs
    {
        public IReadOnlyList<string> Files { get; }
        public string Folder { get; }

        public GeneratedEventArgs(IReadOnlyList<string> files, string folder)
        {
            Files = files;
            Folder = folder;
        }
    }

    /// <summary>B1 產生設定檔</summary>
    public sealed class GenerateViewModel : ObservableObject
    {
        private readonly SieStore _store;
        private readonly IDialogs _dialogs;
        private readonly RecipeStore? _recipes;
        private DeviceRow? _selected;
        private string _outputFolder = "";
        private bool _refreshing;

        /// <summary>輸出成功後發出，由 MainViewModel 接續到「執行設定」。</summary>
        public event EventHandler<GeneratedEventArgs>? Generated;

        public Localizer Loc { get; }
        public ObservableCollection<DeviceRow> Rows { get; } = new ObservableCollection<DeviceRow>();
        /// <summary>只增加、不更換整份清單，否則 WPF 會清掉已選取的項目。</summary>
        public ObservableCollection<string> MachineTypeOptions { get; } = new ObservableCollection<string>(MachineTypes.Known);
        public IReadOnlyList<SieLine> SieOptions { get; private set; }

        public RelayCommand AddCommand { get; }
        public RelayCommand RemoveCommand { get; }
        public RelayCommand BrowseCommand { get; }
        public RelayCommand GenerateCommand { get; }

        public GenerateViewModel(SieStore store, IDialogs dialogs, Localizer loc, RecipeStore? recipes = null)
        {
            _recipes = recipes;
            _store = store;
            _dialogs = dialogs;
            Loc = loc;
            SieOptions = store.Current.Lines;

            AddCommand = new RelayCommand(() => AddFiles(_dialogs.OpenJsonFiles()));
            RemoveCommand = new RelayCommand(Remove, () => Selected != null);
            BrowseCommand = new RelayCommand(Browse);
            GenerateCommand = new RelayCommand(Generate, () => Rows.Count > 0 && ErrorCount == 0 && OutputFolder.Length > 0);

            store.Changed += (_, _) => ReloadSieOptions();
            loc.LanguageChanged += (_, _) => Revalidate();
        }

        public DeviceRow? Selected
        {
            get => _selected;
            set
            {
                if (Set(ref _selected, value))
                    RemoveCommand.Refresh();
            }
        }

        public string OutputFolder
        {
            get => _outputFolder;
            set
            {
                if (Set(ref _outputFolder, value.Trim()))
                    RaiseSummary();
            }
        }

        public int ErrorCount => Rows.Count(r => r.HasError);

        public string FileCountText => Loc.Format("generate_file_count", Rows.Count);

        /// <summary>說明「產生」按鈕為什麼不能按。</summary>
        public string BlockReason =>
            SieOptions.Count == 0 ? Loc["generate_need_sie"]
            : Rows.Count == 0 ? Loc["generate_need_files"]
            : ErrorCount > 0 ? Loc.Format("generate_has_errors", ErrorCount)
            : OutputFolder.Length == 0 ? Loc["generate_need_folder"]
            : "";

        public void AddFiles(IEnumerable<string> paths)
        {
            var failures = new List<string>();
            foreach (string path in paths)
            {
                if (Rows.Any(r => string.Equals(r.Item.Device.Path, path, StringComparison.OrdinalIgnoreCase)))
                    continue;
                try
                {
                    AddRow(DeviceFile.Load(path));
                }
                catch (CfxFileException ex)
                {
                    failures.Add(Loc.Format(ex.Issue));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failures.Add(ex.Message);
                }
            }
            Revalidate();
            if (failures.Count > 0)
                _dialogs.ShowError(string.Join(Environment.NewLine, failures));
        }

        /// <summary>加入由範本建立、尚未存成檔案的機台。</summary>
        public void AddDevice(DeviceFile device)
        {
            AddRow(device);
            Revalidate();
        }

        private void AddRow(DeviceFile device)
        {
            var item = new ConfigItem(device, _store.Current);
            // 選項必須比資料列先存在，下拉選單才顯示得出來
            foreach (string type in (_recipes?.Types() ?? Array.Empty<string>()).Concat(new[] { item.MachineType }).OfType<string>())
            {
                if (!MachineTypeOptions.Contains(type))
                    MachineTypeOptions.Add(type);
            }
            Rows.Add(new DeviceRow(item, OnRowEdited, _store));
        }

        private void Remove()
        {
            Rows.Remove(Selected!);
            Selected = null;
            Revalidate();
        }

        private void Browse()
        {
            string? folder = _dialogs.PickFolder(OutputFolder);
            if (folder != null)
                OutputFolder = folder;
        }

        private void Generate()
        {
            var items = Rows.Select(r => r.Item).ToList();
            var warnings = Rows.Where(r => r.HasWarning).Select(r => r.EquipmentId + "  " + r.StatusText).ToList();
            if (warnings.Count > 0 && !_dialogs.Confirm(
                    Loc["generate_confirm_warnings"] + Environment.NewLine + string.Join(Environment.NewLine, warnings)))
                return;

            try
            {
                var existing = items.Select(i => ConfigBatch.OutputPath(i, OutputFolder)).Where(File.Exists)
                    .Select(Path.GetFileName).ToList();
                // 輸出到原始資料夾時，同名的原始檔也會列在這裡；新內容包含原始檔的全部內容
                if (existing.Count > 0 && !_dialogs.Confirm(
                        Loc["generate_confirm_overwrite"] + Environment.NewLine + string.Join(Environment.NewLine, existing)))
                    return;

                var files = ConfigBatch.Write(items, _store.Current, OutputFolder);
                Generated?.Invoke(this, new GeneratedEventArgs(files, OutputFolder));
            }
            catch (CfxFileException ex)
            {
                _dialogs.ShowError(Loc.Format(ex.Issue));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                                       || ex is ArgumentException || ex is NotSupportedException)
            {
                _dialogs.ShowError(ex.Message);
            }
        }

        private void OnRowEdited()
        {
            if (!_refreshing)
                Revalidate();
        }

        /// <summary>重複檢查需要比較整批，所以任何一列改變都要全部重算。</summary>
        private void Revalidate()
        {
            var items = Rows.Select(r => r.Item).ToList();
            foreach (var row in Rows)
                row.SetIssues(ConfigBatch.Validate(row.Item, items), Loc);
            RaiseSummary();
        }

        private void RaiseSummary()
        {
            Raise(nameof(ErrorCount));
            Raise(nameof(FileCountText));
            Raise(nameof(BlockReason));
            GenerateCommand.Refresh();
        }

        private void ReloadSieOptions()
        {
            // 下拉清單換掉來源時，WPF 會把選取項目清成 null，所以先記住、換完再設回
            var chosen = Rows.Select(r => r.Sie?.Line ?? r.LineName).ToList();
            _refreshing = true;
            SieOptions = _store.Current.Lines;
            Raise(nameof(SieOptions));
            for (int i = 0; i < Rows.Count; i++)
                Rows[i].Sie = _store.Current.Find(chosen[i]);
            _refreshing = false;
            Revalidate();
        }
    }

    /// <summary>清單中的一列</summary>
    public sealed class DeviceRow : ObservableObject
    {
        private readonly Action _edited;
        private readonly SieStore _store;

        public ConfigItem Item { get; }

        public DeviceRow(ConfigItem item, Action edited, SieStore store)
        {
            Item = item;
            _edited = edited;
            _store = store;
        }

        public string Handle => Item.Device.Handle;
        public string EquipmentId => Item.Device.EquipmentId;
        public string LineName => Item.Device.LineName;
        public string NetworkUri => Item.Device.NetworkUri;
        public string SieUrl => Item.Sie == null ? "" : _store.Current.EndpointOf(Item.Sie).ToString();

        public string? MachineType
        {
            get => Item.MachineType;
            set
            {
                if (Item.MachineType == value)
                    return;
                Item.MachineType = value;
                Raise();
                _edited();
            }
        }

        public SieLine? Sie
        {
            get => Item.Sie;
            set
            {
                if (ReferenceEquals(Item.Sie, value))
                    return;
                Item.Sie = value;
                Raise();
                Raise(nameof(SieUrl));
                _edited();
            }
        }

        public bool HasError { get; private set; }
        public bool HasWarning { get; private set; }
        public string StatusText { get; private set; } = "";

        internal void SetIssues(IReadOnlyList<Issue> issues, Localizer loc)
        {
            HasError = issues.Any(i => i.Severity == Severity.Error);
            HasWarning = !HasError && issues.Count > 0;
            string icon = HasError ? "✕ " : HasWarning ? "⚠ " : "✓ ";
            StatusText = icon + (issues.Count == 0 ? loc["generate_ready"] : string.Join("; ", issues.Select(loc.Format)));
            Raise(nameof(HasError));
            Raise(nameof(HasWarning));
            Raise(nameof(StatusText));
            Raise(nameof(SieUrl));
        }
    }
}
