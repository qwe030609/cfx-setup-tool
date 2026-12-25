using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace CfxSetup.Core
{
    /// <summary>
    /// 機台類型，以字串表示，與 JSON 及 recipe 中的值相同。
    /// 已知機台有固定名稱；其他機台由 JSON 的 alias 自動命名，不需要修改程式就能新增。
    /// </summary>
    public static class MachineTypes
    {
        public const string RtmCoating = "RTM_COATING";
        public const string AutoInsertion = "AUTO_INSERTION";
        public const string Aoi3D = "AOI_3D";
        public const string AutoUv = "AUTO_UV";

        /// <summary>固定名稱的機台，不包含自動命名的類型。</summary>
        public static IReadOnlyList<string> Known { get; } = new[] { RtmCoating, AutoInsertion, Aoi3D, AutoUv };

        private static readonly Dictionary<string, string> ByAlias =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Auto Coating machine"] = RtmCoating,
                ["Auto Insertion Machine"] = AutoInsertion,
                ["Auto 3D Soldering AOI Machine"] = Aoi3D,
            };

        // 完整的 alias 尚未確認，先以獨立的 "UV" 一詞判斷
        private static readonly Regex UvWord = new Regex(@"\bUV\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // 類型會成為 recipe 的檔名，所以只接受這些字元
        private static readonly Regex ValidPattern = new Regex(@"\A[A-Z0-9][A-Z0-9_]{0,59}\z", RegexOptions.CultureInvariant);
        private static readonly Regex WordPattern = new Regex("[A-Za-z0-9]+", RegexOptions.CultureInvariant);
        private static readonly Regex KindPattern = new Regex(@"\A[A-Z]{2}[0-9]{4}(?=[0-9]{4}\z)", RegexOptions.CultureInvariant);

        public static bool IsValid(string type) => ValidPattern.IsMatch(type);

        /// <summary>由 alias 判斷；alias 沒有可用的文字時，改用設備編號前段的種類代碼。都沒有時為 null。</summary>
        public static string? FromDevice(DeviceFile device)
        {
            var kind = KindPattern.Match(device.EquipmentId);
            return FromAlias(device.Alias) ?? (kind.Success ? "TYPE_" + kind.Value : null);
        }

        /// <summary>例如 "Auto coating AOI machine" 會命名為 AUTO_COATING_AOI。沒有英文字時為 null。</summary>
        public static string? FromAlias(string? alias) =>
            alias == null ? null
            : ByAlias.TryGetValue(alias.Trim(), out var type) ? type
            : UvWord.IsMatch(alias) ? AutoUv : Name(alias);

        private static string? Name(string alias)
        {
            var words = WordPattern.Matches(alias).Cast<Match>().Select(m => m.Value.ToUpperInvariant()).Where(w => w != "MACHINE").ToList();
            string name = string.Join("_", words);
            if (name.Length > 60)
                name = name.Substring(0, 60).TrimEnd('_');
            return name.Any(char.IsLetter) ? name : null;
        }
    }
}
