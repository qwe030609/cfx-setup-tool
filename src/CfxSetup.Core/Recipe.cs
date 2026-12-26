using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace CfxSetup.Core
{
    public enum RecipeFieldType { Text, CheckBox }

    /// <summary>
    /// 要設定的欄位，依順序處理。文字欄位的 Value 可包含變數，例如 {equipmentId}；
    /// 核取方塊的 Value 為 On 或 Off。
    /// </summary>
    public sealed class RecipeField
    {
        public const string On = "On";
        public const string Off = "Off";

        public RecipeFieldType Type { get; set; }
        [JsonProperty(Required = Required.Always)] public string Label { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string AutomationId { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string Value { get; set; } = "";

        /// <summary>欄位需要先輸入密碼才能修改時使用；沒有變更時不會解鎖。</summary>
        public RecipeUnlock? Unlock { get; set; }
    }

    /// <summary>點選欄位後出現的數字鍵盤視窗。密碼不可出現在畫面、記錄或錯誤訊息中。</summary>
    public sealed class RecipeUnlock
    {
        [JsonProperty(Required = Required.Always)] public string WindowId { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string Password { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string EnterButton { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string CancelButton { get; set; } = "";
    }

    /// <summary>選單先開啟一個中間視窗，再按其中的按鈕才會出現設定視窗。</summary>
    public sealed class RecipeVia
    {
        /// <summary>中間視窗標題的開頭；標題後面常有版本號，所以不比對全部。</summary>
        [JsonProperty(Required = Required.Always)] public string Window { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string Button { get; set; } = "";
    }

    /// <summary>錄製的一個開啟步驟：在某個視窗中觸發某個元素。</summary>
    public sealed class RecipeOpenStep
    {
        /// <summary>視窗標題的開頭；只用來區分同名的元素，可以是空字串。</summary>
        public string Window { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string Type { get; set; } = "";
        public string AutomationId { get; set; } = "";
        public string Name { get; set; } = "";

        /// <summary>只有圖示、沒有名稱的元素，以「上層元素的 ID」與「同類元素中的第幾個，例如 1/5」尋找。</summary>
        public string Parent { get; set; } = "";
        public string Position { get; set; } = "";

        [JsonIgnore] public bool CanFind => AutomationId.Length > 0 || Name.Trim().Length > 0 || Position.Length > 0;

        public bool SameAs(RecipeOpenStep other) => Window == other.Window && Type == other.Type && AutomationId == other.AutomationId
            && Name == other.Name && Parent == other.Parent && Position == other.Position;
    }

    /// <summary>
    /// 設定視窗沒開時，從主視窗的選單開啟它。
    /// 主視窗或選單沒有 ID 時，WindowId 與 MenuId 留空，改以選單第一層的名稱在該程式的視窗中尋找。
    /// </summary>
    public sealed class RecipeOpen
    {
        /// <summary>null 表示選單會直接開啟設定視窗。</summary>
        public RecipeVia? Via { get; set; }

        /// <summary>錄製的步驟；有值時取代其他欄位。執行時從最後一個目前看得到的步驟開始。</summary>
        public List<RecipeOpenStep>? Steps { get; set; }

        /// <summary>開啟過程中多出來的中間視窗，完成後要一併關閉。</summary>
        public IReadOnlyList<string> IntermediateWindows()
        {
            if (Steps == null)
                return Via == null ? Array.Empty<string>() : new[] { Via.Window };
            return Steps.Where(s => s.Type != "MenuItem" && s.Window.Length > 0 && s.Window != Steps[0].Window).Select(s => s.Window).Distinct().ToList();
        }

        [JsonProperty(Required = Required.Always)] public string WindowId { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string MenuId { get; set; } = "";

        /// <summary>由上而下的選單名稱，前後空白不計。只以圖示顯示的項目名稱為空字串。</summary>
        [JsonProperty(Required = Required.Always)] public List<string> Path { get; set; } = new List<string>();
    }

    public enum RecipeActionType { Click, WaitChecked, WaitUnchecked, WaitEnabled }

    public sealed class RecipeAction
    {
        [JsonProperty(Required = Required.Always)] public RecipeActionType Type { get; set; }
        [JsonProperty(Required = Required.Always)] public string Label { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string AutomationId { get; set; } = "";

        /// <summary>只有這個核取方塊已勾選時才執行，否則略過。例如未連線時不需要按斷線。</summary>
        public string? OnlyIfChecked { get; set; }

        /// <summary>按鈕停用時略過，而不是等待它可用。</summary>
        public bool OnlyIfEnabled { get; set; }
        public int TimeoutMs { get; set; } = 10000;
    }

    public sealed class RecipeWindow
    {
        public string AutomationId { get; set; } = "";

        /// <summary>視窗沒有 AutomationId 時，改用完整標題尋找。</summary>
        public string? Title { get; set; }
        [JsonProperty(Required = Required.Always)] public string Process { get; set; } = "";
        public RecipeOpen? Open { get; set; }
    }

    /// <summary>
    /// 允許由工具重新啟動機台的 CFX 程式。只能用在獨立的 CFX 小程式，不可用在機台主程式。
    /// 兩個欄位用來在關閉前讀出程式要監聽的位址；視窗上沒有時可以省略。
    /// </summary>
    public sealed class RecipeRestart
    {
        public string? ListenIpId { get; set; }
        public string? ListenPortId { get; set; }

        /// <summary>掃描當時的位址與埠號。視窗讀不到時使用，例如同時開了兩個。</summary>
        public string? ListenIp { get; set; }
        public int? ListenPort { get; set; }

        public static int? ParsePort(string? text) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int port) && port >= 1 && port <= 65535 ? port : (int?)null;
    }

    /// <summary>引導流程的一步，給讀不到畫面元素的機台使用。</summary>
    public sealed class GuideStep
    {
        /// <summary>欄位或動作的名稱，與機台畫面上的文字相同。</summary>
        [JsonProperty(Required = Required.Always)] public string Label { get; set; } = "";

        /// <summary>各語言的操作說明，例如 "zh-TW"、"en"。</summary>
        public Dictionary<string, string> Text { get; set; } = new Dictionary<string, string>();

        /// <summary>要填的值，可包含變數；null 表示由使用者操作後按「完成」。</summary>
        public string? Value { get; set; }

        /// <summary>原本內容應有的格式（規則運算式）；不符時先提醒，避免點錯欄位。</summary>
        public string? Expect { get; set; }

        public string TextFor(string language) =>
            Text.TryGetValue(language, out var text) || Text.TryGetValue("en", out text) ? text : "";

        internal bool HasValidExpect()
        {
            try
            {
                _ = new Regex(Expect ?? "");
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }

    /// <summary>一種機台的設定流程：填寫欄位並讀回核對後，才依序執行 Actions。</summary>
    public sealed class Recipe
    {
        [JsonProperty(Required = Required.Always)] public int SchemaVersion { get; set; }
        [JsonProperty(Required = Required.Always)] public string MachineType { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public RecipeWindow Window { get; set; } = new RecipeWindow();
        [JsonProperty(Required = Required.Always)] public List<RecipeField> Fields { get; set; } = new List<RecipeField>();
        [JsonProperty(Required = Required.Always)] public List<RecipeAction> Actions { get; set; } = new List<RecipeAction>();

        /// <summary>填寫欄位之前要執行的步驟，例如連線中無法編輯時先斷線。</summary>
        public List<RecipeAction> Before { get; set; } = new List<RecipeAction>();
        public bool RequiresRestart { get; set; }

        /// <summary>按下按鈕後跳出只有「確定」的提示時，自動按掉。訊息看起來像失敗時仍會停止。</summary>
        public bool DismissDialogs { get; set; }

        /// <summary>有值時改用引導流程，不使用 Fields 與 Actions。</summary>
        public List<GuideStep>? Guide { get; set; }

        /// <summary>null 表示這種機台不提供重新啟動。</summary>
        public RecipeRestart? Restart { get; set; }

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Converters = { new StringEnumConverter(new CamelCaseNamingStrategy(), allowIntegerValues: false) },
            MissingMemberHandling = MissingMemberHandling.Error,   // 拼錯的欄位名稱要報錯，不可默默忽略
        };

        public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented, new JsonSerializerSettings
        {
            ContractResolver = Settings.ContractResolver, Converters = Settings.Converters, NullValueHandling = NullValueHandling.Ignore,
        });

        public static Recipe Load(string path) => Parse(File.ReadAllText(path), Path.GetFileName(path));

        public static Recipe Parse(string text, string fileName)
        {
            Recipe? recipe;
            try
            {
                recipe = JsonConvert.DeserializeObject<Recipe>(text, Settings);
            }
            catch (JsonException ex)
            {
                throw new CfxFileException(IssueCodes.InvalidRecipe, fileName, ex.Message);
            }

            string? problem =
                recipe == null ? "empty"
                : recipe.SchemaVersion != 1 ? "schemaVersion"
                : !MachineTypes.IsValid(recipe.MachineType) ? "machineType"
                : recipe.Guide != null && (recipe.Guide.Count == 0 || recipe.Guide.Any(g => g.Label.Trim().Length == 0 || !g.HasValidExpect())) ? "guide"
                : recipe.Guide == null && recipe.Fields.Count == 0 ? "fields"
                : recipe.Fields.Select(f => f.AutomationId).Distinct().Count() != recipe.Fields.Count ? "fields: duplicate automationId"
                : recipe.Guide == null && recipe.Window.AutomationId.Length == 0 && recipe.Window.Title == null ? "window"
                : recipe.AllIds().Any(string.IsNullOrWhiteSpace) ? "automationId"
                : recipe.Fields.Any(f => f.Type == RecipeFieldType.CheckBox && f.Value != RecipeField.On && f.Value != RecipeField.Off) ? "checkBox value"
                : recipe.Window.Open is { Path: { Count: 0 }, Steps: null } ? "open.path"
                : recipe.Window.Open?.Steps is { } steps && (steps.Count == 0 || steps.Any(s => !s.CanFind)) ? "open.steps"
                : recipe.Window.Open?.Via is { } via && (via.Window.Trim().Length == 0 || via.Button.Trim().Length == 0) ? "open.via"
                : recipe.Fields.Any(f => f.Unlock != null && !Regex.IsMatch(f.Unlock.Password, @"\A[0-9]+\z")) ? "unlock.password"
                : recipe.Restart?.ListenPort is < 1 or > 65535 ? "restart.listenPort"
                : recipe.Before.Concat(recipe.Actions).Any(a => a.TimeoutMs < 0) ? "timeoutMs"
                : recipe.Fields.Select(f => f.Value).Concat((recipe.Guide ?? new List<GuideStep>()).Select(g => g.Value ?? "")).SelectMany(Variables.Names).FirstOrDefault(v => !Variables.All.Contains(v)) is { } unknown ? "{" + unknown + "}"
                : null;
            if (problem != null)
                throw new CfxFileException(IssueCodes.InvalidRecipe, fileName, problem);
            return recipe!;
        }

        private IEnumerable<string?> AllIds() =>
            new[] { Window.Process }
                .Concat(Fields.Select(f => f.AutomationId))
                .Concat(Before.Concat(Actions).Select(a => a.AutomationId));
    }

    /// <summary>recipe 中可使用的變數。</summary>
    public static class Variables
    {
        private static readonly Regex Pattern = new Regex(@"\{([^{}]*)\}", RegexOptions.CultureInvariant);

        public static IReadOnlyList<string> All { get; } = new[]
        {
            "handle", "equipmentId", "networkUri", "localHost", "localPort", "sieUrl", "sieHost", "siePort",
        };

        public static IEnumerable<string> Names(string template) =>
            Pattern.Matches(template).Cast<Match>().Select(m => m.Groups[1].Value);

        public static string Expand(string template, DeviceFile device, DeviceSetup setup)
        {
            var local = AmqpEndpoint.Parse(device.NetworkUri)
                ?? throw new CfxFileException(IssueCodes.InvalidNetworkUri, device.NetworkUri);
            return Pattern.Replace(template, m => m.Groups[1].Value switch
            {
                "handle" => device.Handle,
                "equipmentId" => device.EquipmentId,
                "networkUri" => local.ToString(),
                "localHost" => local.Host,
                "localPort" => Text(local.Port),
                "sieUrl" => setup.Sie.ToString(),
                "sieHost" => setup.Sie.Host,
                "siePort" => Text(setup.Sie.Port),
                var name => throw new ArgumentException("Unknown variable " + name),
            });
        }

        private static string Text(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
