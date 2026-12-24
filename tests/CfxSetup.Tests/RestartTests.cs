using CfxSetup.Core;

namespace CfxSetup.Tests;

internal sealed class FakeHost : IProgramHost
{
    public string Process = "CFXService";
    public List<RunningProgram> Running { get; } = new();
    public List<string> Addresses { get; } = new() { "192.0.2.88" };
    public List<string> Log { get; } = new();
    public Dictionary<int, string> OtherOwners { get; } = new();
    public bool ClosesNormally { get; set; } = true;
    public bool KillWorks { get; set; } = true;
    public bool Listens { get; set; } = true;
    private bool _started;

    public IReadOnlyList<RunningProgram> Find(string name) => name == Process ? Running.ToList() : new List<RunningProgram>();
    public bool RequestClose(int id)
    {
        Log.Add("close " + id);
        if (ClosesNormally) Running.RemoveAll(p => p.Id == id);
        return true;
    }
    public void Kill(int id)
    {
        Log.Add("kill " + id);
        if (KillWorks) Running.RemoveAll(p => p.Id == id);
    }
    public void Start(string path)
    {
        Log.Add("start " + path);
        _started = true;
        Running.Add(new RunningProgram(100, path));
    }
    public IReadOnlyCollection<string> LocalAddresses() => Addresses;
    public string? PortOwner(int port) => OtherOwners.TryGetValue(port, out var other) ? other
        : Running.Count > 0 && (!_started || Listens) ? Process + " (PID 1)" : null;
}

public class RestartTests
{
    private readonly FakeHost _host = new();
    private readonly List<string> _events = new();

    private string? Restart()
    {
        try
        {
            new ProgramRestarter(_host, e => _events.Add(e.Key), _ => { }).Restart("CFXService", new[] { 30100, 9000 }, 9000);
            return null;
        }
        catch (CfxFileException ex)
        {
            return ex.Issue.Code;
        }
    }

    [Fact]
    public void 正常關閉後以原路徑開啟_重複開啟的也一併關閉()
    {
        _host.Running.Add(new RunningProgram(1, "D:/a.exe"));
        _host.Running.Add(new RunningProgram(2, "d:/A.exe"));
        Assert.Null(Restart());
        Assert.Equal(new[] { "close 1", "close 2", "start D:/a.exe" }, _host.Log);
    }

    [Fact]
    public void 沒有正常關閉才強制結束()
    {
        _host.Running.Add(new RunningProgram(1, "D:/a.exe"));
        _host.ClosesNormally = false;
        Assert.Null(Restart());
        Assert.Equal(new[] { "close 1", "kill 1", "start D:/a.exe" }, _host.Log);
    }

    [Fact]
    public void 無法確保開得回來時_完全不關閉()
    {
        Assert.Equal(IssueCodes.ProgramNotRunning, Restart());
        _host.Running.Add(new RunningProgram(1, null));
        Assert.Equal(IssueCodes.AccessDenied, Restart());
        _host.Running[0] = new RunningProgram(1, "D:/v1/a.exe");
        _host.Running.Add(new RunningProgram(2, "D:/v2/a.exe"));
        Assert.Equal(IssueCodes.ManyVersions, Restart());
        _host.Running.RemoveAt(1);
        _host.OtherOwners[9000] = "Inspector (PID 7)";
        Assert.Equal(IssueCodes.PortInUse, Restart());
        Assert.Empty(_host.Log);
    }

    [Fact]
    public void 關不掉或沒有開始監聽時回報()
    {
        _host.Running.Add(new RunningProgram(1, "D:/a.exe"));
        _host.ClosesNormally = _host.KillWorks = false;
        Assert.Equal(IssueCodes.CannotClose, Restart());
        Assert.DoesNotContain(_host.Log, l => l.StartsWith("start"));
        _host.KillWorks = true;
        _host.Listens = false;
        Assert.Equal(IssueCodes.NotListening, Restart());
    }

    [Theory]
    [InlineData("9000", 9000)]
    [InlineData("0", null)]
    [InlineData("65536", null)]
    [InlineData("-1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void 埠號格式(string? text, int? expected) => Assert.Equal(expected, RecipeRestart.ParsePort(text));

    [Theory]
    [InlineData("192.0.2.88", false)]
    [InlineData("192.0.2.99", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void 監聽位址是否在這台電腦上(string? ip, bool missing) => Assert.Equal(missing, ProgramRestarter.IsAddressMissing(_host, ip));

    [Fact]
    public void 只有3DAOI提供重啟_並找出監聽欄位()
    {
        var root = new ElementInfo { ControlType = "Window" };
        root.Children.Add(new ElementInfo { ControlType = "Text", Name = "TCP Server IP", Bounds = new Box(0, 0, 100, 20) });
        root.Children.Add(new ElementInfo { ControlType = "Edit", AutomationId = "txtIp", Value = "192.0.2.88", Bounds = new Box(110, 0, 100, 20) });
        var found = CandidateFinder.Find(root, RunnerTests.Device());
        Assert.Equal("192.0.2.88", StepPlanner.PlanRestart(MachineTypes.Aoi3D, found)!.ListenIp);
        Assert.Equal("txtIp", StepPlanner.PlanRestart(MachineTypes.Aoi3D, found)!.ListenIpId);
        Assert.Null(StepPlanner.PlanRestart(MachineTypes.Aoi3D, found)!.ListenPortId);
        Assert.Null(StepPlanner.PlanRestart(MachineTypes.AutoInsertion, found));
        Assert.Null(StepPlanner.PlanRestart(MachineTypes.AutoUv, found));
    }
}
