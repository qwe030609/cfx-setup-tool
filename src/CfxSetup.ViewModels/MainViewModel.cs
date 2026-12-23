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

        /// <summary>T1B 模式支援的語言；語言名稱固定以該語言本身顯示。</summary>
        public IReadOnlyList<LanguageOption> Languages { get; } = new[]
        {
            new LanguageOption("zh-TW", "繁體中文"),
            new LanguageOption("en", "English"),
        };

        public MainViewModel(Localizer loc, GenerateViewModel generate, SieLinesViewModel sieLines)
        {
            Loc = loc;
            Generate = generate;
            SieLines = sieLines;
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
