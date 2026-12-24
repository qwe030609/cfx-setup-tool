using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Core
{
    /// <summary>新機台與範本不同、必須由使用者提供的內容。</summary>
    public sealed class DeviceIdentity
    {
        public string EquipmentId { get; }
        public string LineName { get; }
        public string Host { get; }

        public DeviceIdentity(string equipmentId, string lineName, string host)
        {
            EquipmentId = equipmentId;
            LineName = lineName;
            Host = host;
        }

        private static readonly Regex EquipmentPattern = new Regex(@"\A[A-Z]{2}[0-9]{8}\z", RegexOptions.CultureInvariant);

        /// <summary>接受設備編號或完整代號（CFX.X00.OT00000001），回傳設備編號；格式不對時為 null。</summary>
        public static string? ParseEquipmentId(string text)
        {
            string id = text.Trim().ToUpperInvariant().Split('.').Last();
            return EquipmentPattern.IsMatch(id) ? id : null;
        }
    }

    public sealed class TemplateChange
    {
        public string Path { get; }
        public string Old { get; }
        public string New { get; }

        public TemplateChange(string path, string old, string @new)
        {
            Path = path;
            Old = old;
            New = @new;
        }
    }

    public sealed class TemplateResult
    {
        public DeviceFile Device { get; }
        public IReadOnlyList<TemplateChange> Changes { get; }

        public TemplateResult(DeviceFile device, IReadOnlyList<TemplateChange> changes)
        {
            Device = device;
            Changes = changes;
        }
    }

    /// <summary>
    /// 平台上還沒有這台設備時，用其他線體同機台的 JSON 當範本產生。
    /// 找出範本中所有出現舊代號、設備編號、電腦名稱與線體的地方一起替換，不必逐一指定欄位。
    /// </summary>
    public static class DeviceTemplate
    {
        /// <summary>設備編號的前四碼代表設備種類；不同時很可能選錯範本。</summary>
        public static bool SameKind(DeviceFile template, string equipmentId) =>
            template.EquipmentId.Length >= 6 && equipmentId.Length >= 6
            && template.EquipmentId.Substring(0, 6) == equipmentId.Substring(0, 6);

        public static TemplateResult Create(DeviceFile template, DeviceIdentity identity, DateTime utcNow)
        {
            var local = AmqpEndpoint.Parse(template.NetworkUri)
                ?? throw new CfxFileException(IssueCodes.InvalidNetworkUri, template.NetworkUri);
            string handle = template.Handle.Substring(0, template.Handle.Length - template.EquipmentId.Length) + identity.EquipmentId;

            var replacements = new Dictionary<string, string>
            {
                [template.Handle] = handle, [template.EquipmentId] = identity.EquipmentId, [local.Host] = identity.Host,
            };
            if (template.LineName.Length > 0)
                replacements[template.LineName] = identity.LineName;
            // 一次比對所有舊值並以完整單字為準：不會重複替換，也不會誤改剛好包含線體名稱的其他文字
            var pattern = new Regex("(?<![A-Za-z0-9])(?:" + string.Join("|", replacements.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape))
                + ")(?![A-Za-z0-9])", RegexOptions.CultureInvariant);

            var json = template.CloneJson();
            json.Remove("cfxSetup");
            var changes = new List<TemplateChange>();
            foreach (var value in json.Descendants().OfType<JValue>().Where(v => v.Type == JTokenType.String).ToList())
            {
                string old = (string)value.Value!;
                Set(changes, value, old, pattern.Replace(old, m => replacements[m.Value]));
            }

            // 與原機台綁定的識別與時間不能沿用
            Reset(changes, json, "device.id", Guid.NewGuid().ToString());
            Reset(changes, json, "lastSynchronized", 0L);
            Reset(changes, json, "lastPushed", 0L);
            Reset(changes, json, "modified", (long)(utcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds);

            var device = DeviceFile.FromTemplate(handle + ".json", json, template.Handle);
            if (device.LineName != identity.LineName)
                throw new CfxFileException(IssueCodes.MissingField, template.FileName, "device.additionalProps.line_name");
            return new TemplateResult(device, changes);
        }

        private static void Reset(List<TemplateChange> changes, JObject json, string path, object value)
        {
            if (json.SelectToken(path) is JValue token)
                Set(changes, token, token.ToString(), value);
        }

        private static void Set(List<TemplateChange> changes, JValue token, string old, object value)
        {
            if (old == value.ToString())
                return;
            token.Value = value;
            changes.Add(new TemplateChange(token.Path, old, value.ToString()));
        }
    }
}
