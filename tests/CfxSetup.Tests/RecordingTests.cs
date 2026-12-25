using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class RecordingTests : IDisposable
{
    private readonly SynchronizationContext? _originalContext = SynchronizationContext.Current;
    private readonly TempFolder _folder = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly Scanner _scanner = new();
    private readonly Recorder _recorder = new();
    private readonly Connector _machine = new();
    private readonly BuilderViewModel _builder;

    public RecordingTests()
    {
        SynchronizationContext.SetSynchronizationContext(new SerialContext());
        _builder = new BuilderViewModel(_scanner, _machine, new RecipeStore(_folder.File("recipes")), _dialogs, TestData.Loc(), null, _recorder);
        _builder.LoadSample(_folder.Write("d.json", RunnerTests.Device().ToJson("ERSA_SOLDERING", new AmqpEndpoint("192.0.2.10", 30031))));
    }

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_originalContext);
        _folder.Dispose();
    }

    private sealed class Connector : IUiConnector
    {
        public List<RecipeWindow> Requests { get; } = new();
        public Action? Opening;
        public IUiSession Connect(RecipeWindow window)
        {
            Requests.Add(window);
            Opening?.Invoke();
            return new FakeMachine();
        }
    }

    private sealed class Recorder : IClickRecorder
    {
        public Action<RecordedClick>? Clicked;
        public Action<WindowInfo>? Opened;
        public IDisposable Start(Action<RecordedClick> clicked, Action<WindowInfo> opened)
        {
            Clicked = clicked;
            Opened = opened;
            return new MemoryStream();
        }
    }

    private sealed class Scanner : IWindowScanner
    {
        public List<WindowInfo> Windows { get; } = new() { new WindowInfo((IntPtr)1, "Main", "", "App"), new WindowInfo((IntPtr)9, "Other", "", "Other") };
        public IReadOnlyList<WindowInfo> GetWindows() => Windows.ToList();
        public ElementInfo Scan(WindowInfo window)
        {
            var root = new ElementInfo { ControlType = "Window", Name = window.Title };
            root.Children.Add(new ElementInfo { ControlType = "Edit", AutomationId = "h", Value = "CFX.X00.OT00000001", IsEnabled = true });
            return root;
        }
        public List<RelatedWindow> Related { get; } = new();
        public IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window) => Related;
        public string Diagnose(WindowInfo window) => "";
        public IDisposable StartTracking(out Func<string> report) => throw new NotSupportedException();
    }

    private static RecordedClick Click(string process, int window, string title, string type, string name, string id = "") =>
        new(process, (IntPtr)window, new RecipeOpenStep { Window = title, Type = type, Name = name, AutomationId = id });

    private WindowInfo Open(int handle, string title, string id = "")
    {
        var window = new WindowInfo((IntPtr)handle, title, id, "App");
        _scanner.Windows.RemoveAll(w => w.Handle == window.Handle);
        _scanner.Windows.Add(window);
        _recorder.Opened!(window);
        return window;
    }

    private void ClickToSettings()
    {
        _recorder.Clicked!(Click("App", 1, "Main V1.2.3 [Online]", "MenuItem", "MES"));
        _recorder.Clicked!(Click("App", 1, "Main V1.2.3 [Online]", "MenuItem", "Edit"));
        _recorder.Clicked!(Click("Other", 9, "Other", "Button", "Chat"));
        Open(2, "Server Window V1.0.86.0");
        _recorder.Clicked!(Click("App", 2, "Server Window V1.0.86.0", "Button", "CFX"));
        _recorder.Clicked!(Click("App", 2, "Server Window V1.0.86.0", "Button", "CFX"));
        Open(3, "SettingView");
    }

    [Fact]
    public async Task 錄製後自動選好視窗並產生步驟()
    {
        await _builder.ToggleRecordingAsync();
        Assert.True(_builder.IsRecording);
        Assert.True(_builder.RecordCommand.CanExecute());
        Assert.False(_builder.ScanCommand.CanExecute());
        ClickToSettings();
        Assert.Contains("MES → Edit", _builder.RecordStatus);
        await _builder.ToggleRecordingAsync();

        Assert.False(_builder.IsRecording);
        Assert.Equal("SettingView", _builder.Window!.Title);
        Assert.Equal("MES → Edit → CFX", _builder.SelectedOpen!.ToString());   // 其他程式的點擊與重複點擊不算
        var open = _builder.SelectedOpen.Open!;
        Assert.Equal(new[] { "Main", "Main", "Server Window" }, open.Steps!.Select(s => s.Window));   // 不含版本號
        Assert.Equal(new[] { "Server Window" }, open.IntermediateWindows());
        Assert.NotEmpty(_builder.Rows);

        var recipe = RunnerTests.SampleRecipe();
        recipe.Window.Open = open;
        Assert.Equal(3, Recipe.Parse(recipe.ToJson(), "r.json").Window.Open!.Steps!.Count);
    }

    [Fact]
    public async Task 錄到有風險的按鈕_先確認()
    {
        await _builder.ToggleRecordingAsync();
        _recorder.Clicked!(Click("App", 1, "Main", "Button", "启动"));
        ClickToSettings();
        _dialogs.Answer = false;
        await _builder.ToggleRecordingAsync();
        Assert.Contains("启动", Assert.Single(_dialogs.Confirms));
        Assert.Null(_builder.SelectedOpen);
    }

    [Fact]
    public async Task 沒有錄到時說明()
    {
        await _builder.ToggleRecordingAsync();
        await _builder.ToggleRecordingAsync();
        Assert.Single(_dialogs.Infos);
        Assert.False(_builder.IsBusy);
    }

    [Fact]
    public async Task 連關閉一起錄製_依步驟重新開啟後掃描()
    {
        await _builder.ToggleRecordingAsync();
        ClickToSettings();
        _recorder.Clicked!(new RecordedClick("App", (IntPtr)3, new RecipeOpenStep { Window = "SettingView", Type = "Button", Name = "關閉" }, true));
        _recorder.Clicked!(Click("App", 2, "Server Window V1.0.86.0", "Button", "", "ButtonClose"));
        Assert.Contains("關閉 SettingView", _builder.RecordStatus);
        _scanner.Windows.RemoveAll(w => w.Handle == (IntPtr)3);
        _machine.Opening = () => _scanner.Windows.Add(new WindowInfo((IntPtr)30, "SettingView", "", "App"));
        await _builder.ToggleRecordingAsync();

        Assert.Empty(_dialogs.Confirms);   // 關閉視窗不是有風險的步驟
        Assert.Equal(3, Assert.Single(_machine.Requests).Open!.Steps!.Count);
        Assert.Equal((IntPtr)30, _builder.Window!.Handle);
        Assert.Equal("MES → Edit → CFX", _builder.SelectedOpen!.ToString());
        Assert.Contains("關閉設定視窗", ((FixedStep)_builder.AllSteps.Last()).Text);
    }

    private static ElementInfo Item(string type, string name, string id, params ElementInfo[] children)
    {
        var item = new ElementInfo { ControlType = type, Name = name, AutomationId = id, IsEnabled = true };
        item.Children.AddRange(children);
        return item;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // 錄製前就開著，不會再出現一次
    public async Task 圖示選單的主程式_點擊漏記也能由選單找到路徑(bool appears)
    {
        _scanner.Windows.Add(new WindowInfo((IntPtr)5, "", "FormMain", "App"));
        _scanner.Windows.RemoveAll(w => w.Handle == (IntPtr)1);
        _scanner.Related.Add(new RelatedWindow("FormMain", Item("Window", "", "FormMain",
            Item("MenuBar", "", "menuStrip1", Item("MenuItem", "     ", "", Item("MenuItem", "Tool", "", Item("MenuItem", "Sample", "")))))));
        if (!appears) _scanner.Windows.Add(new WindowInfo((IntPtr)6, "Sample", "Form_Sample", "App"));
        await _builder.ToggleRecordingAsync();
        _recorder.Clicked!(Click("App", 5, "", "MenuItem", "     "));
        if (appears) Open(6, "Sample", "Form_Sample");
        await _builder.ToggleRecordingAsync();
        Assert.Empty(_dialogs.Infos);
        Assert.Equal("Form_Sample", _builder.Window!.AutomationId);
        Assert.Equal("（圖示） → Tool → Sample", _builder.SelectedOpen!.ToString());
    }

    [Fact]
    public void 沒有名稱的圖示以位置尋找_重做的步驟只留最後一次()
    {
        RecordedClick Icon() => new("App", (IntPtr)1, new RecipeOpenStep { Type = "MenuItem", Name = "  ", Parent = "menuStrip1", Position = "1/5" });
        var open = OpenRecording.Build(new[]
        {
            Icon(), Click("App", 1, "", "MenuItem", "Tool"), Click("App", 1, "", "MenuItem", "Other"),
            Icon(), Click("App", 1, "", "MenuItem", "Tool"), Click("App", 1, "", "MenuItem", "Link"),
        }, "App", (IntPtr)3)!;
        Assert.Equal(new[] { "", "Tool", "Link" }, open.Steps!.Select(s => s.Name));
        Assert.Equal(("menuStrip1", "1/5"), (open.Steps![0].Parent, open.Steps[0].Position));
        Assert.True(open.Steps.All(s => s.CanFind));
    }

    [Fact]
    public void 沒有名稱的點擊與目標視窗內的點擊不算()
    {
        var open = OpenRecording.Build(new[]
        {
            Click("App", 1, "Main", "Button", " "), Click("App", 1, "Main", "Button", "", "btnCfx"),
            Click("App", 3, "SettingView", "TabItem", "Event"), Click("App", 1, "Main", "Button", "Later"),
        }, "app", (IntPtr)3)!;
        Assert.Equal("btnCfx", Assert.Single(open.Steps!).AutomationId);
        Assert.Null(OpenRecording.Build(Array.Empty<RecordedClick>(), "App", (IntPtr)3));
    }
}
