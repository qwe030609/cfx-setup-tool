using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CfxSetup.Core
{
    /// <summary>
    /// recipe 中 automationId 欄位的寫法：
    /// <list type="bullet">
    /// <item><c>txtId</c>：AutomationId，最穩定，優先使用</item>
    /// <item><c>label:Port</c>：標題文字為 Port，取同一列右側最近的輸入欄位</item>
    /// <item><c>edit:3/9</c>：視窗中共 9 個輸入框的第 3 個；沒有 ID 也沒有標題時才使用。總數不同就視為找不到，避免程式改版後填錯欄位</item>
    /// <item><c>name:Save</c>：名稱為 Save 的按鈕或核取方塊</item>
    /// </list>
    /// </summary>
    public static class Locator
    {
        public const string LabelPrefix = "label:";
        public const string NamePrefix = "name:";
        public const string EditPrefix = "edit:";

        public static readonly string[] InputTypes = { "Edit", "CheckBox" };
        public static readonly string[] NamedTypes = { "Button", "CheckBox" };

        /// <summary>由 edit:3/9 取得從 0 開始的位置；寫法錯誤或總數不符時為 -1。</summary>
        public static int EditIndex(string locator, int count)
        {
            var parts = locator.Substring(EditPrefix.Length).Split('/');
            return parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int total)
                && total == count && number >= 1 && number <= total ? number - 1 : -1;
        }

        /// <summary>
        /// 找出標題右側、同一列中最近的欄位；找不到時回傳 -1。
        /// 掃描與實際操作共用這個規則，確保兩邊選到同一個元素。
        /// </summary>
        public static int NearestInput(Box label, IReadOnlyList<Box> inputs)
        {
            int best = -1;
            for (int i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                bool sameRow = input.Contains(label.CenterY) || label.Contains(input.CenterY);
                bool onRight = input.Left >= label.Right - 5;
                if (!input.IsEmpty && sameRow && onRight && (best < 0 || input.Left < inputs[best].Left))
                    best = i;
            }
            return label.IsEmpty ? -1 : best;
        }
    }

    /// <summary>元素在螢幕上的範圍。</summary>
    public readonly struct Box
    {
        public int Left { get; }
        public int Top { get; }
        public int Width { get; }
        public int Height { get; }

        public Box(int left, int top, int width, int height)
        {
            Left = left;
            Top = top;
            Width = width;
            Height = height;
        }

        public int Right => Left + Width;
        public int CenterY => Top + Height / 2;
        public bool IsEmpty => Width <= 0 || Height <= 0;
        public bool Contains(int y) => y >= Top && y <= Top + Height;
        public override string ToString() => $"{Left},{Top},{Width}x{Height}";
    }

    public enum CandidateKind { Text, CheckBox, Button }

    /// <summary>掃描到、可以放進 recipe 的元素。</summary>
    public sealed class Candidate
    {
        public CandidateKind Kind { get; }
        public string Label { get; }

        /// <summary>null 表示無法唯一指定這個元素，不能使用。</summary>
        public string? Locator { get; }
        public string Current { get; }
        public bool IsEnabled { get; }

        /// <summary>建議的設定值；沒有把握時為空字串，由使用者決定。</summary>
        public string Suggestion { get; }
        public Box Bounds { get; }

        public Candidate(CandidateKind kind, string label, string? locator, string current, bool isEnabled, string suggestion, Box bounds)
        {
            Kind = kind;
            Label = label;
            Locator = locator;
            Current = current;
            IsEnabled = isEnabled;
            Suggestion = suggestion;
            Bounds = bounds;
        }
    }

    /// <summary>從掃描結果找出可用的元素，並推測定位方式與對應的變數。</summary>
    public static class CandidateFinder
    {
        // 這些固定值不在 JSON 裡，但在各機台上都相同
        private static readonly string[] KnownFixedValues = { "eqpevent", "inline-control" };

        private static readonly string[] DangerWords =
        {
            "start", "run", "stop", "home", "reset", "zero", "initial", "origin", "move", "jog", "exit", "close", "delete", "power",
            "pass", "conveyor", "啟動", "启动", "開始", "开始", "停止", "原點", "原点", "復歸", "复位", "重置", "刪除", "删除", "關閉", "关闭",
        };

        /// <summary>名稱看起來會讓設備動作，或會關閉程式的按鈕。沒有名稱的按鈕無法判斷，一律視為有風險。</summary>
        public static bool LooksDangerous(string buttonName) =>
            buttonName.Trim().Length == 0 || DangerWords.Any(w => buttonName.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);

        public static IReadOnlyList<Candidate> Find(ElementInfo root, DeviceFile? sample, FieldLabels? known = null)
        {
            var all = root.SelfAndDescendants().ToList();
            var labels = all.Where(e => e.ControlType == "Text" && e.Name.Trim().Length > 0).ToList();
            var inputs = all.Where(e => Locator.InputTypes.Contains(e.ControlType)).ToList();
            var named = all.Where(e => Locator.NamedTypes.Contains(e.ControlType)).ToList();
            var edits = inputs.Where(e => e.ControlType == "Edit").ToList();
            var titles = known?.TitlesOf(root.Name, edits.Count);
            var boxes = inputs.Select(i => i.Bounds).ToList();
            var variables = sample?.Setup == null ? new Dictionary<string, string>()
                : Variables.All.ToDictionary(v => v, v => Variables.Expand("{" + v + "}", sample, sample.Setup));

            var result = new List<Candidate>();
            foreach (var element in all)
            {
                bool isInput = Locator.InputTypes.Contains(element.ControlType);
                if (!isInput && element.ControlType != "Button")
                    continue;

                var label = isInput ? LabelOf(element, labels, inputs, boxes) : null;
                string? locator = null;
                if (IsStableId(element.AutomationId) && all.Count(e => e.AutomationId == element.AutomationId) == 1)
                    locator = element.AutomationId;
                else if (label != null && labels.Count(l => l.Name.Trim() == label) == 1)
                    locator = Locator.LabelPrefix + label;
                else if (element.ControlType != "Edit" && element.Name.Trim().Length > 0
                         && named.Count(e => e.Name.Trim() == element.Name.Trim()) == 1)
                    locator = Locator.NamePrefix + element.Name.Trim();

                string? title = null;
                if (locator == null && element.ControlType == "Edit" && element.AutomationId.Length == 0)
                {
                    int index = edits.IndexOf(element);
                    locator = Locator.EditPrefix + (index + 1).ToString(CultureInfo.InvariantCulture) + "/" + edits.Count.ToString(CultureInfo.InvariantCulture);
                    title = element.Title.Length > 0 ? element.Title : titles?[index] ?? "#" + (index + 1).ToString(CultureInfo.InvariantCulture);
                }

                var kind = element.ControlType == "Edit" ? CandidateKind.Text
                    : element.ControlType == "CheckBox" ? CandidateKind.CheckBox : CandidateKind.Button;
                // 輸入框的 Name 不可靠：WinForms 會把其他標題當成它的名稱
                string text = kind == CandidateKind.Text ? label ?? title ?? element.AutomationId
                    : element.Name.Trim().Length > 0 ? element.Name.Trim() : label ?? element.AutomationId;
                string current = kind == CandidateKind.Text ? element.Value ?? ""
                    : kind == CandidateKind.CheckBox ? (element.ToggleState == "On" ? RecipeField.On : RecipeField.Off) : "";
                string suggestion = kind == CandidateKind.Text && locator != null
                    ? known?.Find(text) ?? Suggest(current, variables) : "";
                result.Add(new Candidate(kind, text, locator, current, element.IsEnabled, suggestion, element.Bounds));
            }
            return result.Select(c => IsComputed(c, result)
                ? new Candidate(c.Kind, c.Label, c.Locator, c.Current, c.IsEnabled, "", c.Bounds) : c).ToList();
        }

        /// <summary>主機與埠號另有欄位時，停用的網址欄位是程式自己組出來的，寫不進去也不需要寫。</summary>
        private static bool IsComputed(Candidate field, List<Candidate> all)
        {
            bool Has(string variable) => all.Any(c => c.Suggestion == variable);
            return !field.IsEnabled
                && ((field.Suggestion == "{networkUri}" && Has("{localHost}") && Has("{localPort}"))
                    || (field.Suggestion == "{sieUrl}" && Has("{sieHost}") && Has("{siePort}")));
        }

        /// <summary>目前值剛好等於某個變數時才建議；同一個值對應多個變數時不猜。</summary>
        private static string Suggest(string current, Dictionary<string, string> variables)
        {
            if (current.Length == 0)
                return "";
            if (KnownFixedValues.Contains(current))
                return current;
            var matches = variables.Where(v => string.Equals(v.Value, current, StringComparison.OrdinalIgnoreCase)).ToList();
            return matches.Count == 1 ? "{" + matches[0].Key + "}" : "";
        }

        private static string? LabelOf(ElementInfo input, List<ElementInfo> labels, List<ElementInfo> inputs, List<Box> boxes)
        {
            int index = inputs.IndexOf(input);
            return labels
                .Where(l => Locator.NearestInput(l.Bounds, boxes) == index)
                .OrderByDescending(l => l.Bounds.Right)
                .Select(l => l.Name.Trim())
                .FirstOrDefault();
        }

        /// <summary>排除純數字的 ID：那通常是執行時產生的，每次都不同。</summary>
        private static bool IsStableId(string id) => id.Trim().Length > 0 && !id.All(char.IsDigit);
    }
}
