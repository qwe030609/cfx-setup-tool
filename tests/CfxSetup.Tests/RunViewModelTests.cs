using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class RunViewModelTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeMachine _machine = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly string _file;
    private string _computer = "HOST000001";
    private readonly RunViewModel _run;

    public RunViewModelTests()
    {
        Directory.CreateDirectory(_folder.File("recipes"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"), _folder.File("recipes/r.json"));
        _file = _folder.Write("d.json", DeviceFile.Parse("/a.json", TestData.Json(host: "HOST000001"))
            .ToJson("AUTO_INSERTION", new AmqpEndpoint("192.0.2.10", 30031)));
        _run = new RunViewModel(new RecipeStore(_folder.File("recipes")), _machine, _dialogs, TestData.Loc(),
            () => new[] { _computer }, _folder.File("logs"), _ => { });
    }

    public void Dispose() => _folder.Dispose();

    private string[] Logs(string kind) =>
        Directory.Exists(_folder.File("logs")) ? Directory.GetFiles(_folder.File("logs"), $"*_{kind}.txt") : Array.Empty<string>();

    [Fact]
    public async Task 完整流程_需確認停機才能開始()
    {
        await _run.OpenAsync(_file);
        Assert.Equal(4, _run.Fields.Count);
        Assert.False(_run.StartCommand.CanExecute());
        _run.IsStopped = true;
        Assert.True(_run.StartCommand.CanExecute());

        await _run.StartAsync();
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.False(_run.IsStopped);
        Assert.False(_run.StartCommand.CanExecute());
        Assert.Contains("\"OLD\" -> \"OT00000001\"", File.ReadAllText(Assert.Single(Logs("backup"))));
        Assert.Single(Logs("ok"));

        // 核對表保留並顯示讀回值，但要重新比對才能再執行
        Assert.Equal("OLD", _run.Rows[1].Diff.Current);
        Assert.Equal("✓ OT00000001", _run.Rows[1].ResultText);
        Assert.All(_run.Rows, r => Assert.True(r.IsCorrect));
        _run.IsStopped = true;
        Assert.False(_run.StartCommand.CanExecute());
        await _run.CompareAsync();
        Assert.All(_run.Rows, r => Assert.Equal("", r.ResultText));
        _run.IsStopped = true;
        Assert.True(_run.StartCommand.CanExecute());
        // 密碼不可出現在畫面或記錄
        Assert.All(Directory.GetFiles(_folder.File("logs")), f => Assert.DoesNotContain("8642", File.ReadAllText(f)));
        Assert.All(_run.Log, l => Assert.DoesNotContain("8642", l));
    }

    [Fact]
    public async Task 電腦名稱不符_不讀取也不寫入()
    {
        _computer = "OTHER";
        await _run.OpenAsync(_file);
        Assert.Contains("E-304", _run.ResultText);
        Assert.False(_run.CompareCommand.CanExecute());
        Assert.Empty(_machine.Log);
    }

    [Fact]
    public async Task 原始檔與缺少recipe都會說明()
    {
        await _run.OpenAsync(_folder.Write("raw.json", TestData.Json()));
        Assert.Contains("E-301", _run.ResultText);
        File.Delete(_folder.File("recipes/r.json"));
        await _run.OpenAsync(_file);
        Assert.Contains("E-302", _run.ResultText);
    }

    [Fact]
    public async Task 比對後欄位被人改過_要求重新比對()
    {
        await _run.OpenAsync(_file);
        _machine.Values["txtSie"] = "192.0.2.55";
        await _run.StartAsync();
        Assert.Contains("E-316", _run.ResultText);
        Assert.Empty(_machine.Log);
    }

    [Fact]
    public async Task 按鈕前失敗_還原只改回欄位()
    {
        await _run.OpenAsync(_file);
        _machine.Distort = v => v == "192.0.2.10" ? "bad" : v;
        await _run.StartAsync();
        Assert.True(_run.IsFailure);
        Assert.Single(Logs("failed"));
        Assert.Equal("✕ bad", _run.Rows[3].ResultText);
        Assert.True(_run.Rows[1].IsCorrect);
        Assert.True(_run.RestoreCommand.CanExecute());

        await _run.RestoreAsync();
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Equal(("OLD", "192.0.2.9"), (_machine.Values["txtId"], _machine.Values["txtSie"]));
        Assert.DoesNotContain(_machine.Log, l => l.StartsWith("click"));
        Assert.False(_run.RestoreCommand.CanExecute());
    }

    [Fact]
    public async Task 連線失敗後還原_會重新更新並連線()
    {
        await _run.OpenAsync(_file);
        _machine.ConnectWorks = false;
        await _run.StartAsync();
        Assert.Contains("E-313", _run.ResultText);
        _machine.ConnectWorks = true;
        _machine.Log.Clear();
        await _run.RestoreAsync();
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Contains("click btnUpdate", _machine.Log);
        Assert.Equal("OLD", _machine.Values["txtId"]);
        Assert.True(_machine.Connected);
    }

    [Fact]
    public async Task 備份寫不成功就不開始()
    {
        await _run.OpenAsync(_file);
        _folder.Write("logs", "not a folder");
        await _run.StartAsync();
        Assert.Contains("E-317", _run.ResultText);
        Assert.Empty(_machine.Log);
    }
}
