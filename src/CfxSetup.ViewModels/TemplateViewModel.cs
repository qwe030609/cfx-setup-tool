using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    /// <summary>平台上還沒有機台 JSON 時，由其他線體的同機台建立，再交給「產生設定檔」輸出。</summary>
    public sealed class TemplateViewModel : ObservableObject
    {
        private readonly SieStore _store;
        private readonly IDialogs _dialogs;
        private readonly string _computer;
        private DeviceFile? _template;
        private TemplateResult? _result;
        private string _equipmentId = "";
        private string _host;
        private SieLine? _line;

        public Localizer Loc { get; }
        public IReadOnlyList<SieLine> Lines => _store.Current.Lines;
        public RelayCommand OpenCommand { get; }
        public RelayCommand ThisComputerCommand { get; }
        public RelayCommand AddCommand { get; }

        /// <summary>建立好的機台，由 MainViewModel 加入「產生設定檔」。</summary>
        public event EventHandler<DeviceFile>? Created;

        public TemplateViewModel(SieStore store, IDialogs dialogs, Localizer loc, string computer)
        {
            _store = store;
            _dialogs = dialogs;
            _computer = computer;
            _host = computer;
            Loc = loc;
            OpenCommand = new RelayCommand(() => LoadTemplate(_dialogs.OpenJsonFile()));
            ThisComputerCommand = new RelayCommand(() => Host = _computer);
            AddCommand = new RelayCommand(Add, () => _result != null);
            store.Changed += (_, _) =>
            {
                string? name = Line?.Line;
                Raise(nameof(Lines));
                Line = _store.Current.Find(name);
                Update();
            };
            loc.LanguageChanged += (_, _) => Update();
        }

        public string TemplateText => _template == null ? Loc["template_none"]
            : $"{_template.Handle}    {_template.Alias}    {_template.LineName}";

        public string EquipmentId
        {
            get => _equipmentId;
            set
            {
                if (Set(ref _equipmentId, value))
                    Update();
            }
        }

        public string Host
        {
            get => _host;
            set
            {
                if (Set(ref _host, value))
                    Update();
            }
        }

        public SieLine? Line
        {
            get => _line;
            set
            {
                if (Set(ref _line, value))
                    Update();
            }
        }

        /// <summary>自動辨識出需要變更的欄位。</summary>
        public IReadOnlyList<TemplateChange> Changes => _result?.Changes ?? Array.Empty<TemplateChange>();

        /// <summary>還不能建立的原因；可以建立時為空字串。</summary>
        public string Problem { get; private set; } = "";
        public string Warning { get; private set; } = "";

        public void LoadTemplate(string? path)
        {
            if (path == null)
                return;
            try
            {
                _template = DeviceFile.Load(path);
                Update();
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

        private void Update()
        {
            _result = null;
            Warning = "";
            string? id = DeviceIdentity.ParseEquipmentId(EquipmentId);
            string host = Host.Trim();
            string? templateHost = _template == null ? null : AmqpEndpoint.Parse(_template.NetworkUri)?.Host;
            Problem =
                _template == null ? Loc["template_need_file"]
                : id == null ? Loc["template_need_id"]
                : id == _template.EquipmentId ? Loc["template_same_id"]
                : Line == null ? Loc["template_need_line"]
                : AmqpEndpoint.Parse("amqp://" + host + ":1") == null ? Loc["template_need_host"]
                : string.Equals(host, templateHost, StringComparison.OrdinalIgnoreCase) ? Loc["template_same_host"]
                : "";
            if (Problem.Length == 0)
            {
                try
                {
                    _result = DeviceTemplate.Create(_template!, new DeviceIdentity(id!, Line!.Line, host), DateTime.UtcNow);
                    if (!DeviceTemplate.SameKind(_template!, id!))
                        Warning = Loc.Format("template_other_kind", id!.Substring(0, 6), _template!.EquipmentId.Substring(0, 6));
                }
                catch (CfxFileException ex)
                {
                    Problem = Loc.Format(ex.Issue);
                }
            }
            Raise(nameof(TemplateText));
            Raise(nameof(Changes));
            Raise(nameof(Problem));
            Raise(nameof(Warning));
            AddCommand.Refresh();
        }

        private void Add()
        {
            if (Warning.Length > 0 && !_dialogs.Confirm(Warning + Environment.NewLine + Loc["template_confirm_kind"]))
                return;
            var device = _result!.Device;
            EquipmentId = "";   // 保留範本，方便接著建立下一台
            Created?.Invoke(this, device);
        }
    }
}
