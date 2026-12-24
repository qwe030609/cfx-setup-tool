using System;
using System.IO;
using System.Windows;

namespace CfxSetup.App
{
    /// <summary>
    /// 程式因未處理的錯誤而結束時，留下檔案並顯示訊息，不要無聲消失。
    /// 錯誤可能就是 DLL 或語言檔載入失敗，所以這裡不可使用其他專案的類別，訊息也直接寫死。
    /// </summary>
    internal static class CrashReport
    {
        private const string FileName = "startup_error.txt";

        public static void Register() =>
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Show(e.ExceptionObject);

        private static void Show(object error)
        {
            string text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {typeof(CrashReport).Assembly.GetName().Version}  .NET {Environment.Version}  {Environment.OSVersion}"
                + Environment.NewLine + error;
            string? saved = TrySave(AppDomain.CurrentDomain.BaseDirectory, text) ?? TrySave(Path.GetTempPath(), text);
            string reason = (error as Exception)?.GetBaseException().Message ?? "";
            MessageBox.Show("程式發生錯誤，無法繼續。請把這個畫面和記錄檔傳給 T1B。\n"
                + "The program has to close because of an error. Send this message and the file to T1B.\n\n"
                + reason + "\n\n" + (saved ?? text), "CfxSetup", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        private static string? TrySave(string folder, string text)
        {
            try
            {
                string path = Path.Combine(folder, FileName);
                File.WriteAllText(path, text);
                return path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;   // 資料夾不可寫入時改用暫存資料夾
            }
        }
    }
}
