using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CfxSetup.Core
{
    /// <summary>支援的機台類型。以字串表示，與 JSON 及 recipe 中的值相同。</summary>
    public static class MachineTypes
    {
        public const string RtmCoating = "RTM_COATING";
        public const string AutoInsertion = "AUTO_INSERTION";
        public const string Aoi3D = "AOI_3D";
        public const string AutoUv = "AUTO_UV";

        public static IReadOnlyList<string> All { get; } = new[] { RtmCoating, AutoInsertion, Aoi3D, AutoUv };

        private static readonly Dictionary<string, string> ByAlias =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Auto Coating machine"] = RtmCoating,
                ["Auto Insertion Machine"] = AutoInsertion,
                ["Auto 3D Soldering AOI Machine"] = Aoi3D,
            };

        // 完整的 alias 尚未確認，先以獨立的 "UV" 一詞判斷
        private static readonly Regex UvWord = new Regex(@"\bUV\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>無法判斷時回傳 null，由使用者選擇。</summary>
        public static string? FromAlias(string? alias) =>
            alias == null ? null
            : ByAlias.TryGetValue(alias.Trim(), out var type) ? type
            : UvWord.IsMatch(alias) ? AutoUv : null;
    }
}
