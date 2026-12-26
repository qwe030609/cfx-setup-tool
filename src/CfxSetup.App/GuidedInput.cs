using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using CfxSetup.ViewModels;

namespace CfxSetup.App
{
    /// <summary>以剪貼簿與 Ctrl+A、C、V 讀寫使用者點選的輸入框，適用於讀不到畫面元素的程式。</summary>
    internal sealed class GuidedInput : IGuidedInput
    {
        private const ushort Control = 0x11;
        private readonly Func<IntPtr> _owner;

        /// <param name="owner">寫入剪貼簿時使用的視窗；會從背景執行緒呼叫。</param>
        public GuidedInput(Func<IntPtr> owner) => _owner = owner;

        public void WaitClick(string process, CancellationToken cancel)
        {
            bool wasDown = IsDown();
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                bool down = IsDown();
                if (wasDown && !down && GetCursorPos(out var point) && IsProcess(WindowFromPoint(point), process))
                {
                    Thread.Sleep(250);   // 等輸入框取得焦點
                    return;
                }
                wasDown = down;
                Thread.Sleep(15);
            }
        }

        public string? Read(string process)
        {
            // 先清空，才能分辨「複製到相同內容」與「沒有複製到」
            if (!SetClipboard(""))
                return null;
            uint before = GetClipboardSequenceNumber();
            if (!Press(process, 'A') || !Press(process, 'C'))
                return null;
            for (int waited = 0; waited < 800; waited += 50)
            {
                Thread.Sleep(50);
                if (GetClipboardSequenceNumber() != before)
                {
                    Thread.Sleep(50);
                    return ClipboardText.Get();
                }
            }
            return null;
        }

        public void Write(string process, string value)
        {
            if (!SetClipboard(value))
                return;   // 剪貼簿被佔用；呼叫端讀回時會發現沒有改變
            if (Press(process, 'A') && Press(process, 'V'))
                Thread.Sleep(250);
        }

        private bool SetClipboard(string text)
        {
            try
            {
                return ClipboardText.Set(text, _owner()) == null;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        /// <summary>每次按鍵前都確認目標程式仍在最前面，避免送到其他程式。</summary>
        private static bool Press(string process, char key)
        {
            if (!IsProcess(GetForegroundWindow(), process))
                return false;
            var inputs = new[] { Key(Control, false), Key(key, false), Key(key, true), Key(Control, true) };
            bool sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input))) == inputs.Length;
            Thread.Sleep(80);
            return sent;
        }

        private static Input Key(ushort key, bool up) =>
            new Input { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { Key = key, Flags = up ? 2u : 0u } } };

        private static bool IsDown() => GetAsyncKeyState(1) < 0;

        private static bool IsProcess(IntPtr window, string name)
        {
            if (window == IntPtr.Zero)
                return false;
            GetWindowThreadProcessId(window, out int id);
            try
            {
                using var process = Process.GetProcessById(id);
                return string.Equals(process.ProcessName, name, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return false;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public InputData Data;
        }

        /// <summary>大小必須與 Windows 的定義相同，所以要包含較大的滑鼠結構，雖然這裡不使用滑鼠。</summary>
        [StructLayout(LayoutKind.Explicit)]
        private struct InputData
        {
            [FieldOffset(0)] public MouseInput Mouse;
            [FieldOffset(0)] public KeyboardInput Keyboard;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort Key, Scan;
            public uint Flags, Time;
            public IntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScreenPoint
        {
            public int X, Y;
        }

        [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(ScreenPoint point);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int processId);
    }
}
