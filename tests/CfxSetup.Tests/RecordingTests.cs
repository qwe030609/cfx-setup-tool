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
    private readonly BuilderViewModel _builder;

    public RecordingTests()
    {
        SynchronizationContext.SetSynchronizationContext(new SerialContext());
        _builder = new BuilderViewModel(_scanner, new FakeMachine(), new RecipeStore(_folder.File("recipes")), _dialogs, TestData.Loc(), null, _recorder);
        _builder.LoadSample(_folder.Write("d.json", RunnerTests.Device().ToJson("ERSA_SOLDERING", new AmqpEndpoint("192.0.2.10", 30031))));
    }

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_originalContext);
        _folder.Dispose();
    }

    private sealed class Recorder : IClickRecorder
    {
        public Action<RecordedClick>? Clicked;
        public IDisposable Start(Action<RecordedClick> clicked)
        {
            Clicked = clicked;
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
        public IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window) => Array.Empty<RelatedWindow>();
        public string Diagnose(WindowInfo window) => "";
        public IDisposable StartTracking(out Func<string> report) => throw new NotSupportedException();
    }

    private static RecordedClick Click(string process, int window, string title, string type, string name, string id = "") =>
        new(process, (IntPtr)window, new RecipeOpenStep { Window = title, Type = type, Name = name, AutomationId = id });

    private void ClickToSettings()
    {
        _recorder.Clicked!(Click("App", 1, "Main V1.2.3 [Online]", "MenuItem", "MES"));
        _recorder.Clicked!(Click("App", 1, "Main V1.2.3 [Online]", "MenuItem", "Edit"));
        _recorder.Clicked!(Click("Other", 9, "Other", "Button", "Chat"));
        _scanner.Windows.Add(new WindowInfo((IntPtr)2, "Server Window V1.0.86.0", "", "App"));
        _recorder.Clicked!(Click("App", 2, "Server Window V1.0.86.0", "Button", "CFX"));
        _recorder.Clicked!(Click("App", 2, "Server Window V1.0.86.0", "Button", "CFX"));
        _scanner.Windows.Add(new WindowInfo((IntPtr)3, "SettingView", "", "App"));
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
