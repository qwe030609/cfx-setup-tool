using CfxSetup.Core;

namespace CfxSetup.Tests;

/// <summary>模擬機台視窗：按下 Connect 後才勾選連線狀態，與真實程式的行為相同。</summary>
internal sealed class FakeMachine : IUiSession, IUiConnector
{
    public Dictionary<string, string> Values { get; } = new()
    {
        ["txtId"] = "OLD", ["txtHost"] = "HOST000001", ["txtSie"] = "192.0.2.9",
    };
    public bool Connected { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool ConnectWorks { get; set; } = true;
    public Dictionary<IntPtr, string> Windows { get; } = new() { [(IntPtr)1] = "Main" };
    public List<string> Log { get; } = new();
    public Action<string>? OnClick { get; set; }
    public Func<string, string>? Distort { get; set; }

    public IUiSession Connect(RecipeWindow window) => this;
    public string GetValue(string id) => Values.TryGetValue(id, out var v) ? v : throw new CfxFileException(IssueCodes.ElementNotFound, id);
    public bool PasswordWorks { get; set; } = true;
    public void Unlock(string id, RecipeUnlock unlock)
    {
        Log.Add("unlock " + id);
        if (!PasswordWorks) throw new CfxFileException(IssueCodes.UnlockFailed, id);
    }
    public void SetValue(string id, string value)
    {
        Log.Add($"set {id}={value}");
        Values[id] = Distort?.Invoke(value) ?? value;
    }
    public void SetChecked(string id, bool value)
    {
        Log.Add($"check {id}={value}");
        Enabled = value;
    }
    public bool IsChecked(string id) => id == "chkEnable" ? Enabled : Connected;
    public bool IsEnabled(string id) => id switch { "btnConnect" => !Connected, "btnDisconnect" => Connected, _ => true };
    public void Click(string id)
    {
        Log.Add("click " + id);
        if (id == "btnDisconnect") Connected = false;
        if (id == "btnConnect") Connected = ConnectWorks;
        OnClick?.Invoke(id);
    }
    /// <summary>設定後，短暫視窗會在接下來幾次查詢中出現，然後消失。</summary>
    public int TransientQueries { get; set; }
    public IReadOnlyDictionary<IntPtr, string> GetWindows()
    {
        var windows = new Dictionary<IntPtr, string>(Windows);
        if (Log.Count > 0 && TransientQueries-- > 0)
            windows[(IntPtr)99] = "";
        return windows;
    }
    public void Dispose() { }
}

public class RunnerTests
{
    private readonly FakeMachine _machine = new();
    private readonly Recipe _recipe = SampleRecipe();
    private readonly List<string> _events = new();

    internal static Recipe SampleRecipe() => Recipe.Load(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"));

    internal static DeviceFile Device() => DeviceFile.Parse("/a.json",
        DeviceFile.Parse("/a.json", TestData.Json(alias: "Auto Insertion Machine", host: "HOST000001")).ToJson("AUTO_INSERTION", new AmqpEndpoint("192.0.2.10", 30031)));

    private IReadOnlyList<FieldDiff> Compare()
    {
        var device = Device();
        return SetupRunner.Compare(_machine, _recipe, device, device.Setup!);
    }

    private RunResult Run(bool fieldsOnly = false, CancellationToken cancel = default) =>
        new SetupRunner(_machine, _recipe, e => _events.Add(e.Key), _ => { }).Run(Compare(), fieldsOnly, cancel);

    [Fact]
    public void 比對只讀取不修改()
    {
        var diffs = Compare();
        Assert.Equal(new[] { "Enable:On>On", "ID:OLD>OT00000001", "Host:HOST000001>HOST000001", "SIE:192.0.2.9>192.0.2.10" },
            diffs.Select(d => $"{d.Label}:{d.Current}>{d.New}"));
        Assert.Equal(new[] { false, true, false, true }, diffs.Select(d => d.Changed));
        Assert.Empty(_machine.Log);
    }

    [Fact]
    public void 正常流程_只改有差異的欄位_再依序按按鈕()
    {
        var result = Run();
        Assert.Null(result.Error);
        Assert.True(result.ButtonsPressed);
        Assert.Equal(new[] { "unlock txtId", "set txtId=OT00000001", "set txtSie=192.0.2.10", "click btnUpdate", "click btnDisconnect", "click btnConnect" }, _machine.Log);
        Assert.True(_machine.Connected);
    }

    [Fact]
    public void 原本未連線_略過斷線直接連線()
    {
        _machine.Connected = false;
        Assert.Null(Run().Error);
        Assert.DoesNotContain("click btnDisconnect", _machine.Log);
        Assert.Contains("run_skip", _events);
        Assert.True(_machine.Connected);
    }

    [Fact]
    public void 讀回不符_立即停止且不按任何按鈕()
    {
        _machine.Distort = v => v[..5];
        var result = Run();
        Assert.Equal("E-311", result.Error!.Code);
        Assert.False(result.ButtonsPressed);
        Assert.Equal(new[] { "unlock txtId", "set txtId=OT00000001" }, _machine.Log);
    }

    [Fact]
    public void 跳出未預期視窗_停止並說明標題()
    {
        _machine.OnClick = id => { if (id == "btnUpdate") _machine.Windows[(IntPtr)2] = "Alarm"; };
        var result = Run();
        Assert.Equal(("E-312", "Alarm"), (result.Error!.Code, result.Error.Args[0]));
        Assert.DoesNotContain("click btnDisconnect", _machine.Log);
    }

    [Fact]
    public void 短暫出現的視窗不影響執行()
    {
        _machine.TransientQueries = 2;
        Assert.Null(Run().Error);
        Assert.Equal(2, _events.Count(e => e == "run_window"));
    }

    [Fact]
    public void 連線失敗_逾時後回報()
    {
        _machine.ConnectWorks = false;
        var result = Run();
        Assert.Equal("E-313", result.Error!.Code);
        Assert.True(result.ButtonsPressed);
    }

    [Fact]
    public void 按下按鈕後欄位被改掉_最後核對會發現()
    {
        _machine.OnClick = id => { if (id == "btnConnect") _machine.Values["txtHost"] = "OTHER"; };
        Assert.Equal("E-311", Run().Error!.Code);
    }

    [Fact]
    public void 停止後不再送出任何動作()
    {
        using var source = new CancellationTokenSource();
        _machine.OnClick = id => source.Cancel();
        Assert.Equal("E-314", Run(cancel: source.Token).Error!.Code);
        Assert.Equal("click btnUpdate", _machine.Log.Last());
    }

    [Fact]
    public void 未勾選的項目_第一步就勾選()
    {
        _machine.Enabled = false;
        Assert.Null(Run().Error);
        Assert.Equal("check chkEnable=True", _machine.Log[0]);
        Assert.True(_machine.Enabled);
    }

    [Fact]
    public void 欄位沒有變更時不解鎖()
    {
        _machine.Values["txtId"] = "OT00000001";
        Assert.Null(Run().Error);
        Assert.DoesNotContain("unlock txtId", _machine.Log);
    }

    [Fact]
    public void 解鎖失敗_不寫入也不按按鈕()
    {
        _machine.PasswordWorks = false;
        Assert.Equal("E-319", Run().Error!.Code);
        Assert.Equal(new[] { "unlock txtId" }, _machine.Log);
    }

    [Fact]
    public void 只改欄位時不按按鈕()
    {
        Assert.Null(Run(fieldsOnly: true).Error);
        Assert.DoesNotContain(_machine.Log, l => l.StartsWith("click"));
    }

    [Theory]
    [InlineData("\"{equipmentId}\"", "\"{typo}\"")]
    [InlineData("\"automationId\": \"txtId\"", "\"automationID2\": \"txtId\"")]
    [InlineData("\"type\": \"click\"", "\"type\": \"clik\"")]
    [InlineData("\"8642\"", "\"86a2\"")]
    [InlineData("[\"Tool\", \"Setup\"]", "[]")]
    [InlineData("\"On\"", "\"Yes\"")]
    [InlineData("AUTO_INSERTION", "../other")]
    [InlineData("\"txtHost\"", "\"txtId\"")]
    [InlineData("\"schemaVersion\": 1", "\"schemaVersion\": 2")]
    public void Recipe_錯誤內容不會被接受(string from, string to)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", "recipe.sample.json"));
        Assert.Contains(from, text);
        Assert.Equal("E-303", Assert.Throws<CfxFileException>(() => Recipe.Parse(text.Replace(from, to), "r.json")).Issue.Code);
    }

    [Fact]
    public void 變數全部可展開()
    {
        var device = Device();
        string all = string.Join("|", Variables.All.Select(v => "{" + v + "}"));
        Assert.Equal("CFX.X00.OT00000001|OT00000001|amqp://HOST000001:30100|HOST000001|30100|amqp://192.0.2.10:30031|192.0.2.10|30031",
            Variables.Expand(all, device, device.Setup!));
    }

    [Fact]
    public void 原始檔沒有Setup() => Assert.Null(DeviceFile.Parse("/a.json", TestData.Json()).Setup);
}
