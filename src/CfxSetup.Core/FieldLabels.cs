using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Core
{
    /// <summary>
    /// 已知的欄位標題與對應的值，例如 "Device ID" → {equipmentId}。
    /// 放在外部檔案，因為標題來自各機台軟體；機台尚未設定正確時，只能靠標題判斷。
    /// </summary>
    public sealed class FieldLabels
    {
        private readonly Dictionary<string, string> _values;
        private readonly Dictionary<string, IReadOnlyList<string>> _titles = new Dictionary<string, IReadOnlyList<string>>();

        public FieldLabels(IEnumerable<KeyValuePair<string, string>> values)
        {
            _values = new Dictionary<string, string>();
            foreach (var pair in values.Where(v => Variables.Names(v.Value).All(Variables.All.Contains)))
                _values[StepPlanner.Normalize(pair.Key)] = pair.Value;
        }

        private readonly HashSet<string> _dismiss = new HashSet<string>();

        /// <summary>已知這個視窗按下按鈕後會跳出「確定」提示。</summary>
        public bool HasDialogs(string window) => _dismiss.Contains(window);

        private readonly Dictionary<string, RecipeOpen> _openers = new Dictionary<string, RecipeOpen>();

        /// <summary>已知的開啟方式。有些選單要展開後才讀得到，掃描時找不到。</summary>
        public RecipeOpen? OpenerOf(string window) => _openers.TryGetValue(window, out var open) ? open : null;

        public static FieldLabels Empty { get; } = new FieldLabels(Array.Empty<KeyValuePair<string, string>>());

        /// <summary>檔案不存在時只依目前值推測。</summary>
        public static FieldLabels Load(string path) =>
            File.Exists(path) ? Parse(File.ReadAllText(path), Path.GetFileName(path)) : Empty;

        /// <summary>文字：標題對應的值。陣列：這個視窗的輸入框由上而下的標題，給讀不到標題的視窗使用。物件：titles 同上，open 是開啟這個視窗的方式。</summary>
        public static FieldLabels Parse(string text, string fileName)
        {
            var properties = JsonText.ParseObject(text, fileName).Properties().ToList();
            var labels = new FieldLabels(properties.Where(p => p.Value.Type == JTokenType.String)
                .Select(p => new KeyValuePair<string, string>(p.Name, (string)p.Value!)));
            foreach (var property in properties.Where(p => p.Value.Type == JTokenType.Array))
                labels._titles[property.Name] = property.Value.Select(v => v.ToString()).ToList();
            foreach (var property in properties.Where(p => p.Value.Type == JTokenType.Object))
            {
                try
                {
                    labels._openers[property.Name] = property.Value["open"]?.ToObject<RecipeOpen>()
                        ?? throw new CfxFileException(IssueCodes.MissingField, fileName, property.Name + ".open");
                    if (property.Value["dismissDialogs"] is JValue { Value: true })
                        labels._dismiss.Add(property.Name);
                    if (property.Value["titles"] is JArray titles)
                        labels._titles[property.Name] = titles.Select(v => v.ToString()).ToList();
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    throw new CfxFileException(IssueCodes.InvalidJson, fileName);
                }
            }
            return labels;
        }

        /// <summary>輸入框數量也要相同才採用；數量不同代表程式版本不同，順序不可信。</summary>
        public IReadOnlyList<string>? TitlesOf(string window, int count) =>
            _titles.TryGetValue(window, out var titles) && titles.Count == count ? titles : null;

        public string? Find(string label) => _values.TryGetValue(StepPlanner.Normalize(label), out var value) ? value : null;
    }
}
