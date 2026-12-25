using System;
using System.Collections.Generic;

namespace CfxSetup.Core
{
    /// <summary>
    /// 已連上的機台視窗。所有操作都以 AutomationId 指定，而且必須剛好找到一個元素，
    /// 否則丟出 CfxFileException。刻意不提供座標點擊與鍵盤輸入。
    /// </summary>
    public interface IUiSession : IDisposable
    {
        string GetValue(string automationId);

        /// <summary>開啟欄位的密碼鍵盤並輸入密碼；完成後鍵盤必須已關閉，否則丟出 CfxFileException。</summary>
        void Unlock(string automationId, RecipeUnlock unlock);
        void SetValue(string automationId, string value);
        bool IsChecked(string automationId);
        void SetChecked(string automationId, bool value);
        bool IsEnabled(string automationId);
        void Click(string automationId);

        /// <summary>目標程式目前的所有視窗，用來發現執行途中跳出的對話框。Key 為視窗 handle，Value 為標題。</summary>
        IReadOnlyDictionary<IntPtr, string> GetWindows();

        /// <summary>讀取跳出的視窗；已經關閉時為 null。</summary>
        UiDialog? ReadDialog(IntPtr window);

        /// <summary>按下提示視窗中的按鈕。</summary>
        void PressDialog(IntPtr window, string button);

        /// <summary>設定成功後收起視窗，見 WindowTidy。做不到時丟出 CfxFileException。</summary>
        TidyResult Tidy(RecipeWindow window);
    }

    public interface IUiConnector
    {
        /// <summary>視窗沒開時依 window.Open 開啟。找不到視窗，或找到多個時，丟出 CfxFileException。</summary>
        IUiSession Connect(RecipeWindow window);
    }
}
