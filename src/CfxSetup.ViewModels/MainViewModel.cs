using System.Collections.Generic;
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
        private ObservableObject _page;

        public Localizer Loc { get; }
        public GenerateViewModel Generate { get; }
        public SieLinesViewModel SieLines { get; }
        public RunViewModel Run { get; }
        public ScanViewModel Scan { get; }

        /// <summary>T1B 模式支援的語言；語言名稱固定以該語言本身顯示。</summary>
        public IReadOnlyList<LanguageOption> Languages { get; } = new[]
        {
            new LanguageOption("zh-TW", "繁體中文"),
            new LanguageOption("en", "English"),
        };

        public MainViewModel(Localizer loc, GenerateViewModel generate, SieLinesViewModel sieLines, RunViewModel run, ScanViewModel scan)
        {
            Loc = loc;
            Generate = generate;
            SieLines = sieLines;
            Run = run;
            Scan = scan;
            _page = generate;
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
                Raise(nameof(IsScanPage));
            }
        }

        public bool IsGeneratePage
        {
            get => Page == Generate;
            set { if (value) Page = Generate; }
        }

        public bool IsSiePage
        {
            get => Page == SieLines;
            set { if (value) Page = SieLines; }
        }

        public bool IsRunPage
        {
            get => Page == Run;
            set { if (value) Page = Run; }
        }

        public bool IsScanPage
        {
            get => Page == Scan;
            set
            {
                if (!value || Page == Scan)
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
