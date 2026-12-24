using System;
using System.Collections.Generic;
using System.IO;

namespace CfxSetup.ViewModels
{
    /// <summary>
    /// 決定設定與記錄存放的位置。recipe、設定檔、SIE 清單與密碼一律在工具資料夾，由所有電腦共用；
    /// 從共用資料夾執行時，每台電腦各自的東西要分開，而且共用資料夾可能是唯讀的。
    /// </summary>
    public sealed class StorageFolders
    {
        public string SettingsPath { get; }

        /// <summary>依序嘗試，寫入第一個可用的資料夾。</summary>
        public IReadOnlyList<string> LogFolders { get; }

        /// <param name="localData">這台電腦上可寫入的資料夾，例如 LocalApplicationData。</param>
        public StorageFolders(string toolFolder, bool isShared, string computer, string localData)
        {
            string local = Path.Combine(localData, "CfxSetup");
            string logs = Path.Combine(toolFolder, "logs");
            SettingsPath = Path.Combine(isShared ? local : toolFolder, "settings.json");
            LogFolders = new[] { isShared ? Path.Combine(logs, computer) : logs, Path.Combine(local, "logs") };
        }

        /// <summary>網路路徑，或對應到網路的磁碟機。</summary>
        public static bool IsNetwork(string folder)
        {
            if (folder.StartsWith(@"\\", StringComparison.Ordinal))
                return true;
            try
            {
                return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).DriveType == DriveType.Network;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }
    }
}
