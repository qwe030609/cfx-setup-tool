using System;
using System.Collections.Generic;
using System.Linq;

namespace CfxSetup.Core
{
    public sealed class RunningProgram
    {
        public int Id { get; }

        /// <summary>完整路徑；沒有權限讀取時為 null。</summary>
        public string? ExePath { get; }

        public RunningProgram(int id, string? exePath)
        {
            Id = id;
            ExePath = exePath;
        }
    }

    /// <summary>作業系統的程式與網路狀態。與畫面操作分開，測試時可以換成假的。</summary>
    public interface IProgramHost
    {
        IReadOnlyList<RunningProgram> Find(string processName);

        /// <summary>要求視窗正常關閉；沒有可關閉的視窗時回傳 false。</summary>
        bool RequestClose(int id);
        void Kill(int id);
        void Start(string exePath);

        /// <summary>這台電腦目前可用的 IPv4 位址。網路線沒接時，該網卡的位址不會出現。</summary>
        IReadOnlyCollection<string> LocalAddresses();

        /// <summary>正在監聽這個埠的程式，格式為「名稱 (PID 編號)」；沒有時為 null。</summary>
        string? PortOwner(int port);
    }

    /// <summary>
    /// 重新啟動機台的 CFX 程式：關閉 → 等埠釋放 → 用原本的路徑開啟 → 確認開始監聽。
    /// 只關閉 recipe 指定的程式；其他程式佔用埠時只回報，不關閉。
    /// </summary>
    public sealed class ProgramRestarter
    {
        private const int PollMs = 200;
        private const int CloseTimeoutMs = 5000;
        private const int PortTimeoutMs = 10000;
        private const int StartTimeoutMs = 30000;

        private readonly IProgramHost _host;
        private readonly Action<RunEvent> _report;
        private readonly Action<int> _delay;

        public ProgramRestarter(IProgramHost host, Action<RunEvent> report, Action<int>? delay = null)
        {
            _host = host;
            _report = report;
            _delay = delay ?? System.Threading.Thread.Sleep;
        }

        /// <summary>程式要監聽的位址不在這台電腦上；這種情況重新啟動也無法解決。</summary>
        public static bool IsAddressMissing(IProgramHost host, string? listenIp) =>
            !string.IsNullOrWhiteSpace(listenIp) && listenIp != "0.0.0.0" && listenIp != "127.0.0.1"
            && !host.LocalAddresses().Contains(listenIp!.Trim());

        /// <param name="owner">IProgramHost.PortOwner 回傳的文字。</param>
        public static bool IsOwnedBy(string owner, string process) =>
            owner.StartsWith(process + " ", StringComparison.OrdinalIgnoreCase);

        /// <param name="ports">重新開啟前必須沒有被佔用的埠。</param>
        /// <param name="listenPort">開啟後應該開始監聽的埠；不知道時為 null，只確認程式有執行。</param>
        public void Restart(string process, IReadOnlyCollection<int> ports, int? listenPort)
        {
            var running = _host.Find(process);
            if (running.Count == 0)
                throw new CfxFileException(IssueCodes.ProgramNotRunning, process);

            // 開啟所需的資訊都確認好才關閉，避免關掉後開不回來
            if (running.Any(p => p.ExePath == null))
                throw new CfxFileException(IssueCodes.AccessDenied, process);
            var paths = running.Select(p => p.ExePath!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count > 1)
                throw new CfxFileException(IssueCodes.ManyVersions, string.Join(", ", paths));

            foreach (int port in ports)
            {
                if (_host.PortOwner(port) is { } other && !IsOwnedBy(other, process))
                    throw new CfxFileException(IssueCodes.PortInUse, port.ToString(), other, process);
            }

            _report(new RunEvent("restart_close", process, running.Count.ToString()));
            bool asked = false;
            foreach (var program in running)
                asked |= _host.RequestClose(program.Id);
            if (!asked || !Poll(() => _host.Find(process).Count == 0, CloseTimeoutMs))
            {
                _report(new RunEvent("restart_kill", process));
                foreach (var program in _host.Find(process))
                    _host.Kill(program.Id);
                if (!Poll(() => _host.Find(process).Count == 0, CloseTimeoutMs))
                    throw new CfxFileException(IssueCodes.CannotClose, process);
            }

            foreach (int port in ports)
            {
                string? owner = null;
                if (!Poll(() => (owner = _host.PortOwner(port)) == null, PortTimeoutMs))
                    throw new CfxFileException(IssueCodes.PortStillInUse, port.ToString(), owner!, process);
            }

            _report(new RunEvent("restart_start", paths[0]));
            _host.Start(paths[0]);
            if (!Poll(() => _host.Find(process).Count > 0, StartTimeoutMs))
                throw new CfxFileException(IssueCodes.NotStarted, process);
            if (listenPort is { } expected)
            {
                _report(new RunEvent("restart_wait_port", expected.ToString()));
                if (!Poll(() => _host.PortOwner(expected) != null, StartTimeoutMs))
                    throw new CfxFileException(IssueCodes.NotListening, expected.ToString(), process);
            }
        }

        private bool Poll(Func<bool> condition, int timeoutMs)
        {
            for (int waited = 0; ; waited += PollMs)
            {
                if (condition())
                    return true;
                if (waited >= timeoutMs)
                    return false;
                _delay(PollMs);
            }
        }
    }
}
