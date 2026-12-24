using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace CfxSetup.Core
{
    /// <summary>
    /// 在機台程式的資料夾中，尋找含有 CFX 設定值的文字檔。畫面無法操作時，改設定檔是另一個選擇。
    /// 只讀取，而且只回報含有關鍵字的那幾行。
    /// </summary>
    public static class ConfigFileSearch
    {
        private const long MaxBytes = 5 * 1024 * 1024;
        private const int MaxLinesPerFile = 5;
        private const int MaxLineLength = 200;

        private static readonly string[] Extensions =
        {
            ".json", ".xml", ".ini", ".config", ".cfg", ".conf", ".txt", ".yaml", ".yml", ".csv", ".dat", ".settings", ".toml",
        };

        public static IReadOnlyList<string> Find(string folder, IReadOnlyList<string> keywords, TimeSpan timeout)
        {
            var result = new List<string>();
            var watch = Stopwatch.StartNew();
            foreach (string file in Files(folder))
            {
                if (watch.Elapsed > timeout)
                {
                    result.Add("(search stopped: time limit)");
                    break;
                }
                try
                {
                    if (!Extensions.Contains(Path.GetExtension(file).ToLowerInvariant()) || new FileInfo(file).Length > MaxBytes)
                        continue;
                    var lines = ReadLines(file).Select((text, i) => new { text, number = i + 1 })
                        .Where(l => keywords.Any(k => l.text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                        .Take(MaxLinesPerFile).ToList();
                    if (lines.Count == 0)
                        continue;
                    result.Add(file);
                    result.AddRange(lines.Select(l => $"  {l.number}: {Shorten(l.text, keywords)}"));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // 使用中或沒有權限的檔案略過
                }
            }
            return result;
        }

        private static IEnumerable<string> ReadLines(string file)
        {
            // 機台程式可能正開著這個檔案，要允許共用才讀得到
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
                yield return line;
        }

        /// <summary>整份檔案寫成一行時，只取關鍵字附近的內容。</summary>
        private static string Shorten(string line, IReadOnlyList<string> keywords)
        {
            string text = line.Trim();
            if (text.Length <= MaxLineLength)
                return text;
            int at = keywords.Select(k => text.IndexOf(k, StringComparison.OrdinalIgnoreCase)).Where(i => i >= 0).Min();
            int start = Math.Max(0, Math.Min(at - MaxLineLength / 2, text.Length - MaxLineLength));
            return "..." + text.Substring(start, MaxLineLength) + "...";
        }

        private static IEnumerable<string> Files(string root)
        {
            var folders = new Stack<string>();
            folders.Push(root);
            while (folders.Count > 0)
            {
                string folder = folders.Pop();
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
