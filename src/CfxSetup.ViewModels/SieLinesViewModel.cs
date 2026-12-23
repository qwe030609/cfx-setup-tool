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
        private SieConfig? _incoming;
        private string _search = "";
        private string _newLine = "";
        private string _newIp = "";

        public Localizer Loc { get; }
        public IReadOnlyList<SieChangeRow> Changes { get; private set; } = Array.Empty<SieChangeRow>();

        public RelayCommand ImportCommand { get; }
        public RelayCommand ApplyCommand { get; }
        public RelayCommand CancelCommand { get; }
        public RelayCommand ExportCommand { get; }
        public RelayCommand SaveLineCommand { get; }

        public SieLinesViewModel(SieStore store, IDialogs dialogs, Localizer loc)
        {
            _store = store;
            _dialogs = dialogs;
            Loc = loc;
            ImportCommand = new RelayCommand(Import);
            ApplyCommand = new RelayCommand(Apply, () => IsPreviewing);
            CancelCommand = new RelayCommand(ClosePreview, () => IsPreviewing);
            ExportCommand = new RelayCommand(Export, () => _store.Current.Lines.Count > 0);
            SaveLineCommand = new RelayCommand(SaveLine, () => NewLine.Trim().Length > 0 && NewIp.Trim().Length > 0);

            store.Changed += (_, _) => RaiseList();
            loc.LanguageChanged += (_, _) =>
            {
                RaiseList();
                RaisePreview();
            };
        }

        public IReadOnlyList<SieLine> Lines => _store.Current.Lines
            .Where(l => l.Line.IndexOf(Search, StringComparison.OrdinalIgnoreCase) >= 0 || l.SieIp.Contains(Search))
            .ToList();

        public string Summary => Loc.Format("sie_summary", _store.Current.Lines.Count, _store.Current.Port);
        /// <summary>清單是空的時，說明檔案應該放在哪裡。</summary>
        public string EmptyHint => _store.Current.Lines.Count > 0 ? "" : Loc.Format("sie_empty", _store.FilePath);
        public bool IsPreviewing => _incoming != null;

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
                var changes = SieMerge.Preview(_store.Current, incoming);
                if (changes.All(c => c.Kind == SieChangeKind.Keep) && incoming.Port == _store.Current.Port)
                {
                    ClosePreview();
                    _dialogs.ShowInfo(Loc["sie_up_to_date"]);
                    return;
                }
                _incoming = incoming;
                Changes = changes.Select(c => new SieChangeRow(c, Loc)).ToList();
                RaisePreview();
            });
        }

        private void Apply() => Try(() =>
        {
            _store.Update(SieMerge.Apply(_store.Current, _incoming!, Changes.Where(c => c.IsSelected).Select(c => c.Change)));
            ClosePreview();
        });

        private void ClosePreview()
        {
            _incoming = null;
            Changes = Array.Empty<SieChangeRow>();
            RaisePreview();
        }

        private void Export()
        {
            string? path = _dialogs.SaveJsonFile("sie_config.json");
            if (path != null)
                Try(() => _store.Current.Save(path));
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
            if (old != null && old.SieIp != line.SieIp
                && !_dialogs.Confirm(Loc.Format("sie_confirm_update", old.Line, old.SieIp, line.SieIp)))
                return;

            Try(() =>
            {
                _store.Update(_store.Current.With(line));
                ClosePreview();   // 清單已改變，先前的預覽不再正確
                NewLine = "";
                NewIp = "";
            });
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
            ExportCommand.Refresh();
        }

        private void RaisePreview()
        {
            foreach (var row in Changes)
                row.RefreshText();
            Raise(nameof(Changes));
            Raise(nameof(IsPreviewing));
            Raise(nameof(PortNote));
            ApplyCommand.Refresh();
            CancelCommand.Refresh();
        }
    }

    public sealed class SieChangeRow : ObservableObject
    {
        private readonly Localizer _loc;
        private bool _isSelected;

        public SieChange Change { get; }

        public SieChangeRow(SieChange change, Localizer loc)
        {
            Change = change;
            _loc = loc;
            _isSelected = CanSelect;
        }

        public bool CanSelect => Change.Kind != SieChangeKind.Keep;
        public string Line => Change.Line;
        public string CurrentIp => Change.CurrentIp ?? "—";
        public string NewIp => Change.NewIp ?? _loc["sie_not_in_file"];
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
