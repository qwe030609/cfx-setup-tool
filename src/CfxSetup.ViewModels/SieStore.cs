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
        public const int MaxVersions = 3;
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

        /// <summary>每次變更前自動留下的舊版本，最新的在前面，最多 MaxVersions 個。無法讀取的檔案不列出。</summary>
        public IReadOnlyList<SieVersion> GetVersions()
        {
            var versions = new List<SieVersion>();
            foreach (var backup in ListBackups().Take(MaxVersions))
            {
                try
                {
                    versions.Add(new SieVersion(backup.Key, SieConfig.Load(backup.Value, allowEmpty: true)));
                }
                catch (Exception ex) when (ex is CfxFileException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 損毀的備份無法還原，列出來也沒有用
                }
            }
            return versions;
        }

        /// <summary>備份的時間與路徑，最新的在前面。檔名格式：sie_config.yyyyMMdd-HHmmssfff.bak.json</summary>
        private IEnumerable<KeyValuePair<DateTime, string>> ListBackups()
        {
            var backups = new List<KeyValuePair<DateTime, string>>();
            string folder = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            if (!Directory.Exists(folder))
                return backups;
            foreach (string file in Directory.GetFiles(folder, Path.GetFileNameWithoutExtension(_path) + ".*.bak.json"))
            {
                string stamp = Path.GetFileName(file).Split('.').Reverse().Skip(2).First();
                if (DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                    backups.Add(new KeyValuePair<DateTime, string>(time, file));
            }
            return backups.OrderByDescending(b => b.Key);
        }

        private void DeleteOldBackups()
        {
            foreach (var backup in ListBackups().Skip(MaxVersions).ToList())
            {
                try
                {
                    File.Delete(backup.Value);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 清理失敗不影響這次變更，下次會再試
                }
            }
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
            DeleteOldBackups();   // 新內容確實存好之後才清理
            Current = config;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
