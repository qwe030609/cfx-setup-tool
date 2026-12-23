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
        void SetValue(string automationId, string value);
        bool IsChecked(string automationId);
        bool IsEnabled(string automationId);
        void Click(string automationId);

        /// <summary>目標程式目前的所有視窗，用來發現執行途中跳出的對話框。Key 為視窗 handle，Value 為標題。</summary>
        IReadOnlyDictionary<IntPtr, string> GetWindows();
    }

    public interface IUiConnector
    {
        /// <summary>找不到視窗，或找到多個時，丟出 CfxFileException。</summary>
        IUiSession Connect(RecipeWindow window);
    }
}
