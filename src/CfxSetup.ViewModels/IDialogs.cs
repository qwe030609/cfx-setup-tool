using System;
using System.Collections.Generic;

namespace CfxSetup.ViewModels
{
    /// <summary>
    /// 需要跳出視窗的操作。ViewModel 只依賴這個介面，由 WPF 提供實作；測試時則換成假的實作。
    /// 使用者取消時回傳 null 或空清單。
    /// </summary>
    public interface IDialogs
    {
        IReadOnlyList<string> OpenJsonFiles();
        string? OpenJsonFile();
        string? SaveJsonFile(string suggestedName);
        string? SaveTextFile(string suggestedName);
        string? PickFolder(string current);
        /// <summary>輸入內容不會顯示在畫面上。取消時回傳 null。</summary>
        string? AskPassword(string message);
        void Copy(string text);
        /// <summary>顯示引導視窗；Dispose 關閉。</summary>
        IDisposable ShowGuide(GuideViewModel guide);
        bool Confirm(string message);
        void ShowError(string message);
        void ShowInfo(string message);
    }
}
