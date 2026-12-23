using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class BuilderTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly FakeMachine _machine = new();
    private readonly RecipeStore _store;
    private readonly BuilderViewModel _builder;
    private ElementInfo _tree = WithIds();

    public BuilderTests()
    {
        _store = new RecipeStore(_folder.File("recipes"));
        _builder = new BuilderViewModel(new TreeScanner(() => _tree), _machine, _store, _dialogs, TestData.Loc());
        _builder.LoadSample(_folder.Write("d.json", DeviceFile.Parse("/a.json", TestData.Json(host: "HOST000001"))
            .ToJson("AUTO_INSERTION", new AmqpEndpoint("192.0.2.10", 30031))));
    }

    public void Dispose() => _folder.Dispose();

    private sealed class TreeScanner(Func<ElementInfo> tree) : IWindowScanner
    {
        public IReadOnlyList<WindowInfo> GetWindows() => new[] { new WindowInfo((IntPtr)1, "Setup", "SampleForm", "SampleApp") };
        public ElementInfo Scan(WindowInfo window) => tree();
    }

    private static ElementInfo E(string type, string id = "", string name = "", string? value = null, int x = 0, int y = 0, string? toggle = null) =>
        new() { ControlType = type, AutomationId = id, Name = name, Value = value, ToggleState = toggle, IsEnabled = true, Bounds = new Box(x, y, 100, 20) };

    private static ElementInfo Window(params ElementInfo[] children)
    {
        var root = E("Window", "SampleForm", "Setup");
        root.Children.AddRange(children);
        return root;
    }

    /// <summary>每個元素都有 ID；欄位的 Name 刻意寫錯，與真實 WinForms 程式的情況相同。</summary>
    private static ElementInfo WithIds() => Window(
        E("Text", "l1", "ID", x: 0, y: 0), E("Edit", "txtId", "Host", "OT00000001", 110, 0),
        E("Text", "l2", "Host", x: 0, y: 40), E("Edit", "txtHost", "", "HOST000001", 110, 40),
        E("Text", "l3", "SIE", x: 300, y: 0), E("Edit", "txtSie", "", "192.0.2.10", 410, 0),
        E("Text", "l4", "Type", x: 300, y: 40), E("Edit", "txtType", "", "MODEL-1", 410, 40),
        E("CheckBox", "chkEnable", "Enable", toggle: "On", y: 80), E("CheckBox", "chkConnected", "Connected", toggle: "On", y: 100),
        E("Button", "btnUpdate", "Update", y: 120), E("Button", "btnDisconnect", "Disconnect", y: 140),
        E("Button", "btnConnect", "Connect", y: 160), E("Button", "btnStart", "Start", y: 180));

    private Candidate[] Find(ElementInfo tree) => CandidateFinder.Find(tree, RunnerTests.Device()).ToArray();

    [Fact]
    public void 依目前值推測變數_標題取左側文字()
    {
        var found = Find(WithIds()).Where(c => c.Kind == CandidateKind.Text).ToArray();
        Assert.Equal(new[] { "ID", "Host", "SIE", "Type" }, found.Select(c => c.Label));
        Assert.Equal(new[] { "{equipmentId}", "{localHost}", "{sieHost}", "" }, found.Select(c => c.Suggestion));
        Assert.Equal("txtId", found[0].Locator);
    }

    [Fact]
    public void 沒有ID時改用標題或名稱定位()
    {
        var found = Find(Window(
            E("Text", name: "Port", x: 0, y: 0), E("Edit", value: "30100", x: 110, y: 0),
            E("Text", name: "Enable CFX", x: 0, y: 40), E("CheckBox", toggle: "Off", x: 110, y: 42),
            E("Edit", "12345", value: "x", x: 500, y: 300),          // 數字 ID 且沒有標題，無法指定
            E("Button", name: "Save", y: 90)));
        Assert.Equal(new[] { "label:Port", "label:Enable CFX", null, "name:Save" }, found.Select(c => c.Locator));
        Assert.Equal("{localPort}", found[0].Suggestion);
        Assert.Equal("Off", found[1].Current);
    }

    [Fact]
    public void 名稱或標題重複時不使用()
    {
        var found = Find(Window(
            E("Text", name: "Port", x: 0, y: 0), E("Edit", "a", value: "1", x: 110, y: 0), E("Edit", "a", value: "2", x: 110, y: 40),
            E("Text", name: "Port", x: 0, y: 40), E("Button", name: "OK"), E("Button", name: "OK")));
        Assert.All(found, c => Assert.Null(c.Locator));
    }

    [Theory]
    [InlineData("Start", true)]
    [InlineData("Logic Pass", true)]
    [InlineData("原點復歸", true)]
    [InlineData("", true)]
    [InlineData("Update", false)]
    [InlineData("Connect", false)]
    [InlineData("DisConnect", false)]
    [InlineData("Save", false)]
    public void 危險按鈕(string name, bool dangerous) => Assert.Equal(dangerous, CandidateFinder.LooksDangerous(name));

    private async Task ScanAndSelect()
    {
        await _builder.RefreshAsync();
        _builder.Window = _builder.Windows[0];
        await _builder.ScanAsync();
        Assert.Empty(_dialogs.Errors);
    }

    private BuilderRow Row(string id) => _builder.Rows.Single(r => r.Candidate.Locator == id);

    private void Add(string id, RelayCommand command)
    {
        _builder.SelectedRow = Row(id);
        Assert.True(command.CanExecute());
        command.Execute();
    }

    [Fact]
    public async Task 建立的recipe可以直接執行()
    {
        await ScanAndSelect();
        Row("chkEnable").Value = "On";
        Add("btnUpdate", _builder.ClickAfterCommand);
        Add("btnDisconnect", _builder.ClickAfterCommand);
        Add("chkConnected", _builder.WaitUncheckedCommand);
        Add("btnConnect", _builder.ClickAfterCommand);
        Add("chkConnected", _builder.WaitCheckedCommand);
        await _builder.SaveAsync();
        Assert.Empty(_dialogs.Errors);
        Assert.Single(_dialogs.Infos);
        Assert.Empty(_machine.Log);   // 儲存前的驗證只讀取

        var recipe = _store.Find("AUTO_INSERTION");
        Assert.Equal(new[] { "chkEnable", "txtId", "txtHost", "txtSie" }, recipe.Fields.Select(f => f.AutomationId));
        var device = RunnerTests.Device();
        var result = new SetupRunner(_machine, recipe, _ => { }, _ => { })
            .Run(SetupRunner.Compare(_machine, recipe, device, device.Setup!), false, default);
        Assert.Null(result.Error);
        Assert.Equal(new[] { "set txtId=OT00000001", "set txtSie=192.0.2.10", "click btnUpdate", "click btnDisconnect", "click btnConnect" }, _machine.Log);
    }

    [Fact]
    public async Task 重新建立時沿用密碼與開啟方式_並備份舊檔()
    {
        Directory.CreateDirectory(_folder.File("recipes"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"), _folder.File("recipes/mine.json"));
        await ScanAndSelect();
        await _builder.SaveAsync();
        Assert.Empty(_dialogs.Errors);
        var recipe = _store.Find("AUTO_INSERTION");
        Assert.Equal("8642", recipe.Fields.Single(f => f.AutomationId == "txtId").Unlock!.Password);
        Assert.Equal("MainForm", recipe.Window.Open!.WindowId);
        Assert.Single(Directory.GetFiles(_folder.File("recipes"), "*.json"));
        Assert.Single(Directory.GetFiles(_folder.File("recipes/backup")));
    }

    [Fact]
    public async Task 驗證找不到元素時不儲存()
    {
        _tree = Window(E("Text", name: "X", x: 0), E("Edit", "txtGone", value: "HOST000001", x: 110));
        await ScanAndSelect();
        await _builder.SaveAsync();
        Assert.Contains("E-307", Assert.Single(_dialogs.Errors));
        Assert.False(_store.Exists("AUTO_INSERTION"));
    }

    [Fact]
    public async Task 危險按鈕需確認_步驟可排序()
    {
        await ScanAndSelect();
        _dialogs.Answer = false;
        Add("btnStart", _builder.ClickAfterCommand);
        Assert.Single(_dialogs.Confirms);
        Assert.Empty(_builder.Steps);

        Add("btnUpdate", _builder.ClickAfterCommand);
        Add("btnConnect", _builder.ClickAfterCommand);
        Add("btnDisconnect", _builder.ClickBeforeCommand);
        Assert.Equal(new[] { "btnDisconnect", "btnUpdate", "btnConnect" }, _builder.Steps.Select(s => s.Action.AutomationId));
        Assert.False(_builder.DownCommand.CanExecute());   // 填寫前的步驟不能移到填寫後
        _builder.SelectedStep = _builder.Steps[2];
        _builder.UpCommand.Execute();
        Assert.Equal(new[] { "btnDisconnect", "btnConnect", "btnUpdate" }, _builder.Steps.Select(s => s.Action.AutomationId));
    }

    [Fact]
    public void 填寫前的步驟先執行_停用時略過()
    {
        var recipe = RunnerTests.SampleRecipe();
        recipe.Before.Add(new RecipeAction { Type = RecipeActionType.Click, Label = "Disconnect", AutomationId = "btnDisconnect", OnlyIfEnabled = true });
        var device = RunnerTests.Device();
        RunResult Run() => new SetupRunner(_machine, recipe, _ => { }, _ => { })
            .Run(SetupRunner.Compare(_machine, recipe, device, device.Setup!), false, default);
        Assert.Null(Run().Error);
        Assert.Equal("click btnDisconnect", _machine.Log[0]);

        _machine.Log.Clear();
        _machine.Connected = false;
        _machine.Values["txtSie"] = "192.0.2.1";
        Assert.Null(Run().Error);
        Assert.Equal("set txtSie=192.0.2.10", _machine.Log[0]);
    }
}
