using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace CfxSetup.App
{
    /// <summary>
    /// 直接用 Windows API 寫入剪貼簿。WPF 內建的方法會開啟剪貼簿兩次，
    /// 中間常被遠端桌面或剪貼簿工具搶走而失敗（CLIPBRD_E_CANT_OPEN）。
    /// </summary>
    internal static class ClipboardText
    {
        private const uint UnicodeText = 13;
        private const uint Moveable = 0x0002;

        /// <param name="owner">必須是有效的視窗，否則 Windows 可能拒絕寫入。</param>
        /// <summary>成功回傳 null；一直被佔用時回傳佔用的程式名稱，查不到則為空字串。</summary>
        public static string? Set(string text, IntPtr owner)
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (OpenClipboard(owner))
                {
                    try
                    {
                        Write(text);
                        return null;
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }
                Thread.Sleep(50);
            }
            return OwnerName();
        }

        /// <summary>剪貼簿中的文字；沒有文字或一直被佔用時為 null。</summary>
        public static string? Get()
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    try
                    {
                        IntPtr memory = GetClipboardData(UnicodeText);
                        IntPtr source = memory == IntPtr.Zero ? IntPtr.Zero : GlobalLock(memory);
                        if (source == IntPtr.Zero)
                            return null;
                        try
                        {
                            return Marshal.PtrToStringUni(source);
                        }
                        finally
                        {
                            GlobalUnlock(memory);
                        }
                    }
                    finally
                    {
                        CloseClipboard();
                    }
                }
                Thread.Sleep(50);
            }
            return null;
        }

        private static void Write(string text)
        {
            var bytes = new UIntPtr((uint)((text.Length + 1) * 2));
            IntPtr memory = GlobalAlloc(Moveable, bytes);
            if (memory == IntPtr.Zero)
                throw new Win32Exception();
            IntPtr target = GlobalLock(memory);
            Marshal.Copy((text + "\0").ToCharArray(), 0, target, text.Length + 1);
            GlobalUnlock(memory);

            // 成功後記憶體由 Windows 接管，只有失敗時才需要自己釋放
            if (!EmptyClipboard() || SetClipboardData(UnicodeText, memory) == IntPtr.Zero)
            {
                var error = new Win32Exception();
                GlobalFree(memory);
                throw error;
            }
        }

        private static string OwnerName()
        {
            try
            {
                GetWindowThreadProcessId(GetOpenClipboardWindow(), out int id);
                if (id == 0)
                    return "";
                using var process = Process.GetProcessById(id);
                return process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return "";
            }
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] private static extern IntPtr GetOpenClipboardWindow();
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int processId);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    }
}
