using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class ScanTests
{
    private sealed class FakeScanner : IWindowScanner
    {
        public Exception? Failure { get; set; }
        public IReadOnlyList<WindowInfo> GetWindows() => new[] { new WindowInfo((IntPtr)1, "Form_Sample", "Form_Sample", "Sample") };
        public ElementInfo Scan(WindowInfo window) => Failure != null ? throw Failure : Tree();
        public IReadOnlyList<RelatedWindow> ScanRelated(WindowInfo window) => Array.Empty<RelatedWindow>();
    }

    private static ElementInfo Tree() => new()
    {
        ControlType = "Window", AutomationId = "Form_Sample", IsEnabled = true,
        Children =
        {
            new ElementInfo { ControlType = "Edit", AutomationId = "txtId", Value = "a\"b\r\nc", IsEnabled = true },
            new ElementInfo { ControlType = "CheckBox", Name = "IsConnected", ToggleState = "On", IsEnabled = false },
        },
    };

    private readonly FakeScanner _scanner = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly ScanViewModel _scan;

    public ScanTests() => _scan = new ScanViewModel(_scanner, _dialogs, TestData.Loc());

    [Fact]
    public void 文字格式_一行一個元素並跳脫特殊字元()
    {
        var lines = Tree().ToText().TrimEnd().Split(Environment.NewLine);
        Assert.Equal(new[]
        {
            "Window Id=\"Form_Sample\"",
            "  Edit Id=\"txtId\" Value=\"a\\\"b\\r\\nc\"",
            "  CheckBox Name=\"IsConnected\" Toggle=\"On\" [disabled]",
        }, lines);
    }

    [Theory]
    [InlineData("Title", "Form_main", "Title  (App)")]
    [InlineData(" ", "Form_main", "[Form_main]  (App)")]
    [InlineData("", "", "[-]  (App)")]
    public void 沒有標題的視窗仍可辨識(string title, string id, string expected) =>
        Assert.Equal(expected, new WindowInfo((IntPtr)1, title, id, "App").ToString());

    [Fact]
    public async Task 選擇視窗後掃描並儲存()
    {
        using var folder = new TempFolder();
        await _scan.RefreshAsync();
        Assert.False(_scan.ScanCommand.CanExecute());
        _scan.Selected = _scan.Windows[0];
        await _scan.ScanAsync();
        Assert.Contains("txtId", _scan.Result);
        Assert.Contains("3", _scan.StatusText);
        Assert.False(_scan.IsBusy);

        _dialogs.SavePath = folder.File("scan.txt");
        _scan.SaveCommand.Execute();
        Assert.Equal(_scan.Result, File.ReadAllText(_dialogs.SavePath));
    }

    [Fact]
    public async Task 掃描失敗會提示且可再次執行()
    {
        await _scan.RefreshAsync();
        _scan.Selected = _scan.Windows[0];
        _scanner.Failure = new InvalidOperationException("denied");
        await _scan.ScanAsync();
        Assert.Contains("denied", Assert.Single(_dialogs.Errors));
        Assert.True(_scan.ScanCommand.CanExecute());
    }
}
