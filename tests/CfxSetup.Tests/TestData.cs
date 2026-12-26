using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

internal static class TestData
{
    public static string Json(string id = "OT00000001", string line = "L01", string alias = "Auto Coating machine",
        string? host = null, string? name = null, string? uri = null)
    {
        string handle = "CFX.X00." + id;
        return $$"""
        {
          "device": {
            "name": "{{name ?? handle}}",
            "description": "中文說明 / ภาษาไทย",
            "additionalProps": { "alias": "{{alias}}", "handle": "{{handle}}", "line_name": "{{line}}" }
          },
          "syncConfig": { "cfxEndpoint": { "handle": "{{handle}}", "networkUri": "{{uri ?? $"amqp://{host ?? "HOST" + id[2..]}:30100"}}" } },
          "date": "2026-01-02T03:04:05Z", "ratio": 1.10, "modified": 1794983741742
        }
        """;
    }

    public static ConfigItem Item(SieConfig sie, string id = "OT00000001", string line = "L01",
        string alias = "Auto Coating machine", string? host = null, string? name = null, string? uri = null) =>
        new(DeviceFile.Parse($"/in/CFX.X00.{id}.json", Json(id, line, alias, host, name, uri)), sie);

    public static SieConfig Sie(params (string Line, string Ip)[] lines) =>
        new("SITE-A", 30031, lines.Select(l => new SieLine(l.Line, l.Ip)));

    public static Localizer Loc(string language = "zh-TW")
    {
        var loc = Localizer.Load(Path.Combine(AppContext.BaseDirectory, "lang"));
        loc.Language = language;
        return loc;
    }
}

internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("cfx-").FullName;
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public string Write(string name, string text)
    {
        System.IO.File.WriteAllText(File(name), text);
        return File(name);
    }
    public void Dispose() => Directory.Delete(Path, recursive: true);
}

internal sealed class FakeDialogs : IDialogs
{
    public List<string> Files { get; } = new();
    public GuideViewModel? Guide { get; private set; }
    public Action<GuideViewModel>? OnGuide { get; set; }
    public IDisposable ShowGuide(GuideViewModel guide)
    {
        Guide = guide;
        OnGuide?.Invoke(guide);
        return new MemoryStream();
    }
    public string? SavePath { get; set; }
    public bool Answer { get; set; } = true;
    public List<string> Confirms { get; } = new();
    public List<string> Errors { get; } = new();
    public List<string> Infos { get; } = new();

    public IReadOnlyList<string> OpenJsonFiles() => Files;
    public string? OpenJsonFile() => Files.FirstOrDefault();
    public string? SaveJsonFile(string suggestedName) => SavePath;
    public string? SaveTextFile(string suggestedName) => SavePath;
    public string? PickFolder(string current) => null;
    public Queue<string?> Passwords { get; } = new();
    public string? AskPassword(string message) => Passwords.Dequeue();
    public string? Copied { get; private set; }
    public void Copy(string text) => Copied = text;
    public bool Confirm(string message) { Confirms.Add(message); return Answer; }
    public void ShowError(string message) => Errors.Add(message);
    public void ShowInfo(string message) => Infos.Add(message);
}

/// <summary>
/// 模擬 WPF 的 UI 執行緒：回報進度時一次只執行一個，而且保持順序。
/// 沒有它，Progress 會在多個執行緒同時修改 ObservableCollection，讓測試程式當掉。
/// </summary>
internal sealed class SerialContext : SynchronizationContext
{
    private readonly object _gate = new();

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_gate)
        {
            // 和 WPF 一樣，await 之後的程式仍要看得到同一個 context
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                d(state);
            }
            finally
            {
                SetSynchronizationContext(previous);
            }
        }
    }
}
