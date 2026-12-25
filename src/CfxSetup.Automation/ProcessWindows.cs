using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace CfxSetup.Automation
{
    /// <summary>
    /// 列出目前可見的視窗，包含附屬在其他視窗底下的對話框。直接詢問 Windows，比 UI Automation 的桌面清單穩定，
    /// 也能取得類別名稱來排除提示文字、陰影、輸入法等不是對話框的視窗。
    /// </summary>
    internal static class ProcessWindows
    {
        private static readonly string[] IgnoredClasses =
        {
            "tooltips_class32", "SysShadow", "IME", "MSCTFIME UI", "CicMarshalWndClass", "GDI+ Hook Window Class",
        };

        internal sealed class Item
        {
            public IntPtr Handle;
            public int ProcessId;
            public string Title = "";
            public string Description = "";
        }

        public static IReadOnlyDictionary<IntPtr, string> Get(int processId) =>
            GetAll().Where(w => w.ProcessId == processId).ToDictionary(w => w.Handle, w => w.Description);

        public static IReadOnlyList<Item> GetAll()
        {
            var windows = new List<Item>();
            EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out int owner);
                if (IsWindowVisible(handle) && GetWindowRect(handle, out var r)
                    && r.Right - r.Left > 1 && r.Bottom - r.Top > 1)
                {
                    string className = ClassName(handle);
                    if (!IsIgnored(className))
                    {
                        string title = Title(handle);
                        windows.Add(new Item
                        {
                            Handle = handle, ProcessId = owner, Title = title, Description = Describe(title, className, r),
                        });
                    }
                }
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        /// <summary>視窗所屬程式的完整路徑；沒有權限時為 null。</summary>
        public static string? ExePath(IntPtr window)
        {
            GetWindowThreadProcessId(window, out int id);
            return ExePathOf(id);
        }

        public static string? ExePathOf(int id)
        {
            const uint QueryLimitedInformation = 0x1000;
            IntPtr process = OpenProcess(QueryLimitedInformation, false, id);
            if (process == IntPtr.Zero)
                return null;
            try
            {
                var path = new StringBuilder(1024);
                int length = path.Capacity;
                return QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
            }
            finally
            {
                CloseHandle(process);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);

        /// <summary>將視窗帶到最前面；最小化時先還原。</summary>
        public static void BringToFront(IntPtr window)
        {
            const int Restore = 9;
            if (window == IntPtr.Zero)
                return;
            if (IsIconic(window))
                ShowWindow(window, Restore);
            SetForegroundWindow(window);
        }

        /// <summary>縮小時元素沒有位置，無法用標題尋找欄位，所以操作前要先還原。</summary>
        public static bool RestoreIfMinimized(IntPtr window)
        {
            const int Restore = 9;
            if (window == IntPtr.Zero || !IsIconic(window))
                return false;
            ShowWindow(window, Restore);
            return true;
        }

        public static void Minimize(IntPtr window)
        {
            const int MinimizeCommand = 6;
            if (window != IntPtr.Zero)
                ShowWindow(window, MinimizeCommand);
        }

        public static bool HasOwner(IntPtr window) => GetWindow(window, 4) != IntPtr.Zero;

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint relation);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        /// <summary>將點擊訊息直接送給指定的控制項，不移動滑鼠，也不會落在其他元素上。</summary>
        public static void PostClick(IntPtr handle)
        {
            const uint LeftDown = 0x0201, LeftUp = 0x0202;
            var position = new IntPtr((5 << 16) | 5);
            PostMessage(handle, LeftDown, new IntPtr(1), position);
            PostMessage(handle, LeftUp, IntPtr.Zero, position);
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

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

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
