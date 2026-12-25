using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using CfxSetup.Core;
using CfxSetup.ViewModels;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace CfxSetup.Automation
{
    /// <summary>
    /// 觀察使用者點了哪些元素。只讀取滑鼠位置與按鍵狀態，不攔截也不送出任何輸入。
    /// 選單在放開滑鼠時就會消失，所以滑鼠移動時先記住游標下的元素，按下時直接使用。
    /// </summary>
    public sealed class ClickRecorder : IClickRecorder
    {
        private static readonly ControlType[] Clickable =
        {
            ControlType.MenuItem, ControlType.Button, ControlType.TabItem, ControlType.ListItem, ControlType.TreeItem,
            ControlType.RadioButton, ControlType.Hyperlink, ControlType.SplitButton,
        };

        public IDisposable Start(Action<RecordedClick> clicked, Action<WindowInfo> opened) => new Session(clicked, opened);

        private sealed class Snapshot
        {
            public System.Drawing.Rectangle Bounds;
            public RecordedClick? Click;   // null 表示游標下沒有可以點的元素
        }

        private sealed class Session : IDisposable
        {
            private readonly Action<RecordedClick> _clicked;
            private readonly Action<WindowInfo> _opened;
            private HashSet<IntPtr> _known = new HashSet<IntPtr>();
            private HashSet<IntPtr> _arriving = new HashSet<IntPtr>();
            private readonly Thread _thread;
            private volatile bool _stopped;

            public Session(Action<RecordedClick> clicked, Action<WindowInfo> opened)
            {
                _clicked = clicked;
                _opened = opened;
                _known = new HashSet<IntPtr>(ProcessWindows.GetAll().Select(w => w.Handle));
                _thread = new Thread(Run) { IsBackground = true, Name = "ClickRecorder" };
                _thread.Start();
            }

            public void Dispose()
            {
                _stopped = true;
                _thread.Join(2000);
            }

            private void Run()
            {
                using var automation = new UIA3Automation();
                int self = Process.GetCurrentProcess().Id;
                Snapshot? latest = null;
                bool wasDown = IsDown(out _);
                var age = Stopwatch.StartNew();
                CursorPoint last = default;
                var windowAge = Stopwatch.StartNew();
                while (!_stopped)
                {
                    GetCursorPos(out var point);
                    var before = latest;
                    bool moved = point.X != last.X || point.Y != last.Y;
                    if (!wasDown && (moved || age.ElapsedMilliseconds > 300))
                    {
                        latest = Capture(automation, point, self);
                        last = point;
                        age.Restart();
                    }

                    bool down = IsDown(out bool pressedSince);
                    if ((down && !wasDown) || (pressedSince && !down))
                    {
                        // 讀取期間可能已經點下去，畫面改變了，所以優先使用點擊之前的結果
                        GetCursorPos(out point);
                        var hit = new[] { before, latest }.FirstOrDefault(s => s?.Click != null && s.Bounds.Contains(point.X, point.Y))
                            ?? Capture(automation, point, self);
                        if (hit?.Click != null && !_stopped)
                            _clicked(hit.Click);
                        latest = null;
                    }
                    wasDown = down;
                    if (windowAge.ElapsedMilliseconds > 200)
                    {
                        WatchWindows(automation, self);
                        windowAge.Restart();
                    }
                    Thread.Sleep(15);
                }
            }

            /// <summary>關掉再開的視窗可能使用相同的 handle，所以消失過就重新視為新視窗。</summary>
            private void WatchWindows(UIA3Automation automation, int self)
            {
                var all = ProcessWindows.GetAll().Where(w => w.ProcessId != self).ToList();
                foreach (var window in all.Where(w => _arriving.Contains(w.Handle)))
                {
                    try
                    {
                        using var process = Process.GetProcessById(window.ProcessId);
                        string id = automation.FromHandle(window.Handle).Properties.AutomationId.ValueOrDefault ?? "";
                        _opened(new WindowInfo(window.Handle, window.Title, id, process.ProcessName));
                    }
                    catch (Exception)
                    {
                        // 剛好關閉
                    }
                }
                // 第二次看到才回報，這時標題等內容才完整
                _arriving = new HashSet<IntPtr>(all.Select(w => w.Handle).Where(h => !_known.Contains(h)));
                _known = new HashSet<IntPtr>(all.Select(w => w.Handle));
            }

            private static Snapshot? Capture(UIA3Automation automation, CursorPoint point, int self)
            {
                try
                {
                    var element = automation.FromPoint(new System.Drawing.Point(point.X, point.Y));
                    if (element == null || element.Properties.ProcessId.ValueOrDefault == self)
                        return null;
                    var walker = automation.TreeWalkerFactory.GetControlViewWalker();
                    AutomationElement? target = null;
                    AutomationElement? window = null;
                    bool inTitleBar = false;
                    for (int depth = 0; element != null && depth < 40; depth++, element = walker.GetParent(element))
                    {
                        var type = element.Properties.ControlType.ValueOrDefault;
                        if (target == null && Clickable.Contains(type))
                            target = element;
                        inTitleBar |= type == ControlType.TitleBar;
                        if (type == ControlType.Window)
                        {
                            window = element;
                            break;
                        }
                    }
                    if (target == null)
                        return null;
                    string id = StableId(target.Properties.AutomationId.ValueOrDefault ?? "");
                    string name = target.Properties.Name.ValueOrDefault ?? "";
                    string parentId = "", position = "";
                    if (id.Length == 0 && name.Trim().Length == 0 && walker.GetParent(target) is { } parent)
                    {
                        parentId = StableId(parent.Properties.AutomationId.ValueOrDefault ?? "");
                        position = PositionOf(target, parent);
                    }
                    using var process = Process.GetProcessById(target.Properties.ProcessId.Value);
                    return new Snapshot
                    {
                        Bounds = target.Properties.BoundingRectangle.ValueOrDefault,
                        Click = new RecordedClick(process.ProcessName, window?.Properties.NativeWindowHandle.ValueOrDefault ?? IntPtr.Zero, new RecipeOpenStep
                        {
                            Window = window?.Properties.Name.ValueOrDefault ?? "",
                            Type = target.Properties.ControlType.Value.ToString(),
                            AutomationId = id, Name = name, Parent = parentId, Position = position,
                        }, inTitleBar),
                    };
                }
                catch (Exception)
                {
                    return null;   // 元素剛好消失；下一次移動滑鼠時會再讀取
                }
            }

            /// <summary>純數字的 ID 每次執行都不同。</summary>
            private static string StableId(string id) => id.All(char.IsDigit) ? "" : id;

            private static bool IsDown(out bool pressedSince)
            {
                short state = GetAsyncKeyState(1);
                pressedSince = (state & 1) != 0;
                return state < 0;
            }
        }

        /// <summary>在同一層同類元素中的位置，例如 1/5。</summary>
        internal static string PositionOf(AutomationElement element, AutomationElement parent)
        {
            var type = element.Properties.ControlType.ValueOrDefault;
            var siblings = parent.FindAllChildren().Where(c => c.Properties.ControlType.ValueOrDefault == type).ToList();
            int index = siblings.FindIndex(c => c.Equals(element));
            return index < 0 ? "" : FormattableString.Invariant($"{index + 1}/{siblings.Count}");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint
        {
            public int X, Y;
        }

        [DllImport("user32.dll")]
        private static extern bool GetCursorPos(out CursorPoint point);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int key);
    }
}
