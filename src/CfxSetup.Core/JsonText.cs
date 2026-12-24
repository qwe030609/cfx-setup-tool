using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Core
{
    internal static class JsonText
    {
        /// <summary>讀成 JObject，並關閉會改變原值的自動轉換（日期、浮點數）。</summary>
        public static JObject ParseObject(string text, string fileName)
        {
            try
            {
                using var reader = new JsonTextReader(new StringReader(text))
                {
                    DateParseHandling = DateParseHandling.None,
                    FloatParseHandling = FloatParseHandling.Decimal,
                };
                var result = JObject.Load(reader, new JsonLoadSettings
                {
                    DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error,
                });
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.Comment)
                        throw new JsonReaderException("Unexpected content after JSON.");
                }
                return result;
            }
            catch (JsonException)
            {
                throw new CfxFileException(IssueCodes.InvalidJson, fileName);
            }
        }

        /// <summary>先寫暫存檔再取代，避免中途失敗留下不完整的檔案。</summary>
        public static void WriteFile(string path, string text) =>
            WriteFile(path, text, (temp, target) => File.Replace(temp, target, destinationBackupFileName: null, ignoreMetadataErrors: true));

        internal static void WriteFile(string path, string text, Action<string, string> replace)
        {
            string temp = path + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (!File.Exists(path))
            {
                File.Move(temp, path);
                return;
            }
            try
            {
                replace(temp, path);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 共用資料夾常因權限不足而不能「取代」檔案，但仍可覆寫內容。
                // 覆寫也失敗時會丟出例外，完整的新內容仍留在暫存檔
                File.Copy(temp, path, overwrite: true);
                File.Delete(temp);
            }
        }
    }
}
