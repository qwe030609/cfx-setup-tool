using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using CfxSetup.Core;

namespace CfxSetup.Automation
{
    public sealed class WindowsProgramHost : IProgramHost
    {
        public IReadOnlyList<RunningProgram> Find(string processName)
        {
            var found = new List<RunningProgram>();
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    // 已結束但尚未釋放的程式不算
                    if (!HasExited(process))
                        found.Add(new RunningProgram(process.Id, ProcessWindows.ExePathOf(process.Id)));
                }
            }
            return found;
        }

        private static bool HasExited(Process process)
        {
            try
            {
                return process.HasExited;
            }
            catch (Win32Exception)
            {
                return false;   // 沒有權限查詢，代表它還在執行
            }
        }

        public bool RequestClose(int id) => Use(id, p => p.CloseMainWindow());

        public void Kill(int id) => Use(id, p =>
        {
            p.Kill();
            return true;
        });

        private static bool Use(int id, Func<Process, bool> action)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                return action(process);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return true;   // 程式剛好結束，已達到目的
            }
            catch (Win32Exception)
            {
                return false;   // 沒有權限或正在結束；由呼叫端確認程式是否還在執行
            }
        }

        public void Start(string exePath)
        {
            try
            {
                // 程式可能以相對路徑讀取自己的設定檔，所以工作目錄必須是它所在的資料夾
                Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exePath) })?.Dispose();
            }
            catch (Exception ex) when (ex is Win32Exception || ex is FileNotFoundException)
            {
                throw new CfxFileException(IssueCodes.NotStarted, exePath + " (" + ex.Message + ")");
            }
        }

        public IReadOnlyCollection<string> LocalAddresses() =>
            NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()).ToList();

        public string? PortOwner(int port)
        {
            int? id = ListenerId(port);
            if (id == null)
                return null;
            try
            {
                using var process = Process.GetProcessById(id.Value);
                return process.ProcessName + " (PID " + id + ")";
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return "PID " + id;
            }
        }

        /// <summary>.NET 只能列出監聽中的埠，查不到是哪個程式，所以直接詢問 Windows。</summary>
        private static int? ListenerId(int port)
        {
            const int IPv4 = 2, OwnerPidListener = 3, InsufficientBuffer = 122;
            int size = 0;
            int error = GetExtendedTcpTable(IntPtr.Zero, ref size, false, IPv4, OwnerPidListener, 0);
            while (error == InsufficientBuffer)
            {
                IntPtr table = Marshal.AllocHGlobal(size);
                try
                {
                    error = GetExtendedTcpTable(table, ref size, false, IPv4, OwnerPidListener, 0);
                    if (error != 0)
                        continue;   // 查詢期間連線增加，依新的大小重試
                    int count = Marshal.ReadInt32(table);
                    int rowSize = Marshal.SizeOf(typeof(TcpRow));
                    for (int i = 0; i < count; i++)
                    {
                        var row = (TcpRow)Marshal.PtrToStructure(IntPtr.Add(table, 4 + i * rowSize), typeof(TcpRow));
                        // 埠號以網路位元組順序存放在低 16 位元
                        if ((((row.LocalPort & 0xFF) << 8) | ((row.LocalPort >> 8) & 0xFF)) == port)
                            return (int)row.OwnerId;
                    }
                    return null;
                }
                finally
                {
                    Marshal.FreeHGlobal(table);
                }
            }
            throw new CfxFileException(IssueCodes.UiError, "GetExtendedTcpTable " + error);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TcpRow
        {
            public uint State;
            public uint LocalAddress;
            public uint LocalPort;
            public uint RemoteAddress;
            public uint RemotePort;
            public uint OwnerId;
        }

        [DllImport("iphlpapi.dll")]
        private static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, int reserved);
    }
}
