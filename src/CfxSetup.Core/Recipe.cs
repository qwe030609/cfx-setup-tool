using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

namespace CfxSetup.Core
{
    /// <summary>要填寫的欄位。Value 可包含變數，例如 {equipmentId}。</summary>
    public sealed class RecipeField
    {
        [JsonProperty(Required = Required.Always)] public string Label { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string AutomationId { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string Value { get; set; } = "";
    }

    /// <summary>執行前必須已勾選的項目。工具只檢查，不代為勾選。</summary>
    public sealed class RecipeCheck
    {
        [JsonProperty(Required = Required.Always)] public string Label { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string AutomationId { get; set; } = "";
    }

    public enum RecipeActionType { Click, WaitChecked, WaitUnchecked }

    public sealed class RecipeAction
    {
        [JsonProperty(Required = Required.Always)] public RecipeActionType Type { get; set; }
        [JsonProperty(Required = Required.Always)] public string Label { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string AutomationId { get; set; } = "";

        /// <summary>只有這個核取方塊已勾選時才執行，否則略過。例如未連線時不需要按斷線。</summary>
        public string? OnlyIfChecked { get; set; }
        public int TimeoutMs { get; set; } = 10000;
    }

    public sealed class RecipeWindow
    {
        [JsonProperty(Required = Required.Always)] public string AutomationId { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public string Process { get; set; } = "";
    }

    /// <summary>一種機台的設定流程：填寫欄位並讀回核對後，才依序執行 Actions。</summary>
    public sealed class Recipe
    {
        [JsonProperty(Required = Required.Always)] public int SchemaVersion { get; set; }
        [JsonProperty(Required = Required.Always)] public string MachineType { get; set; } = "";
        [JsonProperty(Required = Required.Always)] public RecipeWindow Window { get; set; } = new RecipeWindow();
        [JsonProperty(Required = Required.Always)] public List<RecipeField> Fields { get; set; } = new List<RecipeField>();
        [JsonProperty(Required = Required.Always)] public List<RecipeAction> Actions { get; set; } = new List<RecipeAction>();
        public List<RecipeCheck> MustBeChecked { get; set; } = new List<RecipeCheck>();
        public bool RequiresRestart { get; set; }

        private static readonly JsonSerializerSettings Settings = new JsonSerializerSettings
        {
            ContractResolver = new CamelCasePropertyNamesContractResolver(),
            Converters = { new StringEnumConverter(new CamelCaseNamingStrategy(), allowIntegerValues: false) },
            MissingMemberHandling = MissingMemberHandling.Error,   // 拼錯的欄位名稱要報錯，不可默默忽略
        };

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
                : !MachineTypes.All.Contains(recipe.MachineType) ? "machineType"
                : recipe.Fields.Count == 0 ? "fields"
                : recipe.Fields.Select(f => f.AutomationId).Distinct().Count() != recipe.Fields.Count ? "fields: duplicate automationId"
                : recipe.AllIds().Any(string.IsNullOrWhiteSpace) ? "automationId"
                : recipe.Actions.Any(a => a.TimeoutMs < 0) ? "timeoutMs"
                : recipe.Fields.SelectMany(f => Variables.Names(f.Value)).FirstOrDefault(v => !Variables.All.Contains(v)) is { } unknown ? "{" + unknown + "}"
                : null;
            if (problem != null)
                throw new CfxFileException(IssueCodes.InvalidRecipe, fileName, problem);
            return recipe!;
        }

        private IEnumerable<string?> AllIds() =>
            new[] { Window.AutomationId, Window.Process }
                .Concat(Fields.Select(f => f.AutomationId))
                .Concat(Actions.Select(a => a.AutomationId))
                .Concat(MustBeChecked.Select(c => c.AutomationId));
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
