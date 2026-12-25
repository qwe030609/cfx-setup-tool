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
    private readonly List<RelatedWindow> _related = new();

    public BuilderTests()
    {
        _store = new RecipeStore(_folder.File("recipes"));
        _builder = new BuilderViewModel(new TreeScanner(() => _tree, () => _related), _machine, _store, _dialogs, TestData.Loc());
        _builder.LoadSample(_folder.Write("d.json", DeviceFile.Parse("/a.json", TestData.Json(host: "HOST000001"))
            .ToJson("AUTO_INSERTION", new AmqpEndpoint("192.0.2.10", 30031))));
    }

    public void Dispose() => _folder.Dispose();

    private sealed class TreeScanner(Func<ElementInfo> tree, Func<IReadOnlyList<RelatedWindow>> related) : IWindowScanner
    {
        public IReadOnlyList<WindowInfo> GetWindows() => new[] { new WindowInfo((IntPtr)1, "Setup", "SampleForm", "SampleApp") };
        public ElementInfo Scan(WindowInfo window) => tree();
        public IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window) => related();
        public string Diagnose(WindowInfo window) => "diagnosis " + window.Title;
        public IDisposable StartTracking(out Func<string> report)
        {
            report = () => "tracked";
            return new MemoryStream();
        }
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
    public async Task 掃描後自動產生_不需編輯就能執行()
    {
        await ScanAndSelect();
        Assert.Equal(new[] { "ID", "Host", "SIE", "Enable" }, _builder.VisibleRows.Select(r => r.Label));   // 其他項目預設不顯示
        Assert.Equal("", _builder.PlanNotes);
        string? requested = null;
        _builder.RunRequested += (_, path) => requested = path;
        await _builder.SaveAsync();
        Assert.Empty(_dialogs.Errors);
        Assert.EndsWith("d.json", requested);
        Assert.Empty(_machine.Log);   // 儲存前的驗證只讀取

        var recipe = _store.Find("AUTO_INSERTION");
        Assert.Equal(new[] { "chkEnable", "txtId", "txtHost", "txtSie" }, recipe.Fields.Select(f => f.AutomationId));
        var device = RunnerTests.Device();
        var result = new SetupRunner(_machine, recipe, _ => { }, _ => { })
            .Run(SetupRunner.Compare(_machine, recipe, device, device.Setup!), false, default);
        Assert.Null(result.Error);
        Assert.Equal(new[] { "set txtId=OT00000001", "set txtSie=192.0.2.10", "click btnUpdate", "click btnDisconnect", "click btnConnect" }, _machine.Log);
    }

    private static string Steps(IEnumerable<RecipeAction> actions) =>
        string.Join(" ", actions.Select(a => a.Type + ":" + a.AutomationId + (a.OnlyIfChecked != null || a.OnlyIfEnabled ? "?" : "")));

    private StepPlan Plan(params ElementInfo[] elements) => StepPlanner.Plan(Find(Window(elements)));

    private static ElementInfo Disabled(ElementInfo e)
    {
        e.IsEnabled = false;
        return e;
    }

    [Fact]
    public void 流程_欄位不能編輯時先斷線()
    {
        var plan = Plan(Disabled(E("Edit", "txtHost", value: "HOST000001")), E("Button", "c", "Connect"), E("Button", "d", "Disconnect"),
            E("CheckBox", "a", "AutoStartUp", toggle: "Off"));
        Assert.Equal("Click:d?", Steps(plan.Before));
        Assert.Equal("Click:c", Steps(plan.After));
        Assert.Equal("a", Assert.Single(plan.TurnOn).Locator);
        Assert.Equal(new[] { StepPlanner.NoStatus }, plan.Notes);
    }

    /// <summary>輸入框沒有 ID 也沒有標題，全部排在分頁裡。</summary>
    private static ElementInfo Untitled(params string[] values)
    {
        var root = Window(values.Select((v, i) => Disabled(E("Edit", value: v, y: i * 32))).ToArray());
        root.Name = "SettingView";
        root.Children.Add(Disabled(E("Button", name: "Connect", y: 400)));
        root.Children.Add(E("Button", name: "DisConnect", x: 400, y: 400));
        return root;
    }

    [Fact]
    public void 沒有ID與標題的輸入框_以順序定位_並由設定檔提供標題()
    {
        var labels = FieldLabels.Parse("""{"Handle":"{handle}","Channel":"eqpevent","SettingView":{"titles":["Handle","Channel","Vendor"],"open":{"windowId":"","menuId":"","path":["MES","Edit"],"via":{"window":"Server Window","button":"CFX"}}}}""", "f.json");
        Assert.Equal("CFX", labels.OpenerOf("SettingView")!.Via!.Button);
        Assert.Null(labels.OpenerOf("Other"));
        var recipe = RunnerTests.SampleRecipe();
        recipe.Window.Open = labels.OpenerOf("SettingView");
        Assert.Equal("Server Window", Recipe.Parse(recipe.ToJson(), "r.json").Window.Open!.Via!.Window);
        Assert.Equal(new[] { "A", "B", "C" }, FieldLabels.Parse("""{"W":["A","B","C"]}""", "f.json").TitlesOf("W", 3));
        var root = Untitled("OTHER", "event", "x");
        var found = CandidateFinder.Find(root, RunnerTests.Device(), labels).Where(c => c.Kind == CandidateKind.Text).ToList();
        Assert.Equal(new[] { "edit:1/3", "edit:2/3", "edit:3/3" }, found.Select(c => c.Locator));
        Assert.Equal(new[] { "Handle", "Channel", "Vendor" }, found.Select(c => c.Label));
        Assert.Equal(new[] { "{handle}", "eqpevent", "" }, found.Select(c => c.Suggestion));
        var plan = StepPlanner.Plan(CandidateFinder.Find(root, RunnerTests.Device(), labels));
        Assert.Equal("Click:name:DisConnect? WaitEnabled:name:Connect", Steps(plan.Before));
        Assert.Equal("Click:name:Connect WaitEnabled:name:DisConnect", Steps(plan.After));

        // 輸入框數量不同時，不可套用標題
        var other = CandidateFinder.Find(Untitled("OTHER", "event"), RunnerTests.Device(), labels);
        Assert.Equal(new[] { "#1", "#2" }, other.Where(c => c.Kind == CandidateKind.Text).Select(c => c.Label));
        // 能從元件本身讀到標題時優先使用
        root.Children[0].Title = "Vendor";
        Assert.Equal("Vendor", CandidateFinder.Find(root, RunnerTests.Device(), labels)[0].Label);
    }

    [Theory]
    [InlineData("edit:1/3", 0)]
    [InlineData("edit:3/3", 2)]
    [InlineData("edit:4/3", -1)]
    [InlineData("edit:0/3", -1)]
    [InlineData("edit:1/4", -1)]
    [InlineData("edit:1", -1)]
    public void 順序定位_總數不符就找不到(string locator, int expected) => Assert.Equal(expected, Locator.EditIndex(locator, 3));

    [Fact]
    public void 流程_沒有連線時掃描_仍會先斷線再填寫()
    {
        var plan = Plan(E("Edit", "h", value: "CFX.X00.OT00000001"), E("Button", "c", "Connect", y: 40), Disabled(E("Button", "d", "Disconnect", x: 150, y: 40)));
        Assert.Equal("Click:d? WaitEnabled:c", Steps(plan.Before));
        Assert.Equal("Click:c WaitEnabled:d", Steps(plan.After));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 由主機與埠號組成的停用網址_不填寫(bool connected)
    {
        ElementInfo Input(string id, string value, int y) => connected ? Disabled(E("Edit", id, value: value, y: y)) : E("Edit", id, value: value, y: y);
        var found = Find(Window(Input("host", "HOST000001", 0), Input("port", "30100", 40),
            Disabled(E("Edit", "url", value: "amqp://HOST000001:30100", y: 80))));
        Assert.Equal(new[] { "{localHost}", "{localPort}", "" }, found.Select(c => c.Suggestion));
    }

    [Fact]
    public void 流程_獨立的CFX小視窗_連線中欄位停用且有兩組連線()
    {
        var plan = Plan(Disabled(E("Edit", "h", value: "CFX.X00.OT00000001", y: 0)), Disabled(E("Edit", "s", value: "192.0.2.10", y: 40)),
            Disabled(E("Edit", "tcp", value: "192.0.2.200", x: 600)), E("Button", "c", "Connect", y: 200), E("Button", "d1", "Disconnect", x: 150, y: 200),
            E("Button", "l", "Listening", x: 600, y: 100), E("Button", "d2", "Disconnect", x: 750, y: 100), E("CheckBox", "a", "AutoStartUp", toggle: "On", x: 750, y: 200));
        Assert.Equal("Click:d1?", Steps(plan.Before));
        Assert.Equal("Click:c", Steps(plan.After));
        Assert.False(plan.RequiresRestart);
        Assert.Equal("a", Assert.Single(plan.TurnOn).Locator);
    }

    /// <summary>連線中：欄位停用、只有斷開可按，另有不相關的 Modbus 區塊。</summary>
    private static ElementInfo ChineseClient() => Window(
        E("Text", name: "启用Modbus", x: 0, y: 0), E("CheckBox", "chkModbus", toggle: "Off", x: 110, y: 0),
        E("Button", "m1", "启动Modbus服务", y: 40), E("Button", "m2", "停止Modbus服务", x: 110, y: 40),
        E("Text", name: "本地端点URL", x: 0, y: 80), Disabled(E("Edit", "txtHost", value: "amqp://HOST000001:30100", x: 110, y: 80)),
        E("Text", name: "发布队列", x: 0, y: 120), Disabled(E("Edit", "txtQueue", value: "event", x: 110, y: 120)),
        E("Button", "btnDisconnect", "断开连接", y: 160), Disabled(E("Button", "btnConnect", "打开连接", x: 110, y: 160)));

    [Fact]
    public void 流程_中文介面_以按鈕狀態判斷連線_不動Modbus()
    {
        var labels = new FieldLabels(new[] { new KeyValuePair<string, string>("发布队列", "eqpevent") });
        var found = CandidateFinder.Find(ChineseClient(), RunnerTests.Device(), labels);
        Assert.Equal(new[] { "{networkUri}", "eqpevent" }, found.Where(c => c.Kind == CandidateKind.Text).Select(c => c.Suggestion));
        var plan = StepPlanner.Plan(found);
        Assert.Equal("Click:btnDisconnect? WaitEnabled:btnConnect", Steps(plan.Before));
        Assert.Equal("Click:btnConnect WaitEnabled:btnDisconnect", Steps(plan.After));
        Assert.Empty(plan.TurnOn);
        Assert.Equal(new[] { StepPlanner.ButtonStatus }, plan.Notes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 以按鈕狀態判斷連線的recipe可以執行(bool connected)
    {
        var plan = StepPlanner.Plan(CandidateFinder.Find(ChineseClient(), RunnerTests.Device()));
        var recipe = RunnerTests.SampleRecipe();
        recipe.Before = plan.Before;
        recipe.Actions = plan.After;
        _machine.Connected = connected;
        var device = RunnerTests.Device();
        var result = new SetupRunner(_machine, recipe, _ => { }, _ => { })
            .Run(SetupRunner.Compare(_machine, recipe, device, device.Setup!), false, default);
        Assert.Null(result.Error);
        Assert.True(_machine.Connected);
        Assert.Equal(connected, _machine.Log.Contains("click btnDisconnect"));
    }

    [Fact]
    public void 流程_只有儲存時需要重開_只勾選CFX的啟用()
    {
        var plan = Plan(E("Edit", "txtHost", value: "HOST000001"), E("Button", "s", "Save"), E("Button", "r", "RESET"),
            E("CheckBox", "e1", "Enable CFX reporting", toggle: "Off"), E("CheckBox", "e2", "Enable alarm", toggle: "Off"));
        Assert.Equal("Click:s", Steps(plan.After));
        Assert.True(plan.RequiresRestart);
        Assert.Equal("e1", Assert.Single(plan.TurnOn).Locator);
    }

    [Fact]
    public void 流程_有多個斷線按鈕時取最近的()
    {
        var plan = Plan(E("Edit", "txtHost", value: "HOST000001"), E("Button", "d2", "Disconnect", x: 900), E("Button", "c", "Connect", x: 100),
            E("Button", "d1", "Disconnect", x: 220));
        Assert.Equal("Click:d1? Click:c", Steps(plan.After));
    }

    [Fact]
    public void 流程_無法判斷時不猜並說明()
    {
        var plan = Plan(E("Edit", "x", value: "?"), E("Button", "s1", "Save"), E("Button", "s2", "Apply"), E("Button", "go", "Start"));
        Assert.Empty(plan.After);
        Assert.Equal(new[] { StepPlanner.NoFields, StepPlanner.ManySave, StepPlanner.NoAction }, plan.Notes);
    }

    [Fact]
    public void 機台尚未設定時依標題對應()
    {
        var labels = FieldLabels.Load(Path.Combine(AppContext.BaseDirectory, "samples", "field_labels.sample.json"));
        var tree = Window(E("Text", name: "Id:", x: 0), E("Edit", "txtId", value: "", x: 110), E("Text", name: "Other", x: 0, y: 40), E("Edit", "txtOther", value: "", x: 110, y: 40));
        Assert.Equal(new[] { "{equipmentId}", "" }, CandidateFinder.Find(tree, RunnerTests.Device(), labels).Select(c => c.Suggestion));
        Assert.Null(new FieldLabels(new[] { new KeyValuePair<string, string>("A", "{typo}") }).Find("A"));
    }

    [Fact]
    public async Task 已有recipe時自動選好視窗()
    {
        Directory.CreateDirectory(_folder.File("recipes"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"), _folder.File("recipes/mine.json"));
        await _builder.RefreshAsync();
        Assert.Equal("SampleForm", _builder.Window!.AutomationId);
    }

    [Fact]
    public async Task 重新建立時沿用密碼與開啟方式_並備份舊檔()
    {
        Directory.CreateDirectory(_folder.File("recipes"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"), _folder.File("recipes/mine.json"));
        await ScanAndSelect();
        Assert.Equal(3, _builder.AllSteps.OfType<FixedStep>().Count());   // 沿用的設定要看得到
        await _builder.SaveAsync();
        Assert.Empty(_dialogs.Errors);
        var recipe = _store.Find("AUTO_INSERTION");
        Assert.Equal("8642", recipe.Fields.Single(f => f.AutomationId == "txtId").Unlock!.Password);
        Assert.Equal("MainForm", recipe.Window.Open!.WindowId);
        Assert.Single(Directory.GetFiles(_folder.File("recipes"), "*.json"));
        Assert.Single(Directory.GetFiles(_folder.File("recipes/backup")));
    }

    private static ElementInfo Parent(ElementInfo parent, params ElementInfo[] children)
    {
        parent.Children.AddRange(children);
        return parent;
    }

    /// <summary>主視窗：(圖示) → Tool → Sample Form，另有會關閉程式與名稱重複的項目。</summary>
    private static RelatedWindow MainWindow(string leaf = "Sample Form") => new("MainForm", Parent(E("Window", "MainForm"),
        Parent(E("MenuBar", "menuStrip1"), Parent(E("MenuItem", name: "     "),
            Parent(E("MenuItem", name: "Tool"), E("MenuItem", name: "Visual"), E("MenuItem", name: leaf)),
            E("MenuItem", name: "Exit"), E("MenuItem", name: "Same"), E("MenuItem", name: "Same"))),
        Parent(E("MenuBar", "SystemMenuBar"), E("MenuItem", name: "System"))));

    private static RelatedWindow Keypad() => new("KeypadForm", Parent(E("Window", "KeypadForm"),
        Enumerable.Range(0, 10).Select(d => E("Button", "b" + d, d.ToString())).Concat(new[] { E("Button", "e", "Enter"), E("Button", "c", "Cancel") }).ToArray()));

    [Fact]
    public async Task 自動找出開啟視窗的選單_並顯示在步驟最上方()
    {
        _related.Add(MainWindow());
        await ScanAndSelect();
        Assert.Equal(new[] { "由使用者自行開啟", "（圖示） → Tool → Visual", "（圖示） → Tool → Sample Form" }, _builder.OpenOptions.Select(o => o.ToString()));
        Assert.Contains("Sample Form", ((FixedStep)_builder.AllSteps[0]).Text);
        Assert.Equal(_builder.Steps.Count + 2, _builder.AllSteps.Count);   // 開啟與關閉視窗各一行
        await _builder.SaveAsync();
        var open = _store.Find("AUTO_INSERTION").Window.Open!;
        Assert.Equal(("MainForm", "menuStrip1"), (open.WindowId, open.MenuId));
        Assert.Equal(new[] { "", "Tool", "Sample Form" }, open.Path);
    }

    [Fact]
    public async Task 沒有相符的選單時不猜_可由使用者選擇()
    {
        _related.Add(MainWindow("Other"));
        await ScanAndSelect();
        Assert.Null(_builder.SelectedOpen!.Open);
        Assert.Equal(_builder.Steps.Count, _builder.AllSteps.Count);
        _builder.SelectedOpen = _builder.OpenOptions[2];
        Assert.IsType<FixedStep>(_builder.AllSteps[0]);
        _builder.SelectedItem = _builder.AllSteps[0];
        Assert.False(_builder.DeleteCommand.CanExecute());
    }

    [Fact]
    public async Task 欄位密碼_從鍵盤取得資訊並顯示步驟()
    {
        await ScanAndSelect();
        _builder.SelectedRow = Row("txtId");
        _builder.PasswordCommand.Execute();
        await Idle();
        Assert.Single(_dialogs.Errors);   // 鍵盤還沒打開

        _related.Add(Keypad());
        _dialogs.Passwords.Enqueue("12a4");
        _builder.PasswordCommand.Execute();
        await Idle();
        Assert.Equal(2, _dialogs.Errors.Count);
        _dialogs.Passwords.Enqueue("1234");
        _builder.PasswordCommand.Execute();
        await Idle();
        string text = ((FixedStep)_builder.AllSteps[0]).Text;
        Assert.Contains("ID", text);
        Assert.DoesNotContain("1234", text);
        await _builder.SaveAsync();
        var unlock = _store.Find("AUTO_INSERTION").Fields.Single(f => f.AutomationId == "txtId").Unlock!;
        Assert.Equal(("KeypadForm", "1234", "Enter", "Cancel"), (unlock.WindowId, unlock.Password, unlock.EnterButton, unlock.CancelButton));
    }

    private async Task Idle()
    {
        for (int i = 0; i < 100 && _builder.IsBusy; i++)
            await Task.Delay(10);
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
        _builder.Steps.Clear();
        _builder.IsAdvanced = true;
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
