using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class GuideTests : IDisposable
{
    private readonly SynchronizationContext? _originalContext = SynchronizationContext.Current;
    private readonly TempFolder _folder = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly Screen _screen = new();
    private readonly RunViewModel _run;
    private readonly string _file;

    public GuideTests()
    {
        SynchronizationContext.SetSynchronizationContext(new SerialContext());
        var recipes = new RecipeStore(_folder.File("recipes"));
        recipes.Save(Recipe.Parse("""
        {"schemaVersion":1,"machineType":"RTM_COATING","window":{"process":"Sample"},"fields":[],"actions":[],"guide":[
          {"label":"Open","text":{"zh-TW":"開啟","en":"Open it"}},
          {"label":"Host","value":"{localHost}","expect":"^[A-Z]"},
          {"label":"ID","value":"{equipmentId}"},
          {"label":"SAVE"}]}
        """, "r.json"));
        _file = _folder.Write("d.json", RunnerTests.Device().ToJson("RTM_COATING", new AmqpEndpoint("192.0.2.10", 30031)));
        _run = new RunViewModel(recipes, new FakeMachine(), new FakeHost(), _dialogs, TestData.Loc(), () => new[] { "HOST000001" },
            new[] { _folder.File("logs") }, _ => { }, _screen);
        // 使用者操作的步驟立即按「完成」
        _dialogs.OnGuide = guide => guide.DoneCommand.CanExecuteChanged += (_, _) => Task.Run(() => guide.DoneCommand.Execute());
    }

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_originalContext);
        _folder.Dispose();
    }

    /// <summary>模擬畫面：每次點擊依序落在指定的格子；null 表示點在空白處。</summary>
    private sealed class Screen : IGuidedInput
    {
        public Dictionary<string, string> Boxes { get; } = new() { ["host"] = "OLD", ["id"] = "1", ["pqm"] = "127.0.0.1" };
        public Queue<string?> Clicks { get; } = new();
        public Action? OnEmpty { get; set; }
        public Func<string, string>? Distort { get; set; }
        private string? _at;

        public void WaitClick(string process, CancellationToken cancel)
        {
            Assert.Equal("Sample", process);
            if (Clicks.Count == 0)
            {
                OnEmpty?.Invoke();
                cancel.ThrowIfCancellationRequested();
                throw new InvalidOperationException("沒有更多點擊");
            }
            _at = Clicks.Dequeue();
        }
        public string? Read(string process) => _at == null ? null : Boxes[_at];
        public void Write(string process, string value) => Boxes[_at!] = Distort?.Invoke(value) ?? value;
    }

    private async Task Run(params string?[] clicks)
    {
        foreach (var click in clicks)
            _screen.Clicks.Enqueue(click);
        await _run.OpenAsync(_file);
        Assert.Equal(2, _run.Fields.Count);
        await _run.StartAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task 點選欄位後填寫並核對_留下原值()
    {
        await Run("host", "id");
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Equal(("HOST000001", "OT00000001"), (_screen.Boxes["host"], _screen.Boxes["id"]));
        Assert.Equal(new[] { "OLD", "1" }, _run.Rows.Select(r => r.Diff.Current));
        Assert.All(_run.Rows, r => Assert.True(r.IsCorrect));
        Assert.Contains("\"OLD\" -> \"HOST000001\"", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder.File("logs")))));
    }

    [Fact]
    public async Task 點錯時不填寫()
    {
        // 空白處、格式不像的格子、正確格子；下一步先停在上一格
        await Run(null, "pqm", "host", "host", "id");
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Equal("127.0.0.1", _screen.Boxes["pqm"]);
        Assert.Equal("HOST000001", _screen.Boxes["host"]);
        Assert.Equal("OT00000001", _screen.Boxes["id"]);
    }

    [Fact]
    public async Task 格式不像但再點一次_視為確認()
    {
        _screen.Boxes["host"] = "127.0.0.1";
        await Run("host", "host", "id");
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Equal("HOST000001", _screen.Boxes["host"]);
    }

    [Fact]
    public async Task 讀回不同就不算完成_停止後說明()
    {
        _screen.Distort = v => v.Substring(1);
        _screen.OnEmpty = () => _dialogs.Guide!.StopCommand.Execute();
        await Run("host");
        Assert.True(_run.IsFailure);
        Assert.Contains("SAVE", _run.ResultText);
        Assert.False(_run.IsBusy);
    }

    [Theory]
    [InlineData("\"guide\":[]")]
    [InlineData("\"guide\":[{\"label\":\"a\",\"value\":\"{typo}\"}]")]
    [InlineData("\"guide\":[{\"label\":\"a\",\"expect\":\"(\"}]")]
    [InlineData("\"requiresRestart\":false")]
    public void 引導內容錯誤時拒絕(string part) => Assert.Throws<CfxFileException>(() => Recipe.Parse(
        "{\"schemaVersion\":1,\"machineType\":\"A\",\"window\":{\"process\":\"p\"},\"fields\":[],\"actions\":[]," + part + "}", "r.json"));
}
