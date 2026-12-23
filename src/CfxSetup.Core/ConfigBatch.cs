using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CfxSetup.Core
{
    /// <summary>一台機台要輸出的內容：原始檔加上使用者的選擇。</summary>
    public sealed class ConfigItem
    {
        public DeviceFile Device { get; }
        public string? MachineType { get; set; }
        public SieLine? Sie { get; set; }

        public ConfigItem(DeviceFile device, SieConfig sie)
        {
            Device = device;
            MachineType = MachineTypes.FromAlias(device.Alias);
            Sie = sie.Find(device.LineName);
        }
    }

    public static class ConfigBatch
    {
        /// <summary>檢查其中一台；重複項目需要和整批比較。</summary>
        public static IReadOnlyList<Issue> Validate(ConfigItem item, IReadOnlyCollection<ConfigItem> batch)
        {
            var issues = new List<Issue>();
            var device = item.Device;

            if (device.Name != device.Handle || device.PropsHandle != device.Handle)
                issues.Add(Issue.Error(IssueCodes.HandleMismatch, device.Name, device.PropsHandle, device.Handle));

            if (!string.Equals(Path.GetFileNameWithoutExtension(device.Path), device.Handle, StringComparison.OrdinalIgnoreCase))
                issues.Add(Issue.Error(IssueCodes.FileNameMismatch, device.Handle + ".json"));

            var local = AmqpEndpoint.Parse(device.NetworkUri);
            if (local == null)
                issues.Add(Issue.Error(IssueCodes.InvalidNetworkUri, device.NetworkUri));

            if (item.MachineType == null)
                issues.Add(Issue.Error(IssueCodes.MachineTypeRequired, device.Alias));

            if (item.Sie == null)
                issues.Add(Issue.Error(IssueCodes.LineRequired, device.LineName));
            else if (!string.Equals(item.Sie.Line, device.LineName, StringComparison.OrdinalIgnoreCase))
                issues.Add(Issue.Warning(IssueCodes.LineDiffers, device.LineName, item.Sie.Line));

            var others = batch.Where(b => !ReferenceEquals(b, item)).Select(b => b.Device).ToList();
            if (others.Any(o => string.Equals(o.Handle, device.Handle, StringComparison.OrdinalIgnoreCase)))
                issues.Add(Issue.Error(IssueCodes.DuplicateHandle, device.Handle));
            if (local != null && others.Any(o => string.Equals(
                    AmqpEndpoint.Parse(o.NetworkUri)?.Host, local.Host, StringComparison.OrdinalIgnoreCase)))
                issues.Add(Issue.Error(IssueCodes.DuplicateHost, local.Host));

            return issues;
        }

        public static string OutputPath(ConfigItem item, string folder) =>
            Path.Combine(folder, item.Device.FileName);

        /// <summary>輸出整批檔案。任何一台有錯誤，或輸出位置會蓋掉原始檔時，都不會寫入任何檔案。</summary>
        public static IReadOnlyList<string> Write(IReadOnlyCollection<ConfigItem> batch, SieConfig sie, string folder)
        {
            var error = batch.SelectMany(i => Validate(i, batch)).FirstOrDefault(i => i.Severity == Severity.Error);
            if (error != null)
                throw new CfxFileException(error.Code, error.Args);
            if (batch.Any(i => IsSourceFolder(i, folder)))
                throw new CfxFileException(IssueCodes.OutputIsSourceFolder, folder);

            // 先全部轉成文字，確定沒問題才開始寫檔
            var files = batch
                .Select(i => new { Path = OutputPath(i, folder), Text = i.Device.ToJson(i.MachineType!, sie.EndpointOf(i.Sie!)) })
                .ToList();
            Directory.CreateDirectory(folder);
            foreach (var file in files)
                JsonText.WriteFile(file.Path, file.Text);
            return files.Select(f => f.Path).ToList();
        }

        public static bool IsSourceFolder(ConfigItem item, string folder) =>
            string.Equals(Normalize(Path.GetDirectoryName(Path.GetFullPath(item.Device.Path))!), Normalize(Path.GetFullPath(folder)),
                StringComparison.OrdinalIgnoreCase);

        private static string Normalize(string folder) =>
            folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
