using System;
using System.IO;
using Newtonsoft.Json;

namespace CfxSetup.ViewModels
{
    /// <summary>使用者偏好。遺失或損毀都不影響使用，直接採用預設值。</summary>
    public sealed class AppSettings
    {
        public string Language { get; set; } = "zh-TW";
        public string OutputFolder { get; set; } = "";

        public static AppSettings Load(string path)
        {
            try
            {
                return File.Exists(path)
                    ? JsonConvert.DeserializeObject<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()
                    : new AppSettings();
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return new AppSettings();
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }
    }
}
