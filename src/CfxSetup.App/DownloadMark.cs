using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace CfxSetup.App
{
    /// <summary>
    /// 清除本工具檔案的「來自網路」標記（NTFS 的 Zone.Identifier 資料流）。
    /// 標記會跟著檔案一起複製；有些機台電腦的檔案總管會因此擋住雙擊，而且不顯示任何訊息。
    /// 被擋住時程式根本不會啟動，所以只能在能開啟的電腦上先清除，再複製到其他地方。
    /// </summary>
    internal static class DownloadMark
    {
        // 逐一列出自己的檔案。資料夾可能是「下載」，不可以連別人的檔案一起解除
        private static readonly string[] OwnFiles =
        {
            "CfxSetup.exe", "CfxSetup.exe.config", "CfxSetup.Core.dll", "CfxSetup.ViewModels.dll", "CfxSetup.Automation.dll",
            "FlaUI.Core.dll", "FlaUI.UIA3.dll", "Interop.UIAutomationClient.dll", "Newtonsoft.Json.dll", "Check_CfxSetup.bat",
        };

        /// <summary>沒有標記、不是 NTFS，或資料夾唯讀時都會失敗，但不影響使用，所以不處理結果。</summary>
        public static void RemoveFromOwnFiles(string folder)
        {
            foreach (string path in OwnFiles.Select(name => Path.Combine(folder, name)))
                DeleteFile(path + ":Zone.Identifier");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool DeleteFile(string path);
    }
}
