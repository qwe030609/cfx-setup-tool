using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Core
{
    public sealed class SieLine
    {
        public string Line { get; }
        public string SieIp { get; }

        public SieLine(string line, string sieIp)
        {
            Line = line;
            SieIp = sieIp;
        }

        public override string ToString() => $"{Line}  {SieIp}";
    }

    /// <summary>線體與 SIE IP 的對照表。內容不可變，更新時產生新的物件。</summary>
    public sealed class SieConfig
    {
        public const int DefaultSiePort = 30031;

        public string Site { get; }
        public int Port { get; }
        public IReadOnlyList<SieLine> Lines { get; }

        public SieConfig(string site, int port, IEnumerable<SieLine> lines)
        {
            Site = site;
            Port = port;
            Lines = lines.OrderBy(l => l.Line, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static SieConfig Empty { get; } = new SieConfig("", DefaultSiePort, Array.Empty<SieLine>());

        public SieLine? Find(string? line) =>
            Lines.FirstOrDefault(l => string.Equals(l.Line, line, StringComparison.OrdinalIgnoreCase));

        public AmqpEndpoint EndpointOf(SieLine line) => new AmqpEndpoint(line.SieIp, Port);

        public SieConfig With(SieLine line) =>
            new SieConfig(Site, Port, Lines.Where(l => !SameLine(l, line)).Concat(new[] { line }));

        public SieConfig Without(SieLine line) =>
            new SieConfig(Site, Port, Lines.Where(l => !SameLine(l, line)));

        public static bool SameLine(SieLine a, SieLine b) =>
            string.Equals(a.Line, b.Line, StringComparison.OrdinalIgnoreCase);

        /// <summary>只接受完整的 IPv4；IPAddress.TryParse 會把 "10.1" 也當成合法。</summary>
        public static bool IsValidIp(string? ip) =>
            ip != null
            && ip.Split('.').Length == 4
            && IPAddress.TryParse(ip, out var parsed)
            && parsed.AddressFamily == AddressFamily.InterNetwork
            && parsed.ToString() == ip;

        /// <param name="allowEmpty">工具自己的檔案可以是空的（全部刪除後）；匯入的檔案不行，那通常是選錯檔案。</param>
        public static SieConfig Load(string path, bool allowEmpty = false) =>
            Parse(File.ReadAllText(path), Path.GetFileName(path), allowEmpty);

        public static SieConfig Parse(string text, string fileName, bool allowEmpty = false)
        {
            var json = JsonText.ParseObject(text, fileName);
            if (json["schemaVersion"] is not JValue { Value: 1L })
                throw new CfxFileException(IssueCodes.InvalidSieConfig, fileName, "schemaVersion");

            int port = DefaultSiePort;
            if (json["defaultPort"] is { } token)
            {
                if (token is not JValue { Value: long p } || p < 1 || p > 65535)
                    throw new CfxFileException(IssueCodes.InvalidSieConfig, fileName, "defaultPort");
                port = (int)p;
            }

            if (json["lines"] is not JArray array || (array.Count == 0 && !allowEmpty))
                throw new CfxFileException(IssueCodes.InvalidSieConfig, fileName, "lines");

            var lines = new List<SieLine>();
            for (int i = 0; i < array.Count; i++)
            {
                string where = "lines[" + i.ToString(CultureInfo.InvariantCulture) + "]";
                var item = array[i] as JObject;
                var line = new SieLine(Text(item, "line"), Text(item, "sieIp"));
                if (line.Line.Length == 0)
                    throw new CfxFileException(IssueCodes.InvalidSieConfig, fileName, where + ".line");
                if (!IsValidIp(line.SieIp))
                    throw new CfxFileException(IssueCodes.InvalidSieConfig, fileName, where + ".sieIp");
                if (lines.Any(l => SameLine(l, line)))
                    throw new CfxFileException(IssueCodes.InvalidSieConfig, fileName, where + ".line = " + line.Line);
                lines.Add(line);
            }
            return new SieConfig(Text(json, "site"), port, lines);
        }

        private static string Text(JObject? obj, string name) =>
            obj?[name] is JValue { Type: JTokenType.String } v ? ((string)v.Value!).Trim() : "";

        public void Save(string path)
        {
            var json = new JObject
            {
                ["schemaVersion"] = 1,
                ["site"] = Site,
                ["defaultPort"] = Port,
                ["lines"] = new JArray(Lines.Select(l => new JObject { ["line"] = l.Line, ["sieIp"] = l.SieIp })),
            };
            JsonText.WriteFile(path, json.ToString(Formatting.Indented));
        }
    }
}
