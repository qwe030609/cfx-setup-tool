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

        public bool IsLocked => Current.Release != null;

        /// <summary>所有發佈過或匯入過的發佈版，最新的在前面。內容被改過的不列出。</summary>
        public IReadOnlyList<SieConfig> GetReleases()
        {
            var releases = new List<SieConfig>();
            if (Directory.Exists(ReleaseFolder))
            {
                foreach (string file in Directory.GetFiles(ReleaseFolder, "*.json"))
                {
                    try
                    {
                        var config = SieConfig.Load(file);
                        if (config.Release != null)
                            releases.Add(config);
                    }
                    catch (Exception ex) when (ex is CfxFileException || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // 損毀的檔案無法使用，不影響其他版本
                    }
                }
            }
            return releases.OrderByDescending(r => r.Release!.Version).ThenByDescending(r => r.Release!.Time).ToList();
        }

        public int NextVersion =>
            GetReleases().Select(r => r.Release!.Version).Concat(new[] { Current.Release?.Version ?? 0, Current.BasedOn ?? 0 }).Max() + 1;

        /// <summary>將目前的草稿發佈為下一版並鎖定。</summary>
        public void Release(string by)
        {
            if (IsLocked)
                throw new CfxFileException(IssueCodes.SieLocked, Current.Release!.Name);
            var now = DateTime.Now;
            var time = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);
            Write(Current.AsRelease(new SieRelease(NextVersion, time, by)), backup: false);
        }

        /// <summary>解除鎖定，成為可修改的草稿。發佈版本身仍完整保留。</summary>
        public void Unlock() => Write(Current.Draft(), backup: false);

        /// <summary>變更清單。鎖定時只能換成另一個發佈版，不能直接修改。</summary>
        public void Update(SieConfig config)
        {
            if (IsLocked && config.Release == null)
                throw new CfxFileException(IssueCodes.SieLocked, Current.Release!.Name);
            // 發佈版另有永久保存的檔案，不佔用自動備份的名額
            Write(config, backup: !IsLocked);
        }

        private void Write(SieConfig config, bool backup)
        {
            if (config.Release != null)
            {
                // 檔名含檢查碼：兩人各自發佈了相同編號時，兩份都會保留
                Directory.CreateDirectory(ReleaseFolder);
                config.Save(Path.Combine(ReleaseFolder, $"sie_config.{config.Release.Name}.{config.Checksum().Substring(0, 8)}.json"));
            }
            if (backup && File.Exists(_path))
            {
                // 一定比現有的版本新，才不會互相覆蓋或弄錯順序（同一毫秒內連續變更，或電腦時間被調回）
                var time = DateTime.Now;
                var latest = ListBackups().Select(b => b.Key).DefaultIfEmpty().Max();
                if (time <= latest.AddMilliseconds(1))
                    time = latest.AddMilliseconds(1);
                File.Copy(_path, BackupPath(time));
            }
            config.Save(_path);
            DeleteOldBackups();   // 新內容確實存好之後才清理
            Current = config;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        private string ReleaseFolder => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path))!, "sie_releases");
    }
}
