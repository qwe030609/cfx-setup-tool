using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using CfxSetup.Core;

namespace CfxSetup.ViewModels
{
    public sealed class SieVersion
    {
        public DateTime Time { get; }
        public SieConfig Config { get; }

        public SieVersion(DateTime time, SieConfig config)
        {
            Time = time;
            Config = config;
        }
    }

    /// <summary>目前使用的 SIE 清單，由各畫面共用。更新時先備份舊檔。</summary>
    public sealed class SieStore
    {
        private const string StampFormat = "yyyyMMdd-HHmmssfff";
        private readonly string _path;

        public SieConfig Current { get; private set; } = SieConfig.Empty;
        public event EventHandler? Changed;

        public string FilePath => _path;

        public SieStore(string path) => _path = path;

        /// <summary>檔案不存在時使用空清單。</summary>
        public void Load()
        {
            if (File.Exists(_path))
                Current = SieConfig.Load(_path, allowEmpty: true);
        }

        /// <summary>每次變更前自動留下的舊版本，最新的在前面。無法讀取的檔案不列出。</summary>
        public IReadOnlyList<SieVersion> GetVersions()
        {
            var versions = new List<SieVersion>();
            string folder = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            if (!Directory.Exists(folder))
                return versions;
            foreach (string file in Directory.GetFiles(folder, Path.GetFileNameWithoutExtension(_path) + ".*.bak.json"))
            {
                // 檔名格式：sie_config.yyyyMMdd-HHmmssfff.bak.json
                string stamp = Path.GetFileName(file).Split('.').Reverse().Skip(2).First();
                if (!DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                    continue;
                try
                {
                    versions.Add(new SieVersion(time, SieConfig.Load(file, allowEmpty: true)));
                }
                catch (Exception ex) when (ex is CfxFileException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 損毀的備份無法還原，列出來也沒有用
                }
            }
            return versions.OrderByDescending(v => v.Time).ToList();
        }

        private string BackupPath(DateTime time) =>
            Path.ChangeExtension(_path, time.ToString(StampFormat, CultureInfo.InvariantCulture) + ".bak.json");

        public void Update(SieConfig config)
        {
            if (File.Exists(_path))
            {
                // 時間相同時往後推，確保不會蓋掉另一個版本
                var time = DateTime.Now;
                while (File.Exists(BackupPath(time)))
                    time = time.AddMilliseconds(1);
                File.Copy(_path, BackupPath(time));
            }
            config.Save(_path);
            Current = config;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
