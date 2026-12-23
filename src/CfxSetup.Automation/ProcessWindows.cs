using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace CfxSetup.Automation
{
    /// <summary>
    /// 列出某個程序目前可見的視窗。直接詢問 Windows，比 UI Automation 的桌面清單穩定，
    /// 也能取得類別名稱來排除提示文字、陰影、輸入法等不是對話框的視窗。
    /// </summary>
    internal static class ProcessWindows
    {
        private static readonly string[] IgnoredClasses =
        {
            "tooltips_class32", "SysShadow", "IME", "MSCTFIME UI", "CicMarshalWndClass", "GDI+ Hook Window Class",
        };

        public static IReadOnlyDictionary<IntPtr, string> Get(int processId)
        {
            var windows = new Dictionary<IntPtr, string>();
            EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out int owner);
                if (owner == processId && IsWindowVisible(handle) && GetWindowRect(handle, out var r)
                    && r.Right - r.Left > 1 && r.Bottom - r.Top > 1)
                {
                    string className = ClassName(handle);
                    if (!IsIgnored(className))
                        windows[handle] = Describe(Title(handle), className, r);
                }
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        // WinForms 會包裝類別名稱，例如 WindowsForms10.tooltips_class32.app.0.xxx，所以用包含判斷
        private static bool IsIgnored(string className) =>
            Array.Exists(IgnoredClasses, c => className == c || className.StartsWith("WindowsForms10." + c, StringComparison.Ordinal));

        /// <summary>沒有標題時附上類別與大小，才能從記錄判斷它是什麼。</summary>
        private static string Describe(string title, string className, Rect r) =>
            title.Trim().Length > 0 ? title : $"[{className}, {r.Right - r.Left}x{r.Bottom - r.Top}]";

        private static string Title(IntPtr handle)
        {
            var text = new StringBuilder(256);
            GetWindowText(handle, text, text.Capacity);
            return text.ToString();
        }

        private static string ClassName(IntPtr handle)
        {
            var text = new StringBuilder(256);
            GetClassName(handle, text, text.Capacity);
            return text.ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            public int Left, Top, Right, Bottom;
        }

        private delegate bool EnumProc(IntPtr handle, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr handle, out int processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr handle, out Rect rect);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr handle, StringBuilder text, int maxCount);
    }
}
