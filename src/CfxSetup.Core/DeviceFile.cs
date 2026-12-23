using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Core
{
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

        /// <summary>handle 的最後一段，例如 CFX.X00.OT00000001 的 OT00000001。</summary>
        public string EquipmentId => Handle.Split('.').Last();

        private DeviceFile(string path, JObject json)
        {
            Path = path;
            _json = json;
            Name = Required("device.name");
            Handle = Required("syncConfig.cfxEndpoint.handle");
            PropsHandle = Required("device.additionalProps.handle");
            NetworkUri = Required("syncConfig.cfxEndpoint.networkUri");
            LineName = Optional("device.additionalProps.line_name");
            Alias = Optional("device.additionalProps.alias");
        }

        public static DeviceFile Load(string path) => Parse(path, File.ReadAllText(path));

        public static DeviceFile Parse(string path, string text) =>
            new DeviceFile(path, JsonText.ParseObject(text, System.IO.Path.GetFileName(path)));

        /// <summary>產生加入 cfxSetup 的 JSON；原本已有 cfxSetup 時會取代。</summary>
        public string ToJson(string machineType, AmqpEndpoint sie)
        {
            var copy = (JObject)_json.DeepClone();
            copy["cfxSetup"] = new JObject
            {
                ["schemaVersion"] = 1,
                ["machineType"] = machineType,
                ["sieRemoteUrl"] = sie.ToString(),
            };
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
