using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CfxSetup.Core
{
    /// <summary>畫面上一個元素的資訊，只供閱讀，不含任何操作。</summary>
    public sealed class ElementInfo
    {
        public string ControlType { get; set; } = "";
        public string AutomationId { get; set; } = "";
        public string Name { get; set; } = "";
        public string ClassName { get; set; } = "";
        public string? Value { get; set; }
        public string? ToggleState { get; set; }
        /// <summary>輸入框內建的標題。有些 WPF 元件把標題畫在輸入框裡，一般檢視看不到。</summary>
        public string Title { get; set; } = "";
        public bool IsEnabled { get; set; }
        public Box Bounds { get; set; }
        public List<ElementInfo> Children { get; } = new List<ElementInfo>();

        public IEnumerable<ElementInfo> SelfAndDescendants() =>
            new[] { this }.Concat(Children.SelectMany(c => c.SelfAndDescendants()));

        public int Count => 1 + Children.Sum(c => c.Count);

        /// <summary>縮排文字，一行一個元素；空白的屬性不列出。</summary>
        public string ToText()
        {
            var text = new StringBuilder();
            Append(text, 0);
            return text.ToString();
        }

        private void Append(StringBuilder text, int depth)
        {
            text.Append(' ', depth * 2).Append(ControlType);
            Add(text, "Id", AutomationId);
            Add(text, "Name", Name);
            Add(text, "Value", Value);
            Add(text, "Toggle", ToggleState);
            Add(text, "Class", ClassName);
            Add(text, "At", Bounds.IsEmpty ? null : Bounds.ToString());
            Add(text, "Title", Title);
            if (!IsEnabled)
                text.Append(" [disabled]");
            text.Append(Environment.NewLine);
            foreach (var child in Children)
                child.Append(text, depth + 1);
        }

        private static void Add(StringBuilder text, string label, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;
            string clean = value!.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
            text.Append(string.Format(CultureInfo.InvariantCulture, " {0}=\"{1}\"", label, clean));
        }
    }
}
