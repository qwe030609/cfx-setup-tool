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
        public string Diagnose(WindowInfo window) => "diagnosis " + window.Title;
        public IDisposable StartTracking(out Func<string> report)
        {
            report = () => "tracked";
            return new MemoryStream();
        }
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

    public ScanTests() => _scan = new ScanViewModel(_scanner, _dialogs, TestData.Loc(), _ => { _waits++; return Task.CompletedTask; });
    private int _waits;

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
    public async Task 診斷_先倒數再讀取()
    {
        await _scan.RefreshAsync();
        _scan.Selected = _scan.Windows[0];
        await _scan.DiagnoseAsync();
        Assert.Equal(8, _waits);
        Assert.Equal("diagnosis Form_Sample", _scan.Result);
        Assert.Contains("診斷完成", _scan.StatusText);
        Assert.True(_scan.SaveCommand.CanExecute());
    }

    [Fact]
    public async Task 追蹤存檔_不需選擇視窗()
    {
        await _scan.TrackAsync();
        Assert.Equal(30, _waits);
        Assert.Equal("tracked", _scan.Result);
    }

    [Fact]
    public void 尋找設定檔_含二進位與UTF16_只回報關鍵字附近()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("a/b"));
        folder.Write("a/b/sys.xml", "<x>\n<password>secret</password>\n<addr>key-word</addr>\n</x>");
        folder.Write("one.json", new string('x', 900) + "KEY-WORD" + new string('y', 900));
        File.WriteAllBytes(folder.File("data.db"), new byte[] { 0, 1, 255 }.Concat(System.Text.Encoding.Unicode.GetBytes("key-word")).ToArray());
        folder.Write("skip.exe", "key-word");
        folder.Write("none.ini", "nothing");
        var found = ConfigFileSearch.Find(new[] { folder.File("a"), folder.Path }, new[] { "key-word" }, TimeSpan.FromSeconds(10));
        Assert.Equal(6, found.Count);   // 三個檔案各兩行，重疊的資料夾不重複
        Assert.Contains("  <addr>key-word</addr>", found);
        Assert.DoesNotContain(found, l => l.Contains("secret"));
        Assert.All(found.Where(l => l.StartsWith("  ")), l => Assert.True(l.Length < 140));
    }

    [Fact]
    public async Task 追蹤檔案變更_含設定值的排最前()
    {
        using var folder = new TempFolder();
        folder.Write("old.txt", "key-word");
        using var tracker = new FileChangeTracker(new[] { folder.Path });
        await Task.Delay(100);
        folder.Write("a.log", "x");
        folder.Write("z.cfg", "key-word");
        await Task.Delay(500);
        string report = tracker.Report(new[] { "key-word" });
        Assert.StartsWith("2 file(s)", report);
        Assert.True(report.IndexOf("z.cfg") < report.IndexOf("a.log"));
        Assert.DoesNotContain("old.txt", report);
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
