using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace CfxSetup.Core
{
    /// <summary>
    /// 尋找存放 CFX 設定的檔案，包含資料庫等非文字檔。畫面無法操作時，改設定檔是另一個選擇。
    /// 只讀取，而且只回報關鍵字附近的一小段內容。
    /// </summary>
    public static class ConfigFileSearch
    {
        private const long MaxBytes = 20 * 1024 * 1024;
        private const int MaxFiles = 40;
        private const int MaxHitsPerFile = 3;
        private const int Context = 60;

        /// <summary>設定值中固定或有明確格式的部分。</summary>
        public static readonly string[] CfxKeywords = { "inline-control", "eqpevent", "amqp://" };

        private static readonly string[] SkippedExtensions =
        {
            ".exe", ".dll", ".pdb", ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico", ".mp4", ".avi", ".zip", ".7z", ".rar", ".msi", ".cab", ".ttf",
        };

        /// <summary>依序搜尋多個資料夾，時間共用。重複的資料夾只搜尋一次。</summary>
        public static IReadOnlyList<string> Find(IEnumerable<string> folders, IReadOnlyList<string> keywords, TimeSpan timeout)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var watch = Stopwatch.StartNew();
            int files = 0;
            foreach (string file in folders.SelectMany(f => Files(f, seen)))
            {
                if (watch.Elapsed > timeout || files >= MaxFiles)
                {
                    result.Add(files >= MaxFiles ? "(search stopped: too many files)" : "(search stopped: time limit)");
                    break;
                }
                var hits = Hits(file, keywords);
                if (hits.Count == 0)
                    continue;
                files++;
                result.Add(file);
                result.AddRange(hits.Select(h => "  " + h));
            }
            return result;
        }

        /// <summary>檔案中關鍵字附近的內容；讀不到或沒有時為空清單。</summary>
        public static IReadOnlyList<string> Hits(string file, IReadOnlyList<string> keywords)
        {
            try
            {
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > MaxBytes || SkippedExtensions.Contains(info.Extension.ToLowerInvariant()))
                    return Array.Empty<string>();

                byte[] bytes;
                // 機台程式可能正開著這個檔案，要允許共用才讀得到
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    bytes = memory.ToArray();
                }
                // 一個位元組對應一個字元，文字檔與二進位檔都能搜尋；去掉 \0 後，UTF-16 的英數字也找得到
                string text = Encoding.GetEncoding(28591).GetString(bytes).Replace("\0", "");
                var hits = new List<string>();
                foreach (string keyword in keywords)
                {
                    int at = text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
                    if (at >= 0 && hits.Count < MaxHitsPerFile)
                        hits.Add(Around(text, at, keyword.Length));
                }
                return hits.Distinct().ToList();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        private static string Around(string text, int at, int length)
        {
            int start = Math.Max(0, at - Context), end = Math.Min(text.Length, at + length + Context);
            // 只取同一行，避免帶出不相關的內容
            int before = text.LastIndexOf('\n', at), after = text.IndexOf('\n', at);
            start = Math.Max(start, before + 1);
            if (after >= 0)
                end = Math.Min(end, after);
            return new string(text.Substring(start, end - start).Select(c => c >= ' ' && c <= '~' ? c : '.').ToArray()).Trim('.', ' ');
        }

        private static IEnumerable<string> Files(string root, HashSet<string> seen)
        {
            var folders = new Stack<string>();
            folders.Push(root);
            while (folders.Count > 0)
            {
                string folder = folders.Pop();
                if (!seen.Add(folder.TrimEnd('\\', '/')))
                    continue;
                string[] files, children;
                try
                {
                    files = Directory.GetFiles(folder);
                    children = Directory.GetDirectories(folder);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (string file in files)
                    yield return file;
                foreach (string child in children)
                    folders.Push(child);
            }
        }
    }
}
