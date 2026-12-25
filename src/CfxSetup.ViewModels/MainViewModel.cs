using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CfxSetup.ViewModels
{
    public sealed class LanguageOption
    {
        public string Code { get; }
        public string Name { get; }

        public LanguageOption(string code, string name)
        {
            Code = code;
            Name = name;
        }
    }

    public sealed class MainViewModel : ObservableObject
    {
        private readonly IDialogs _dialogs;
        private readonly AccessControl _access;
        private ObservableObject _page;

        public Localizer Loc { get; }
        public GenerateViewModel Generate { get; }
        public SieLinesViewModel SieLines { get; }
        public RunViewModel Run { get; }
        public TemplateViewModel Template { get; }
        public BuilderViewModel Builder { get; }
        public ScanViewModel Scan { get; }

        /// <summary>支援的語言；語言名稱固定以該語言本身顯示。</summary>
        public IReadOnlyList<LanguageOption> Languages { get; } = new[]
        {
            new LanguageOption("zh-TW", "繁體中文"),
            new LanguageOption("en", "English"),
        };

        public MainViewModel(Localizer loc, GenerateViewModel generate, SieLinesViewModel sieLines, RunViewModel run, TemplateViewModel template, BuilderViewModel builder, ScanViewModel scan, IDialogs dialogs, AccessControl access)
        {
            Loc = loc;
            Generate = generate;
            SieLines = sieLines;
            Run = run;
            Builder = builder;
            Template = template;
            template.Created += (_, device) =>
            {
                generate.AddDevice(device);
                if (_dialogs!.Confirm(Loc.Format("template_added", device.EquipmentId)))
                    IsGeneratePage = true;
            };
            Scan = scan;
            _page = generate;
            _dialogs = dialogs;
            _access = access;
            generate.Generated += (_, e) => OnGenerated(e);
            builder.RunRequested += (_, path) =>
            {
                IsRunPage = true;
                _ = Run.OpenPathAsync(path);
            };
            LoginCommand = new RelayCommand(Login, () => !IsT1B);
            LogoutCommand = new RelayCommand(access.Logout, () => IsT1B && access.HasPassword);
            PasswordCommand = new RelayCommand(ChangePassword, () => IsT1B);
            access.Changed += (_, _) => OnAccessChanged();
            loc.LanguageChanged += (_, _) => RaiseMode();
            if (!IsT1B)
                IsRunPage = true;
        }

        public RelayCommand LoginCommand { get; }
        public RelayCommand LogoutCommand { get; }
        public RelayCommand PasswordCommand { get; }

        public bool IsT1B => _access.IsT1B;
        public bool CanLogout => IsT1B && _access.HasPassword;
        public string ModeText => Loc[IsT1B ? "mode_t1b" : "mode_ae"];
        public string WindowTitle => Loc["app_title"] + "　" + ModeText;
        public string PasswordText => Loc[_access.HasPassword ? "password_change" : "password_set"];
        public string PasswordHint => _access.HasPassword ? "" : Loc["password_missing"];

        private void Login()
        {
            string? password = _dialogs.AskPassword(Loc["password_enter"]);
            if (password != null && !_access.Login(password))
                _dialogs.ShowError(Loc["password_wrong"]);
        }

        private void ChangePassword()
        {
            string? password = _dialogs.AskPassword(Loc.Format("password_new", AccessControl.MinLength));
            if (password == null)
                return;
            if (password.Length < AccessControl.MinLength)
            {
                _dialogs.ShowError(Loc.Format("password_short", AccessControl.MinLength));
                return;
            }
            string? again = _dialogs.AskPassword(Loc["password_again"]);
            if (again == null)
                return;
            if (again != password)
            {
                _dialogs.ShowError(Loc["password_mismatch"]);
                return;
            }
            try
            {
                _access.SetPassword(password);
                _dialogs.ShowInfo(Loc["password_saved"]);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _dialogs.ShowError(ex.Message);
            }
        }

        private void OnAccessChanged()
        {
            if (!IsT1B && Page != SieLines)
                IsRunPage = true;
            RaiseMode();
            LoginCommand.Refresh();
            LogoutCommand.Refresh();
            PasswordCommand.Refresh();
        }

        private void RaiseMode()
        {
            Raise(nameof(IsT1B));
            Raise(nameof(CanLogout));
            Raise(nameof(ModeText));
            Raise(nameof(WindowTitle));
            Raise(nameof(PasswordText));
            Raise(nameof(PasswordHint));
        }

        /// <summary>目前顯示的頁面。WPF 依 ViewModel 的型別選擇對應畫面。</summary>
        public ObservableObject Page
        {
            get => _page;
            private set
            {
                if (!Set(ref _page, value))
                    return;
                Raise(nameof(IsGeneratePage));
                Raise(nameof(IsSiePage));
                Raise(nameof(IsRunPage));
                Raise(nameof(IsTemplatePage));
                Raise(nameof(IsBuilderPage));
                Raise(nameof(IsScanPage));
            }
        }

        public bool IsGeneratePage
        {
            get => Page == Generate;
            set { if (value && IsT1B) Page = Generate; }
        }

        public bool IsSiePage
        {
            get => Page == SieLines;
            set { if (value) Page = SieLines; }
        }

        public bool IsRunPage
        {
            get => Page == Run;
            set
            {
                if (!value || Page == Run)
                    return;
                Run.LoadFolder(Generate.OutputFolder);
                Page = Run;
            }
        }

        /// <summary>產生的檔案中有這台電腦的，就詢問是否直接前往執行。</summary>
        private void OnGenerated(GeneratedEventArgs e)
        {
            string done = Loc.Format("generate_done", e.Files.Count, e.Folder);
            Run.LoadFolder(e.Folder);
            var mine = Run.ConfigFiles.FirstOrDefault(f => f.IsThisComputer && e.Files.Contains(f.Path));
            if (mine == null)
            {
                _dialogs.ShowInfo(done);
                return;
            }
            if (!Run.HasRecipe(mine))
            {
                // 新機台還不能執行，直接帶到建立 Recipe，並選好這台的設定檔
                if (_dialogs.Confirm(done + "\n\n" + Loc.Format("generate_go_build", mine.EquipmentId, mine.MachineType)))
                {
                    Builder.LoadSample(mine.Path);
                    IsBuilderPage = true;
                }
                return;
            }
            if (_dialogs.Confirm(done + "\n\n" + Loc.Format("generate_go_run", mine.EquipmentId)))
            {
                Page = Run;
                Run.Open(mine);
            }
        }

        public bool IsTemplatePage
        {
            get => Page == Template;
            set { if (value && IsT1B) Page = Template; }
        }

        public bool IsBuilderPage
        {
            get => Page == Builder;
            set
            {
                if (!value || !IsT1B || Page == Builder)
                    return;
                Page = Builder;
                if (!Builder.HasSample)
                {
                    Run.LoadFolder(Generate.OutputFolder);
                    Builder.LoadSample(Run.ConfigFiles.FirstOrDefault(f => f.IsThisComputer)?.Path);
                }
                if (Builder.Rows.Count == 0)
                    Builder.RefreshCommand.Execute();
            }
        }

        public bool IsScanPage
        {
            get => Page == Scan;
            set
            {
                if (!value || !IsT1B || Page == Scan)
                    return;
                Page = Scan;
                Scan.RefreshCommand.Execute();   // 進入頁面時就列出目前的視窗
            }
        }

        public LanguageOption Language
        {
            get => Languages.FirstOrDefault(l => l.Code == Loc.Language) ?? Languages[0];
            set
            {
                if (value == null)
                    return;
                Loc.Language = value.Code;
                Raise();
            }
        }
    }
}
