using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>B2 SIE 線體清單</summary>
    public sealed class SieLinesViewModel : ObservableObject
    {
        private readonly SieStore _store;
        private readonly IDialogs _dialogs;
        private readonly string _user;
        private readonly AccessControl? _access;
        private SieConfig? _incoming;
        private string _search = "";
        private string _newLine = "";
        private string _newIp = "";
        private SieLine? _selectedLine;
        private SieLine? _editing;
        private SieVersionItem? _selectedVersion;

        public Localizer Loc { get; }
        public IReadOnlyList<SieChangeRow> Changes { get; private set; } = Array.Empty<SieChangeRow>();

        public RelayCommand ImportCommand { get; }
        public RelayCommand ApplyCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand ExportCommand { get; }
        public RelayCommand SaveLineCommand { get; }
        public RelayCommand PublishCommand { get; }
        public RelayCommand UnlockCommand { get; }
        public RelayCommand AddCommand { get; }
        public RelayCommand EditCommand { get; }
        public RelayCommand CancelEditCommand { get; }
        public RelayCommand DeleteCommand { get; }
        public RelayCommand CopyLineCommand { get; }
        public RelayCommand CopyIpCommand { get; }
        public RelayCommand CopyBothCommand { get; }

        public SieLinesViewModel(SieStore store, IDialogs dialogs, Localizer loc, string user = "", AccessControl? access = null)
        {
            _access = access;
            _user = user;
            _store = store;
            _dialogs = dialogs;
            Loc = loc;
            ImportCommand = new RelayCommand(Import, () => CanManage);
            ApplyCommand = new RelayCommand(Apply, () => CanManage && IsPreviewing);
            CancelCommand = new RelayCommand(ClosePreview, () => IsPreviewing);
            ExportCommand = new RelayCommand(Export, () => _store.Current.Lines.Count > 0);
            PublishCommand = new RelayCommand(Publish, () => CanEdit && _store.Current.Lines.Count > 0);
            UnlockCommand = new RelayCommand(Unlock, () => CanManage && IsLocked);
            SaveLineCommand = new RelayCommand(SaveLine, () => CanEdit && NewLine.Trim().Length > 0 && NewIp.Trim().Length > 0);

            AddCommand = new RelayCommand(EndEdit, () => CanEdit);   // 清空輸入框並離開修改模式
            EditCommand = new RelayCommand(BeginEdit, () => CanEdit && SelectedLine != null);
            CancelEditCommand = new RelayCommand(EndEdit, () => Editing != null);
            DeleteCommand = new RelayCommand(Delete, () => CanEdit && SelectedLine != null);
            CopyLineCommand = new RelayCommand(() => _dialogs.Copy(SelectedLine!.Line), () => SelectedLine != null);
            CopyIpCommand = new RelayCommand(() => _dialogs.Copy(SelectedLine!.SieIp), () => SelectedLine != null);
            CopyBothCommand = new RelayCommand(() => _dialogs.Copy(SelectedLine!.Line + "\t" + SelectedLine.SieIp), () => SelectedLine != null);

            store.Changed += (_, _) => RaiseList();
            if (access != null)
            {
                access.Changed += (_, _) =>
                {
                    if (!CanManage)
                    {
                        // 離開 T1B 模式時，不留下修改到一半的內容
                        EndEdit();
                        ClosePreview();
                    }
                    RaiseList();
                    ImportCommand.Refresh();
                    ApplyCommand.Refresh();
                };
            }
            loc.LanguageChanged += (_, _) =>
            {
                RaiseList();
                RaisePreview();
            };
        }

        public IReadOnlyList<SieLine> Lines => _store.Current.Lines
            .Where(l => l.Line.IndexOf(Search, StringComparison.OrdinalIgnoreCase) >= 0 || l.SieIp.Contains(Search))
            .ToList();

        public bool IsLocked => _store.IsLocked;

        /// <summary>只有 T1B 模式可以變更清單，包含發佈；AE 模式只能查看與複製。</summary>
        public bool CanManage => _access == null || _access.IsT1B;
        public bool CanEdit => CanManage && !IsLocked;
        public bool CanUnlock => CanManage && IsLocked;

        public string StatusText => _store.Current switch
        {
            { Release: { } r } => "🔒 " + Loc.Format("sie_released", r.Name, r.Time.ToString("yyyy-MM-dd HH:mm"), r.By),
            { BasedOn: { } n } => Loc.Format("sie_draft_from", "R" + n),
            _ => Loc["sie_draft"],
        };

        public string Summary => Loc.Format("sie_summary", _store.Current.Lines.Count, _store.Current.Port);
        /// <summary>清單是空的時，說明檔案應該放在哪裡。</summary>
        public string EmptyHint => _store.Current.Lines.Count > 0 || File.Exists(_store.FilePath) ? "" : Loc.Format("sie_empty", _store.FilePath);
        public bool IsPreviewing => _incoming != null;

        /// <summary>預覽的是舊版本：會整份取代，不能只選其中幾項。</summary>
        public bool IsRestoring { get; private set; }
        public string PreviewTitle => Loc[IsRestoring ? "sie_restore_preview" : "sie_preview"];
        public string ApplyText => Loc[IsRestoring ? "sie_restore" : "sie_apply"];

        public SieLine? SelectedLine
        {
            get => _selectedLine;
            set
            {
                if (!Set(ref _selectedLine, value))
                    return;
                foreach (var command in new[] { EditCommand, DeleteCommand, CopyLineCommand, CopyIpCommand, CopyBothCommand })
                    command.Refresh();
            }
        }

        /// <summary>正在修改的線體；null 表示新增。</summary>
        public SieLine? Editing
        {
            get => _editing;
            private set
            {
                if (!Set(ref _editing, value))
                    return;
                Raise(nameof(EditTitle));
                Raise(nameof(SaveText));
                Raise(nameof(IsEditing));
                CancelEditCommand.Refresh();
            }
        }

        public bool IsEditing => Editing != null;
        public string SaveText => Loc[IsEditing ? "sie_save_edit" : "sie_save"];
        public string EditTitle => Editing == null ? Loc["sie_edit"] : Loc.Format("sie_editing", Editing.Line);

        public IReadOnlyList<SieVersionItem> Versions =>
            _store.GetReleases().Select(r => new SieVersionItem(r, r.Release!.Time, Loc))
                .Concat(IsLocked ? Enumerable.Empty<SieVersionItem>() : _store.GetVersions().Select(v => new SieVersionItem(v.Config, v.Time, Loc)))
                .ToList();

        /// <summary>選擇舊版本後先顯示差異，按「還原」才套用。</summary>
        public SieVersionItem? SelectedVersion
        {
            get => _selectedVersion;
            set
            {
                if (Set(ref _selectedVersion, value) && value != null && CanManage)
                    PreviewReplace(value.Config);
            }
        }

        /// <summary>新檔案的埠號不同時提醒，因為它會影響所有線體。</summary>
        public string PortNote => _incoming != null && _incoming.Port != _store.Current.Port
            ? Loc.Format("sie_port_change", _store.Current.Port, _incoming.Port) : "";

        public string Search
        {
            get => _search;
            set
            {
                if (Set(ref _search, value.Trim()))
                    Raise(nameof(Lines));
            }
        }

        public string NewLine
        {
            get => _newLine;
            set
            {
                if (Set(ref _newLine, value))
                    SaveLineCommand.Refresh();
            }
        }

        public string NewIp
        {
            get => _newIp;
            set
            {
                if (Set(ref _newIp, value))
                    SaveLineCommand.Refresh();
            }
        }

        private void Import()
        {
            string? path = _dialogs.OpenJsonFile();
            if (path == null)
                return;
            Try(() =>
            {
                var incoming = SieConfig.Load(path);
                if (incoming.IsTampered)
                    throw new CfxFileException(IssueCodes.ReleaseTampered, Path.GetFileName(path));
                if (incoming.Release != null)
                {
                    PreviewReplace(incoming);   // 發佈版整份採用，內容才會和其他人一致
                    return;
                }
                if (_store.IsLocked)
                    throw new CfxFileException(IssueCodes.SieLocked, _store.Current.Release!.Name);

                var changes = SieMerge.Preview(_store.Current, incoming);
                if (changes.All(c => c.Kind == SieChangeKind.Keep) && incoming.Port == _store.Current.Port)
                {
                    ClosePreview();
                    _dialogs.ShowInfo(Loc["sie_up_to_date"]);
                    return;
                }
                ClosePreview();
                _incoming = incoming;
                Changes = changes.Select(c => new SieChangeRow(c, Loc)).ToList();
                RaisePreview();
            });
        }

        private void Publish()
        {
            string name = "R" + _store.NextVersion;
            if (!_dialogs.Confirm(Loc.Format("sie_confirm_release", name, _store.Current.Lines.Count)))
                return;
            Try(() =>
            {
                _store.Release(_user);
                EndEdit();
                ClosePreview();
            });
        }

        private void Unlock()
        {
            if (!_dialogs.Confirm(Loc.Format("sie_confirm_unlock", _store.Current.Release!.Name)))
                return;
            Try(() =>
            {
                _store.Unlock();
                ClosePreview();
            });
        }

        private void Apply() => Try(() =>
        {
            _store.Update(IsRestoring
                ? _incoming!
                : SieMerge.Apply(_store.Current, _incoming!, Changes.Where(c => c.IsSelected).Select(c => c.Change)));
            EndEdit();
            ClosePreview();
        });

        private void ClosePreview()
        {
            _incoming = null;
            IsRestoring = false;
            SelectedVersion = null;
            Changes = Array.Empty<SieChangeRow>();
            RaisePreview();
        }

        private void Export()
        {
            string? path = _dialogs.SaveJsonFile(_store.Current.Release == null ? "sie_config.json" : $"sie_config_{_store.Current.Release.Name}.json");
            if (path != null)
                Try(() => _store.Current.Save(path));
        }

        /// <summary>把選取的線體放進下方輸入框，儲存時會取代原本那一條。</summary>
        private void BeginEdit()
        {
            Editing = SelectedLine;
            NewLine = Editing!.Line;
            NewIp = Editing.SieIp;
        }

        private void EndEdit()
        {
            Editing = null;
            NewLine = "";
            NewIp = "";
        }

        private void SaveLine()
        {
            var line = new SieLine(NewLine.Trim(), NewIp.Trim());
            if (!SieConfig.IsValidIp(line.SieIp))
            {
                _dialogs.ShowError(Loc.Format("sie_invalid_ip", line.SieIp));
                return;
            }

            var old = _store.Current.Find(line.Line);
            var editing = Editing;
            if (editing != null && old != null && !SieConfig.SameLine(old, editing))
            {
                // 改名撞到另一條線時不直接覆蓋，避免不小心少掉一條
                _dialogs.ShowError(Loc.Format("sie_name_exists", old.Line, old.SieIp));
                return;
            }
            if (editing == null && old != null && old.SieIp != line.SieIp
                && !_dialogs.Confirm(Loc.Format("sie_confirm_update", old.Line, old.SieIp, line.SieIp)))
                return;

            Try(() =>
            {
                bool same = old != null && old.Line == line.Line && old.SieIp == line.SieIp;
                if (!same)   // 沒有改變就不寫檔，免得多出一樣的版本
                {
                    var config = editing == null ? _store.Current : _store.Current.Without(editing);
                    _store.Update(config.With(line));
                    ClosePreview();   // 清單已改變，先前的預覽不再正確
                }
                EndEdit();
            });
        }

        private void Delete()
        {
            var line = SelectedLine!;
            if (!_dialogs.Confirm(Loc.Format("sie_confirm_delete", line.Line, line.SieIp)))
                return;
            Try(() =>
            {
                _store.Update(_store.Current.Without(line));
                ClosePreview();
                if (Editing != null && SieConfig.SameLine(Editing, line))
                    EndEdit();
            });
        }

        private void PreviewReplace(SieConfig target)
        {
            var current = _store.Current;
            var changes = SieMerge.Diff(current, target);
            if (changes.Count == 0 && target.Port == current.Port && target.Release?.Version == current.Release?.Version)
            {
                ClosePreview();
                _dialogs.ShowInfo(Loc["sie_version_same"]);
                return;
            }
            _incoming = target;
            IsRestoring = true;
            Changes = changes.Select(c => new SieChangeRow(c, Loc, canChoose: false)).ToList();
            RaisePreview();
        }

        private void Try(Action action)
        {
            try
            {
                action();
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

        private void RaiseList()
        {
            Raise(nameof(Lines));
            Raise(nameof(Summary));
            Raise(nameof(EmptyHint));
            Raise(nameof(IsLocked));
            Raise(nameof(CanManage));
            Raise(nameof(CanEdit));
            Raise(nameof(CanUnlock));
            Raise(nameof(StatusText));
            foreach (var command in new[] { PublishCommand, UnlockCommand, AddCommand, EditCommand, DeleteCommand, SaveLineCommand })
                command.Refresh();
            Raise(nameof(EditTitle));
            Raise(nameof(SaveText));
            Raise(nameof(Versions));
            ExportCommand.Refresh();
        }

        private void RaisePreview()
        {
            foreach (var row in Changes)
                row.RefreshText();
            Raise(nameof(Changes));
            Raise(nameof(IsPreviewing));
            Raise(nameof(PortNote));
            Raise(nameof(PreviewTitle));
            Raise(nameof(ApplyText));
            ApplyCommand.Refresh();
            CancelCommand.Refresh();
        }
    }

    public sealed class SieVersionItem
    {
        public SieConfig Config { get; }
        private readonly string _text;

        public SieVersionItem(SieConfig config, DateTime time, Localizer loc)
        {
            Config = config;
            _text = (config.Release == null ? "" : "🔒 " + config.Release.Name + "　")
                + loc.Format("sie_version", time.ToString("yyyy-MM-dd HH:mm:ss"), config.Lines.Count);
        }

        public override string ToString() => _text;
    }

    public sealed class SieChangeRow : ObservableObject
    {
        private readonly Localizer _loc;
        private bool _isSelected;

        public SieChange Change { get; }

        public SieChangeRow(SieChange change, Localizer loc, bool canChoose = true)
        {
            CanSelect = canChoose && change.Kind != SieChangeKind.Keep;
            Change = change;
            _loc = loc;
            _isSelected = change.Kind != SieChangeKind.Keep;
        }

        public bool CanSelect { get; }
        public string Line => Change.Line;
        public string CurrentIp => Change.CurrentIp ?? "—";
        public string NewIp => Change.NewIp ?? (Change.Kind == SieChangeKind.Remove ? "—" : _loc["sie_not_in_file"]);
        public string KindText => _loc["sie_kind_" + Change.Kind.ToString().ToLowerInvariant()];

        public bool IsSelected
        {
            get => _isSelected;
            set => Set(ref _isSelected, value && CanSelect);
        }

        internal void RefreshText()
        {
            Raise(nameof(NewIp));
            Raise(nameof(KindText));
        }
    }
}
