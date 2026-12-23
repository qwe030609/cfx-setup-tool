using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CfxSetup.Core;
using Newtonsoft.Json;

namespace CfxSetup.ViewModels
{
    /// <summary>介面文字。畫面以 {Binding Loc[key]} 取得，切換語言時會立即更新。</summary>
    public sealed class Localizer : ObservableObject
    {
        public const string Fallback = "en";
        private readonly Dictionary<string, Dictionary<string, string>> _texts;
        private string _language = Fallback;

        public Localizer(Dictionary<string, Dictionary<string, string>> texts)
        {
            if (!texts.ContainsKey(Fallback))
                throw new ArgumentException("缺少英文語言檔 en.json", nameof(texts));
            _texts = texts;
        }

        public static Localizer Load(string folder) => new Localizer(
            Directory.GetFiles(folder, "*.json").ToDictionary(
                f => Path.GetFileNameWithoutExtension(f),
                f => JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(f))
                     ?? new Dictionary<string, string>()));

        public string Language
        {
            get => _language;
            set
            {
                if (!_texts.ContainsKey(value) || !Set(ref _language, value))
                    return;
                Raise("Item[]");
                LanguageChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? LanguageChanged;

        /// <summary>目前語言沒有這段文字時用英文，仍沒有則顯示鍵值，不會出現空白。</summary>
        public string this[string key]
        {
            get
            {
                if (_texts[_language].TryGetValue(key, out var text) && text.Length > 0)
                    return text;
                return _texts[Fallback].TryGetValue(key, out text) ? text : key;
            }
        }

        public string Format(string key, params object[] args) =>
            string.Format(CultureInfo.InvariantCulture, this[key], args);

        public string Format(Issue issue) => issue.Code + " " + Format(issue.Code, issue.Args);
    }
}
