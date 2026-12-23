using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>發佈資訊。有這項資訊的清單是鎖定的，內容不可再變更。</summary>
    public sealed class SieRelease
    {
        public int Version { get; }
        public DateTime Time { get; }
        public string By { get; }

        public SieRelease(int version, DateTime time, string by)
        {
            Version = version;
            Time = time;
            By = by;
        }

        public string Name => "R" + Version.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>線體與 SIE IP 的對照表。內容不可變，更新時產生新的物件。</summary>
    public sealed class SieConfig
    {
        public const int DefaultSiePort = 30031;
        private const string TimeFormat = "yyyy-MM-ddTHH:mm:ss";

        public string Site { get; }
        public int Port { get; }
        public IReadOnlyList<SieLine> Lines { get; }

        /// <summary>null 表示草稿，可以修改。</summary>
        public SieRelease? Release { get; }

        /// <summary>草稿是從哪一個發佈版改來的；null 表示從未發佈過。</summary>
        public int? BasedOn { get; }

        /// <summary>檔案標示為已發佈，但內容在發佈後被改過。這時視為草稿。</summary>
        public bool IsTampered { get; private set; }

        public SieConfig(string site, int port, IEnumerable<SieLine> lines, SieRelease? release = null, int? basedOn = null)
        {
            Release = release;
            BasedOn = basedOn;
            Site = site;
            Port = port;
            Lines = lines.OrderBy(l => l.Line, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static SieConfig Empty { get; } = new SieConfig("", DefaultSiePort, Array.Empty<SieLine>());

        public SieLine? Find(string? line) =>
            Lines.FirstOrDefault(l => string.Equals(l.Line, line, StringComparison.OrdinalIgnoreCase));

        public AmqpEndpoint EndpointOf(SieLine line) => new AmqpEndpoint(line.SieIp, Port);

        public SieConfig With(SieLine line) =>
            Draft(Lines.Where(l => !SameLine(l, line)).Concat(new[] { line }));

        public SieConfig Without(SieLine line) =>
            Draft(Lines.Where(l => !SameLine(l, line)));

        /// <summary>任何修改都會產生草稿，並記住來源版本。</summary>
        public SieConfig Draft(IEnumerable<SieLine>? lines = null, string? site = null, int? port = null) =>
            new SieConfig(site ?? Site, port ?? Port, lines ?? Lines, null, Release?.Version ?? BasedOn);

        public SieConfig AsRelease(SieRelease release) => new SieConfig(Site, Port, Lines, release);

        /// <summary>內容的檢查碼，與線體順序及檔案排版無關。用來發現發佈後的修改，不是防偽簽章。</summary>
        public string Checksum()
        {
            string text = Site + "\n" + Port.ToString(CultureInfo.InvariantCulture) + "\n"
                + string.Join("\n", Lines.OrderBy(l => l.Line, StringComparer.Ordinal).Select(l => l.Line + "=" + l.SieIp));
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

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
            int? basedOn = json["basedOn"] is JValue { Value: long b } && b > 0 && b <= int.MaxValue ? (int)b : (int?)null;
            var draft = new SieConfig(Text(json, "site"), port, lines, null, basedOn);
            return json["release"] is { Type: not JTokenType.Null } release ? WithRelease(draft, release as JObject) : draft;
        }

        private static SieConfig WithRelease(SieConfig config, JObject? json)
        {
            int version = json?["version"] is JValue { Value: long v } && v > 0 && v <= int.MaxValue ? (int)v : 0;
            bool valid = version > 0
                & DateTime.TryParseExact(Text(json, "releasedAt"), TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                & Text(json, "checksum") == config.Checksum();
            return valid
                ? config.AsRelease(new SieRelease(version, time, Text(json, "releasedBy")))
                : new SieConfig(config.Site, config.Port, config.Lines, null, version > 0 ? version : config.BasedOn) { IsTampered = true };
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
            if (Release != null)
            {
                json["release"] = new JObject
                {
                    ["version"] = Release.Version,
                    ["releasedAt"] = Release.Time.ToString(TimeFormat, CultureInfo.InvariantCulture),
                    ["releasedBy"] = Release.By,
                    ["checksum"] = Checksum(),
                };
            }
            else if (BasedOn != null)
            {
                json["basedOn"] = BasedOn;
            }
            JsonText.WriteFile(path, json.ToString(Formatting.Indented));
        }
    }
}
