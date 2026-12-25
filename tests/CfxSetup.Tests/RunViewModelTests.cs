using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class RunViewModelTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeMachine _machine = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeHost _host = new();
    private readonly string _file;
    private string _computer = "HOST000001";
    private readonly RunViewModel _run;
    private readonly SynchronizationContext? _originalContext = SynchronizationContext.Current;

    public RunViewModelTests()
    {
        SynchronizationContext.SetSynchronizationContext(new SerialContext());
        Directory.CreateDirectory(_folder.File("recipes"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"), _folder.File("recipes/r.json"));
        _file = _folder.Write("d.json", DeviceFile.Parse("/a.json", TestData.Json(host: "HOST000001"))
            .ToJson("AUTO_INSERTION", new AmqpEndpoint("192.0.2.10", 30031)));
        _run = new RunViewModel(new RecipeStore(_folder.File("recipes")), _machine, _host, _dialogs, TestData.Loc(),
            () => new[] { _computer }, new[] { _folder.File("logs"), _folder.File("local") }, _ => { });
    }

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_originalContext);
        _folder.Dispose();
    }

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
        _folder.Write("local", "not a folder");
        await _run.StartAsync();
        Assert.Contains("E-317", _run.ResultText);
        Assert.Empty(_machine.Log);
    }

    private MainViewModel Main(GenerateViewModel generate, SieStore store) => new(TestData.Loc(), generate,
        new SieLinesViewModel(store, _dialogs, TestData.Loc()), _run, new TemplateViewModel(store, _dialogs, TestData.Loc(), "HOST000001"), new BuilderViewModel(new NoScanner(), _machine, new RecipeStore(_folder.File("recipes")), _dialogs, TestData.Loc()), new ScanViewModel(new NoScanner(), _dialogs, TestData.Loc()), _dialogs, new AccessControl(_folder.File("password.json")));

    private sealed class NoScanner : IWindowScanner
    {
        public IReadOnlyList<WindowInfo> GetWindows() => Array.Empty<WindowInfo>();
        public ElementInfo Scan(WindowInfo window) => throw new NotSupportedException();
        public IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window) => throw new NotSupportedException();
        public string Diagnose(WindowInfo window) => "diagnosis " + window.Title;
        public IDisposable StartTracking(out Func<string> report)
        {
            report = () => "tracked";
            return new MemoryStream();
        }
    }

    [Fact]
    public async Task 產生後直接前往執行_並選好這台電腦的檔案()
    {
        string source = _folder.File("in");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.json"), TestData.Json("OT00000001", alias: "Auto Insertion Machine", host: "HOST000001"));
        File.WriteAllText(Path.Combine(source, "b.json"), TestData.Json("OT00000000", alias: "Auto Insertion Machine", host: "HOST000002"));
        var store = new SieStore(_folder.File("sie.json"));
        store.Update(TestData.Sie(("L01", "192.0.2.10")));
        var generate = new GenerateViewModel(store, _dialogs, TestData.Loc()) { OutputFolder = source };
        var main = Main(generate, store);
        generate.AddFiles(Directory.GetFiles(source));
        generate.GenerateCommand.Execute();

        Assert.True(main.IsRunPage);
        // 原始檔沒有 SIE 資訊，不列入清單；這台電腦的排在最前面
        Assert.Equal(new[] { "OT00000001", "OT00000000" }, _run.ConfigFiles.Select(f => f.EquipmentId));
        Assert.Equal("OT00000001", _run.SelectedFile!.EquipmentId);
        for (int i = 0; i < 100 && (_run.IsBusy || _run.Fields.Count == 0); i++)
            await Task.Delay(20);
        Assert.Equal(4, _run.Fields.Count);
        Assert.Empty(_machine.Log);   // 選擇檔案只會比對，不會修改

        // 改用另一個 SIE 重新產生同一台，執行頁要顯示新內容
        generate.Rows[0].Sie = generate.Rows[1].Sie = new SieLine("L02", "192.0.2.77");
        main.IsGeneratePage = true;
        generate.GenerateCommand.Execute();
        for (int i = 0; i < 100 && (_run.IsBusy || _run.Fields.LastOrDefault()?.New != "192.0.2.77"); i++)
            await Task.Delay(20);
        Assert.Equal("192.0.2.77", _run.Fields[3].New);
    }

    [Fact]
    public async Task 新機台_產生後帶到建立Recipe_建立後可執行()
    {
        var store = new SieStore(_folder.File("sie.json"));
        store.Update(TestData.Sie(("L01", "192.0.2.10")));
        var recipes = new RecipeStore(_folder.File("recipes"));
        var generate = new GenerateViewModel(store, _dialogs, TestData.Loc(), recipes) { OutputFolder = _folder.File("out") };
        var main = Main(generate, store);
        generate.AddFiles(new[] { _folder.Write("n.json", TestData.Json(alias: "Auto coating AOI machine", host: "HOST000001")) });
        Assert.Equal(0, generate.ErrorCount);
        Assert.Contains("AUTO_COATING_AOI", generate.MachineTypeOptions);
        generate.GenerateCommand.Execute();
        Assert.True(main.IsBuilderPage);
        Assert.Contains("AUTO_COATING_AOI", main.Builder.SampleText);

        var recipe = RunnerTests.SampleRecipe();
        recipe.MachineType = "AUTO_COATING_AOI";
        recipes.Save(recipe);
        Assert.True(File.Exists(_folder.File("recipes/auto_coating_aoi.json")));
        await _run.OpenAsync(Directory.GetFiles(_folder.File("out")).Single());
        Assert.Equal(4, _run.Fields.Count);
        main.IsGeneratePage = true;
        generate.GenerateCommand.Execute();
        Assert.True(main.IsRunPage);
    }

    [Fact]
    public async Task 由範本建立_到離線設定完成()
    {
        var store = new SieStore(_folder.File("sie.json"));
        store.Update(TestData.Sie(("L01", "192.0.2.10"), ("L07", "192.0.2.70")));
        var generate = new GenerateViewModel(store, _dialogs, TestData.Loc()) { OutputFolder = _folder.File("out") };
        var main = Main(generate, store);
        var template = main.Template;
        template.LoadTemplate(_folder.Write("t.json", TestData.Json("OT00000009", alias: "Auto Insertion Machine", host: "HOST000009")));
        template.EquipmentId = "cfx.x00.ot00000001";
        Assert.False(template.AddCommand.CanExecute());
        template.Line = template.Lines.Single(l => l.Line == "L07");
        Assert.Equal("", template.Problem + template.Warning);
        template.AddCommand.Execute();
        Assert.True(main.IsGeneratePage);
        generate.GenerateCommand.Execute();
        for (int i = 0; i < 100 && (_run.IsBusy || _run.Fields.Count == 0); i++)
            await Task.Delay(20);

        Assert.True(main.IsRunPage);
        Assert.True(_run.AllowOffline);
        Assert.Contains("OT00000009", _run.DeviceText);
        _machine.ConnectWorks = false;
        await _run.StartAsync();
        Assert.StartsWith("⚠", _run.ResultText);
        Assert.True(_run.IsWarning);
        Assert.False(_run.IsSuccess);
        Assert.All(_run.Rows, r => Assert.True(r.IsCorrect));
        Assert.Equal("192.0.2.70", _machine.Values["txtSie"]);
        Assert.Single(Logs("offline"));
    }

    private async Task OpenWithRestart(Action<Recipe>? change = null)
    {
        var recipe = RunnerTests.SampleRecipe();
        recipe.Restart = new RecipeRestart { ListenIpId = "tcpIp", ListenPortId = "tcpPort" };
        change?.Invoke(recipe);
        File.WriteAllText(_folder.File("recipes/r.json"), recipe.ToJson());
        _machine.Values["tcpIp"] = "192.0.2.88";
        _machine.Values["tcpPort"] = "9000";
        _host.Process = recipe.Window.Process;
        _host.Running.Add(new RunningProgram(1, @"D:\app\x.exe"));
        await _run.OpenAsync(_file);
    }

    [Fact]
    public async Task 重啟_完成後重新比對並留下記錄()
    {
        await OpenWithRestart();
        Assert.True(_run.CanRestart);
        await _run.RestartAsync();
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Contains(@"start D:\app\x.exe", _host.Log);
        Assert.Equal(4, _run.Fields.Count);
        Assert.Single(Logs("restart"));
        Assert.DoesNotContain("192.0.2.88", Assert.Single(_dialogs.Confirms));
    }

    [Fact]
    public async Task 重啟_沒有監聽位址時先警告_取消就不動作()
    {
        await OpenWithRestart();
        _host.Addresses.Clear();
        _dialogs.Answer = false;
        await _run.RestartAsync();
        Assert.Contains("192.0.2.88", Assert.Single(_dialogs.Confirms));
        Assert.Empty(_host.Log);
    }

    [Fact]
    public async Task 重啟_讀不到視窗時使用掃描時存下的埠號()
    {
        await OpenWithRestart(r => { r.Restart!.ListenIp = "192.0.2.88"; r.Restart.ListenPort = 9000; });
        _machine.Values.Remove("tcpIp");
        _machine.Values.Remove("tcpPort");
        _host.OtherOwners[9000] = "Inspector (PID 7)";
        await _run.RestartAsync();
        Assert.Contains("E-333", _run.ResultText);
        Assert.Empty(_host.Log);

        _host.OtherOwners.Clear();
        _host.Addresses.Clear();
        _dialogs.Answer = false;
        await _run.RestartAsync();
        Assert.Contains("192.0.2.88", _dialogs.Confirms.Last());
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("off")]
    [InlineData("taken")]
    [InlineData("address")]
    public async Task 設定完成後_設備端的埠異常時提醒(string state)
    {
        await OpenWithRestart();
        if (state != "ok") _host.Running.Clear();
        if (state == "taken") _host.OtherOwners[9000] = "Inspector (PID 7)";
        if (state == "address") _host.Addresses.Clear();
        await _run.StartAsync();
        Assert.Equal(state == "ok", _run.IsSuccess);
        Assert.Equal(state != "ok", _run.IsWarning);
        Assert.False(_run.IsFailure);
        Assert.StartsWith("✓", _run.ResultText);
        Assert.Equal(state == "taken", _run.ResultText.Contains("Inspector"));
        Assert.Equal(state == "address", _run.ResultText.Contains("192.0.2.88"));
        Assert.Equal(state != "ok", File.ReadAllText(Assert.Single(Logs("ok"))).Contains("listen_"));
    }

    [Fact]
    public async Task 成功後收起視窗_收不起來也不影響結果_失敗時保留()
    {
        int calls = 0;
        _machine.OnTidy = _ => { calls++; return TidyResult.Closed; };
        await _run.OpenAsync(_file);
        await _run.StartAsync();
        Assert.Contains("已關閉設定視窗", _run.Log);
        _machine.OnTidy = _ => throw new CfxFileException(IssueCodes.UiError, "x");
        await _run.CompareAsync();
        await _run.StartAsync();
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Equal(1, calls);

        _machine.OnTidy = _ => { calls++; return TidyResult.Closed; };
        await _run.CompareAsync();
        _machine.ConnectWorks = false;
        await _run.StartAsync();
        Assert.True(_run.IsFailure);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task 沒有設定重啟的recipe不顯示按鈕()
    {
        await _run.OpenAsync(_file);
        Assert.False(_run.CanRestart);
        Assert.False(_run.RestartCommand.CanExecute());
    }

    [Fact]
    public async Task 共用資料夾不能寫入時_備份與記錄改存本機()
    {
        File.WriteAllText(_folder.File("logs"), "");   // 同名檔案讓資料夾無法建立
        await _run.OpenAsync(_file);
        await _run.StartAsync();
        Assert.True(_run.IsSuccess, _run.ResultText);
        Assert.Equal(2, Directory.GetFiles(_folder.File("local")).Length);
        Assert.Contains(_folder.File("local"), _run.Log.Last());
        Assert.Empty(_dialogs.Errors);
    }

    [Fact]
    public void 共用資料夾_設定存本機_記錄依電腦分開()
    {
        var shared = new StorageFolders("/share", true, "PC1", "/local");
        Assert.Equal(Path.Combine("/local", "CfxSetup", "settings.json"), shared.SettingsPath);
        Assert.Equal(new[] { Path.Combine("/share", "logs", "PC1"), Path.Combine("/local", "CfxSetup", "logs") }, shared.LogFolders);
        var own = new StorageFolders("/tool", false, "PC1", "/local");
        Assert.Equal(Path.Combine("/tool", "settings.json"), own.SettingsPath);
        Assert.Equal(Path.Combine("/tool", "logs"), own.LogFolders[0]);
        Assert.True(StorageFolders.IsNetwork(@"\\server\share\CfxSetup\"));
        Assert.False(StorageFolders.IsNetwork(Path.GetTempPath()));
    }

    [Fact]
    public async Task 正式檔案預設仍要求連線成功()
    {
        await _run.OpenAsync(_file);
        Assert.False(_run.AllowOffline);
    }

    [Fact]
    public void 沒有這台電腦的檔案_只提示完成()
    {
        _computer = "OTHER";
        var store = new SieStore(_folder.File("sie.json"));
        store.Update(TestData.Sie(("L01", "192.0.2.10")));
        var generate = new GenerateViewModel(store, _dialogs, TestData.Loc()) { OutputFolder = _folder.File("out") };
        var main = Main(generate, store);
        generate.AddFiles(new[] { _folder.Write("raw.json", TestData.Json(host: "HOST000001")) });
        generate.GenerateCommand.Execute();
        Assert.True(main.IsGeneratePage);
        Assert.Single(_dialogs.Infos);
        Assert.False(Assert.Single(_run.ConfigFiles).IsThisComputer);
    }

    [Fact]
    public void 資料夾不存在時清單為空()
    {
        _run.LoadFolder(_folder.File("missing"));
        Assert.Empty(_run.ConfigFiles);
    }
}
