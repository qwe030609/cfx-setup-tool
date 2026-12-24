using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Core
{
    /// <summary>「產生設定檔」加入的內容。</summary>
    public sealed class DeviceSetup
    {
        public string MachineType { get; }
        public AmqpEndpoint Sie { get; }

        public DeviceSetup(string machineType, AmqpEndpoint sie)
        {
            MachineType = machineType;
            Sie = sie;
        }
    }

    /// <summary>從設備平台匯出的機台 JSON。保留完整內容，輸出時只加上 cfxSetup。</summary>
    public sealed class DeviceFile
    {
        private readonly JObject _json;

        public string Path { get; }
        public string FileName => System.IO.Path.GetFileName(Path);

        public string Name { get; }
        public string Handle { get; }
        public string PropsHandle { get; }
        public string NetworkUri { get; }
        public string LineName { get; }
        public string Alias { get; }

        /// <summary>null 表示這是原始檔，或 cfxSetup 內容不正確。</summary>
        public DeviceSetup? Setup { get; }

        /// <summary>由哪一台的檔案當範本建立；從平台下載的檔案為 null。</summary>
        public string? CreatedFrom { get; private set; }

        /// <summary>handle 的最後一段，例如 CFX.X00.OT00000001 的 OT00000001。</summary>
        public string EquipmentId => Handle.Split('.').Last();

        private DeviceFile(string path, JObject json)
        {
            Path = path;
            _json = json;

            // 同一台設備在平台上可能有 PLC 與 CFX-ENDPOINT 兩筆。依內容判斷，不看檔名
            string protocol = Optional("syncConfig.protocol");
            if ((protocol.Length > 0 && protocol != "CFX-ENDPOINT")
                || Optional("device.name").StartsWith("PLC.", System.StringComparison.OrdinalIgnoreCase))
                throw new CfxFileException(IssueCodes.NotCfxEndpoint, FileName);

            Name = Required("device.name");
            Handle = Required("syncConfig.cfxEndpoint.handle");
            PropsHandle = Required("device.additionalProps.handle");
            NetworkUri = Required("syncConfig.cfxEndpoint.networkUri");
            LineName = Optional("device.additionalProps.line_name");
            Alias = Optional("device.additionalProps.alias");

            string machineType = Optional("cfxSetup.machineType");
            var sie = AmqpEndpoint.Parse(Optional("cfxSetup.sieRemoteUrl"));
            if (_json.SelectToken("cfxSetup.schemaVersion") is JValue { Value: 1L } && MachineTypes.All.Contains(machineType) && sie != null)
                Setup = new DeviceSetup(machineType, sie);
            string createdFrom = Optional("cfxSetup.createdFrom");
            CreatedFrom = createdFrom.Length > 0 ? createdFrom : null;
        }

        internal JObject CloneJson() => (JObject)_json.DeepClone();

        internal static DeviceFile FromTemplate(string path, JObject json, string templateHandle) =>
            new DeviceFile(path, json) { CreatedFrom = templateHandle };

        public static DeviceFile Load(string path) => Parse(path, File.ReadAllText(path));

        public static DeviceFile Parse(string path, string text) =>
            new DeviceFile(path, JsonText.ParseObject(text, System.IO.Path.GetFileName(path)));

        /// <summary>產生加入 cfxSetup 的 JSON；原本已有 cfxSetup 時會取代。</summary>
        public string ToJson(string machineType, AmqpEndpoint sie)
        {
            var copy = (JObject)_json.DeepClone();
            var setup = new JObject
            {
                ["schemaVersion"] = 1,
                ["machineType"] = machineType,
                ["sieRemoteUrl"] = sie.ToString(),
            };
            if (CreatedFrom != null)
                setup["createdFrom"] = CreatedFrom;
            copy["cfxSetup"] = setup;
            return copy.ToString(Newtonsoft.Json.Formatting.Indented);
        }

        private string Required(string path)
        {
            string value = Optional(path);
            if (value.Length == 0)
                throw new CfxFileException(IssueCodes.MissingField, FileName, path);
            return value;
        }

        private string Optional(string path) =>
            _json.SelectToken(path) is JValue { Type: JTokenType.String } v ? ((string)v.Value!).Trim() : "";
    }
}
