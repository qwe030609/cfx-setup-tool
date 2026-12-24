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

        public FieldLabels(IEnumerable<KeyValuePair<string, string>> values)
        {
            _values = new Dictionary<string, string>();
            foreach (var pair in values.Where(v => Variables.Names(v.Value).All(Variables.All.Contains)))
                _values[StepPlanner.Normalize(pair.Key)] = pair.Value;
        }

        public static FieldLabels Empty { get; } = new FieldLabels(Array.Empty<KeyValuePair<string, string>>());

        /// <summary>檔案不存在時只依目前值推測。</summary>
        public static FieldLabels Load(string path) => !File.Exists(path) ? Empty
            : new FieldLabels(JsonText.ParseObject(File.ReadAllText(path), Path.GetFileName(path)).Properties()
                .Where(p => p.Value.Type == JTokenType.String)
                .Select(p => new KeyValuePair<string, string>(p.Name, (string)p.Value!)));

        public string? Find(string label) => _values.TryGetValue(StepPlanner.Normalize(label), out var value) ? value : null;
    }
}
