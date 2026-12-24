using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CfxSetup.Core
{
    /// <summary>記錄一段時間內被寫入的檔案，用來找出機台程式按下 Save 時實際寫到哪裡。只觀察，不修改。</summary>
    public sealed class FileChangeTracker : IDisposable
    {
        // 系統與瀏覽器隨時都在寫檔，與機台設定無關
        private static readonly string[] Noise =
        {
            @"\windows\", @"\$recycle.bin\", @"\system volume information\", @"\google\chrome\", @"\microsoft\edge\", @"\mozilla\",
            @"\microsoft\windows\", @"\packages\", @"\programdata\microsoft\", @"\prefetch\",
        };

        private readonly List<FileSystemWatcher> _watchers = new List<FileSystemWatcher>();
        private readonly ConcurrentDictionary<string, DateTime> _changed = new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private volatile bool _overflow;

        public FileChangeTracker(IEnumerable<string> folders)
        {
            foreach (string folder in folders)
            {
                try
                {
                    var watcher = new FileSystemWatcher(folder)
                    {
                        IncludeSubdirectories = true, InternalBufferSize = 65536,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    };
                    watcher.Changed += (_, e) => Record(e.FullPath);
                    watcher.Created += (_, e) => Record(e.FullPath);
                    watcher.Renamed += (_, e) => Record(e.FullPath);
                    watcher.Error += (_, _) => _overflow = true;
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 無法監看的磁碟（例如光碟機）略過
                }
            }
        }

        private void Record(string path)
        {
            string normalized = path.Replace('/', '\\');
            if (!Noise.Any(n => normalized.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
                _changed[path] = DateTime.Now;
        }

        /// <summary>含有 CFX 設定值的檔案排在最前面並標示 ★。</summary>
        public string Report(IReadOnlyList<string> keywords)
        {
            var files = _changed.Where(c => File.Exists(c.Key))
                .Select(c => new { Path = c.Key, Time = c.Value, Hits = ConfigFileSearch.Hits(c.Key, keywords) })
                .OrderByDescending(f => f.Hits.Count > 0).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList();
            var text = new StringBuilder();
            text.AppendLine($"{files.Count} file(s) changed");
            foreach (var file in files.Take(200))
            {
                text.AppendLine($"{(file.Hits.Count > 0 ? "★ " : "  ")}{file.Time:HH:mm:ss}  {file.Path}");
                foreach (string hit in file.Hits)
                    text.AppendLine("      " + hit);
            }
            if (_overflow)
                text.AppendLine("(some changes were missed because too many files changed)");
            return text.ToString();
        }

        public void Dispose()
        {
            foreach (var watcher in _watchers)
                watcher.Dispose();
        }
    }
}
