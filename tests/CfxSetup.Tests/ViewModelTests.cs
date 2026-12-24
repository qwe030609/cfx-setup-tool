using System.Reflection;
using System.Text.RegularExpressions;
using CfxSetup.Core;
using CfxSetup.ViewModels;
using Newtonsoft.Json;

namespace CfxSetup.Tests;

public class ViewModelTests : IDisposable
{
    private readonly TempFolder _in = new();
    private readonly TempFolder _out = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly Localizer _loc = TestData.Loc();
    private readonly SieStore _store;
    private readonly GenerateViewModel _generate;
    private readonly SieLinesViewModel _sie;

    public ViewModelTests()
    {
        _store = new SieStore(_out.File("sie_config.json"));
        _store.Update(TestData.Sie(("L01", "192.0.2.10"), ("L02", "192.0.2.11")));
        _generate = new GenerateViewModel(_store, _dialogs, _loc) { OutputFolder = _out.File("result") };
        _sie = new SieLinesViewModel(_store, _dialogs, _loc);
    }

    public void Dispose()
    {
        _in.Dispose();
        _out.Dispose();
    }

    private string Device(string id, string line = "L01", string alias = "Auto Coating machine") =>
        _in.Write($"CFX.X00.{id}.json", TestData.Json(id, line, alias));

    [Fact]
    public void 批次產生()
    {
        _dialogs.Files.AddRange(new[] { Device("OT00000001"), Device("OT00000002", "L02", "Auto Insertion Machine") });
        _generate.AddCommand.Execute();
        Assert.True(_generate.GenerateCommand.CanExecute());
        GeneratedEventArgs? generated = null;
        _generate.Generated += (_, e) => generated = e;
        _generate.GenerateCommand.Execute();

        Assert.Empty(_dialogs.Errors);
        Assert.Equal(2, generated!.Files.Count);
        Assert.Contains("amqp://192.0.2.11:30031", File.ReadAllText(_out.File("result/CFX.X00.OT00000002.json")));
        Assert.Equal(2, Directory.GetFiles(_out.File("result")).Length);   // 沒有殘留暫存檔
    }

    [Fact]
    public void 有錯誤時停用並說明原因_修正後恢復()
    {
        Assert.NotEqual("", _generate.BlockReason);
        _generate.AddFiles(new[] { Device("OT00000001", "L99") });
        Assert.False(_generate.GenerateCommand.CanExecute());
        Assert.Contains("1", _generate.BlockReason);

        _generate.Rows[0].Sie = _store.Current.Find("L02");
        Assert.True(_generate.GenerateCommand.CanExecute());
        Assert.True(_generate.Rows[0].HasWarning);
        Assert.Equal("", _generate.BlockReason);
    }

    [Fact]
    public void 警告需確認_取消就不輸出()
    {
        _generate.AddFiles(new[] { Device("OT00000001") });
        _generate.Rows[0].Sie = _store.Current.Find("L02");
        _dialogs.Answer = false;
        _generate.GenerateCommand.Execute();
        Assert.Single(_dialogs.Confirms);
        Assert.False(Directory.Exists(_out.File("result")));
    }

    [Fact]
    public void 覆蓋既有檔案需確認()
    {
        _generate.AddFiles(new[] { Device("OT00000001") });
        _generate.GenerateCommand.Execute();
        string path = _out.File("result/CFX.X00.OT00000001.json");
        File.WriteAllText(path, "keep");
        _dialogs.Answer = false;
        _generate.GenerateCommand.Execute();
        Assert.Equal("keep", File.ReadAllText(path));
    }

    [Fact]
    public void 壞檔不影響其他檔案_同一檔案不重複加入()
    {
        string good = Device("OT00000001");
        _generate.AddFiles(new[] { _in.Write("bad.json", "oops"), good, good });
        Assert.Single(_generate.Rows);
        Assert.Contains("E-101", Assert.Single(_dialogs.Errors));
    }

    [Fact]
    public void 移除重複檔案後錯誤消失()
    {
        using var other = new TempFolder();
        _generate.AddFiles(new[] { Device("OT00000001"), other.Write("CFX.X00.OT00000001.json", TestData.Json()) });
        Assert.Equal(2, _generate.ErrorCount);
        _generate.Selected = _generate.Rows[1];
        _generate.RemoveCommand.Execute();
        Assert.Equal(0, _generate.ErrorCount);
    }

    [Fact]
    public void 更新SIE後_清單自動帶入新線體與新IP()
    {
        _generate.AddFiles(new[] { Device("OT00000001"), Device("OT00000002", "L09") });
        Assert.Equal(1, _generate.ErrorCount);
        // 模擬 WPF：下拉清單來源改變時會把選取項目寫回 null
        _generate.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GenerateViewModel.SieOptions))
                foreach (var row in _generate.Rows) row.Sie = null;
        };
        _store.Update(TestData.Sie(("L01", "192.0.2.77"), ("L09", "192.0.2.9")));
        Assert.Equal(0, _generate.ErrorCount);
        Assert.Equal("amqp://192.0.2.77:30031", _generate.Rows[0].SieUrl);
        Assert.Equal("L09", _generate.Rows[1].Sie!.Line);
    }

    [Fact]
    public void 匯入SIE_預覽後才套用_並備份舊檔()
    {
        TestData.Sie(("L01", "192.0.2.99"), ("L03", "192.0.2.12")).Save(_in.File("new.json"));
        _dialogs.Files.Add(_in.File("new.json"));
        _sie.ImportCommand.Execute();
        Assert.True(_sie.IsPreviewing);
        Assert.Equal("192.0.2.10", _store.Current.Find("L01")!.SieIp);

        _sie.Changes.Single(c => c.Line == "L01").IsSelected = false;
        _sie.ApplyCommand.Execute();
        Assert.False(_sie.IsPreviewing);
        Assert.Equal(new[] { "L01  192.0.2.10", "L02  192.0.2.11", "L03  192.0.2.12" }, _sie.Lines.Select(l => l.ToString()));
        Assert.NotEmpty(Directory.GetFiles(_out.Path, "sie_config.*.bak.json"));

        var reloaded = new SieStore(_out.File("sie_config.json"));
        reloaded.Load();
        Assert.Equal(3, reloaded.Current.Lines.Count);
    }

    private string[] Lines => _sie.Lines.Select(l => l.ToString()).ToArray();

    private void Select(string line) => _sie.SelectedLine = _sie.Lines.Single(l => l.Line == line);

    [Fact]
    public void 右鍵複製()
    {
        Assert.False(_sie.CopyIpCommand.CanExecute());
        Select("L02");
        _sie.CopyLineCommand.Execute();
        Assert.Equal("L02", _dialogs.Copied);
        _sie.CopyIpCommand.Execute();
        Assert.Equal("192.0.2.11", _dialogs.Copied);
        _sie.CopyBothCommand.Execute();
        Assert.Equal("L02\t192.0.2.11", _dialogs.Copied);
    }

    [Fact]
    public void 雙擊修改_可改IP與名稱()
    {
        Select("L01");
        _sie.EditCommand.Execute();
        Assert.Equal(("L01", "192.0.2.10"), (_sie.NewLine, _sie.NewIp));
        Assert.Contains("L01", _sie.EditTitle);
        _sie.NewLine = "L10";
        _sie.NewIp = "192.0.2.50";
        _sie.SaveLineCommand.Execute();
        Assert.Equal(new[] { "L02  192.0.2.11", "L10  192.0.2.50" }, Lines);   // 是改名，不是多一條
        Assert.Null(_sie.Editing);
        Assert.Empty(_dialogs.Confirms);
    }

    [Fact]
    public void 修改途中按新增_會離開修改模式()
    {
        Select("L01");
        _sie.EditCommand.Execute();
        string editText = _sie.SaveText;
        _sie.AddCommand.Execute();
        Assert.False(_sie.IsEditing);
        Assert.NotEqual(editText, _sie.SaveText);
        Assert.Equal(("", ""), (_sie.NewLine, _sie.NewIp));
        _sie.NewLine = "L03";
        _sie.NewIp = "192.0.2.13";
        _sie.SaveLineCommand.Execute();
        Assert.Equal(new[] { "L01  192.0.2.10", "L02  192.0.2.11", "L03  192.0.2.13" }, Lines);
    }

    [Fact]
    public void 改名撞到其他線體時不覆蓋()
    {
        Select("L01");
        _sie.EditCommand.Execute();
        _sie.NewLine = "l02";
        _sie.SaveLineCommand.Execute();
        Assert.Single(_dialogs.Errors);
        Assert.Equal(new[] { "L01  192.0.2.10", "L02  192.0.2.11" }, Lines);
    }

    [Fact]
    public void 沒有改變時不產生新版本()
    {
        Select("L01");
        _sie.EditCommand.Execute();
        _sie.SaveLineCommand.Execute();
        Assert.Null(_sie.Editing);
        Assert.Empty(_sie.Versions);
    }

    [Fact]
    public void 刪除需確認_並可從版本還原_還原後也能再復原()
    {
        Select("L01");
        _dialogs.Answer = false;
        _sie.DeleteCommand.Execute();
        Assert.Equal(2, Lines.Length);
        _dialogs.Answer = true;
        _sie.DeleteCommand.Execute();
        Assert.Equal(new[] { "L02  192.0.2.11" }, Lines);

        _sie.SelectedVersion = Assert.Single(_sie.Versions);
        Assert.True(_sie.IsRestoring);
        Assert.Single(Lines);   // 只是預覽
        Assert.Equal((SieChangeKind.Add, "L01"), (_sie.Changes.Single().Change.Kind, _sie.Changes.Single().Line));
        _sie.ApplyCommand.Execute();
        Assert.Equal(new[] { "L01  192.0.2.10", "L02  192.0.2.11" }, Lines);
        Assert.False(_sie.IsPreviewing);

        Assert.Equal(2, _sie.Versions.Count);
        _sie.SelectedVersion = _sie.Versions[0];   // 還原之前的狀態
        Assert.Equal(SieChangeKind.Remove, _sie.Changes.Single().Change.Kind);
        _sie.ApplyCommand.Execute();
        Assert.Equal(new[] { "L02  192.0.2.11" }, Lines);
    }

    [Fact]
    public void 全部刪除後仍可重新載入與還原()
    {
        foreach (string line in new[] { "L01", "L02" })
        {
            Select(line);
            _sie.DeleteCommand.Execute();
        }
        Assert.Empty(_dialogs.Errors);
        Assert.Equal("", _sie.EmptyHint);   // 檔案存在，只是空的
        var reloaded = new SieStore(_out.File("sie_config.json"));
        reloaded.Load();
        Assert.Empty(reloaded.Current.Lines);
        Assert.Equal(2, reloaded.GetVersions().Count);
    }

    [Fact]
    public void 只保留最近三個版本_不刪除其他檔案()
    {
        string other = _out.Write("sie_config.mine.bak.json", "{}");
        for (int i = 1; i <= 6; i++)
            _store.Update(TestData.Sie(("L01", "192.0.2." + i)));
        Assert.Equal(new[] { "192.0.2.5", "192.0.2.4", "192.0.2.3" }, _store.GetVersions().Select(v => v.Config.Lines[0].SieIp));
        Assert.Equal(4, Directory.GetFiles(_out.Path, "sie_config.*.bak.json").Length);
        Assert.True(File.Exists(other));   // 檔名不是工具產生的格式
    }

    [Fact]
    public void 發佈後鎖定_不能修改刪除或合併匯入()
    {
        _sie.PublishCommand.Execute();
        Assert.True(_sie.IsLocked);
        Assert.Contains("R1", _sie.StatusText);
        Select("L01");
        _sie.NewLine = "L09";
        _sie.NewIp = "192.0.2.9";
        Assert.All(new[] { _sie.AddCommand, _sie.EditCommand, _sie.DeleteCommand, _sie.SaveLineCommand, _sie.PublishCommand }, c => Assert.False(c.CanExecute()));
        Assert.True(_sie.CopyIpCommand.CanExecute());

        TestData.Sie(("L07", "192.0.2.7")).Save(_in.File("draft.json"));
        _dialogs.Files.Add(_in.File("draft.json"));
        _sie.ImportCommand.Execute();
        Assert.Contains("E-114", Assert.Single(_dialogs.Errors));
        Assert.Throws<CfxFileException>(() => _store.Update(TestData.Sie(("L07", "192.0.2.7"))));
        Assert.Equal(2, Lines.Length);
    }

    [Fact]
    public void 解除鎖定修改後發佈為下一版_可切回舊版()
    {
        _sie.PublishCommand.Execute();
        _sie.UnlockCommand.Execute();
        Assert.Contains("R1", _sie.StatusText);
        for (int i = 1; i <= 6; i++)   // 多次修改會清掉舊的自動備份，但不影響發佈版
            _store.Update(_store.Current.With(new SieLine("L01", "192.0.2.10" + i)));
        _sie.PublishCommand.Execute();
        Assert.Equal(new[] { 2, 1 }, _store.GetReleases().Select(r => r.Release!.Version));
        Assert.Equal(2, _sie.Versions.Count);   // 鎖定時只列出發佈版

        _sie.SelectedVersion = _sie.Versions[1];
        _sie.ApplyCommand.Execute();
        Assert.Equal("192.0.2.10", _store.Current.Find("L01")!.SieIp);
        Assert.Equal(1, _store.Current.Release!.Version);

        var reloaded = new SieStore(_out.File("sie_config.json"));
        reloaded.Load();
        Assert.True(reloaded.IsLocked);
        _sie.UnlockCommand.Execute();
        Assert.Equal(3, _store.NextVersion);   // 不重複使用已發佈過的編號
    }

    [Fact]
    public void 匯入發佈版_整份採用並鎖定_即使目前已鎖定()
    {
        _sie.PublishCommand.Execute();
        var released = TestData.Sie(("L01", "192.0.2.10"), ("L08", "192.0.2.8")).AsRelease(new SieRelease(5, new DateTime(2026, 1, 2, 3, 4, 5), "me"));
        released.Save(_in.File("r5.json"));
        _dialogs.Files.Add(_in.File("r5.json"));
        _sie.ImportCommand.Execute();
        Assert.Equal(new[] { SieChangeKind.Add, SieChangeKind.Remove }, _sie.Changes.Select(c => c.Change.Kind));
        _sie.ApplyCommand.Execute();
        Assert.Empty(_dialogs.Errors);
        Assert.Equal(new[] { "L01  192.0.2.10", "L08  192.0.2.8" }, Lines);
        Assert.Equal((5, "me"), (_store.Current.Release!.Version, _store.Current.Release.By));
        Assert.Equal(released.Checksum(), _store.Current.Checksum());
    }

    [Fact]
    public void 發佈後手動改檔案會被發現()
    {
        _sie.PublishCommand.Execute();
        string path = _out.File("sie_config.json");
        string changed = File.ReadAllText(path).Replace("192.0.2.11", "192.0.2.99");
        File.WriteAllText(path, changed);
        var reloaded = new SieStore(path);
        reloaded.Load();
        Assert.True(reloaded.Current.IsTampered);
        Assert.False(reloaded.IsLocked);
        Assert.Equal(1, reloaded.Current.BasedOn);

        _dialogs.Files.Add(_in.Write("bad.json", changed));
        _sie.ImportCommand.Execute();
        Assert.Contains("E-113", Assert.Single(_dialogs.Errors));
        Assert.False(_sie.IsPreviewing);
    }

    [Fact]
    public void 只調整排版或順序不算修改()
    {
        _sie.PublishCommand.Execute();
        var json = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(_out.File("sie_config.json")));
        json["lines"] = new Newtonsoft.Json.Linq.JArray(json["lines"]!.Reverse());
        Assert.NotNull(SieConfig.Parse(json.ToString(Formatting.None), "x.json").Release);
    }

    [Fact]
    public void 取消還原預覽_清單不變()
    {
        Select("L01");
        _sie.DeleteCommand.Execute();
        _sie.SelectedVersion = _sie.Versions[0];
        _sie.CancelCommand.Execute();
        Assert.Null(_sie.SelectedVersion);
        Assert.False(_sie.IsRestoring);
        Assert.Single(Lines);
    }

    [Fact]
    public void 沒有SIE清單時說明檔案位置()
    {
        var store = new SieStore(_out.File("missing.json"));
        store.Load();
        var sie = new SieLinesViewModel(store, _dialogs, _loc);
        Assert.Contains(_out.File("missing.json"), sie.EmptyHint);
        Assert.Contains("SIE", new GenerateViewModel(store, _dialogs, _loc).BlockReason);
        Assert.Equal("", _sie.EmptyHint);
    }

    [Fact]
    public void 匯入相同內容_提示已是最新()
    {
        _store.Current.Save(_in.File("same.json"));
        _dialogs.Files.Add(_in.File("same.json"));
        _sie.ImportCommand.Execute();
        Assert.False(_sie.IsPreviewing);
        Assert.Single(_dialogs.Infos);
    }

    [Fact]
    public void 只有埠號改變時也會預覽並提醒()
    {
        new SieConfig("SITE-A", 40000, _store.Current.Lines).Save(_in.File("port.json"));
        _dialogs.Files.Add(_in.File("port.json"));
        _sie.ImportCommand.Execute();
        Assert.Contains("40000", _sie.PortNote);
        _sie.ApplyCommand.Execute();
        Assert.Equal(40000, _store.Current.Port);
    }

    [Fact]
    public void 手動修改線體()
    {
        _sie.NewLine = "L05";
        _sie.NewIp = "192.0.2";
        _sie.SaveLineCommand.Execute();
        Assert.Single(_dialogs.Errors);

        _sie.NewIp = "192.0.2.5";
        _sie.SaveLineCommand.Execute();
        Assert.Equal("192.0.2.5", _store.Current.Find("L05")!.SieIp);
        Assert.Empty(_dialogs.Confirms);

        _dialogs.Answer = false;
        _sie.NewLine = "L05";
        _sie.NewIp = "192.0.2.6";
        _sie.SaveLineCommand.Execute();
        Assert.Single(_dialogs.Confirms);
        Assert.Equal("192.0.2.5", _store.Current.Find("L05")!.SieIp);
    }

    [Fact]
    public void 切換語言_已顯示的訊息一起更新()
    {
        _generate.AddFiles(new[] { Device("OT00000001") });
        Assert.Equal("✓ 可輸出", _generate.Rows[0].StatusText);
        _loc.Language = "en";
        Assert.Equal("✓ Ready", _generate.Rows[0].StatusText);
    }

    [Fact]
    public void 語言檔_鍵值與參數一致_且涵蓋所有錯誤代碼與畫面()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "lang");
        Dictionary<string, string> Read(string name) =>
            JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(Path.Combine(folder, name)))!;
        var zh = Read("zh-TW.json");
        var en = Read("en.json");
        Assert.Equal(en.Keys.Order(), zh.Keys.Order());
        static string Holes(string s) => string.Join(",", Regex.Matches(s, @"\{\d\}").Select(m => m.Value).Distinct().Order());
        Assert.All(en, p => Assert.Equal(Holes(p.Value), Holes(zh[p.Key])));
        Assert.All(typeof(IssueCodes).GetFields(BindingFlags.Public | BindingFlags.Static),
            f => Assert.Contains((string)f.GetRawConstantValue()!, en.Keys));

        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src"));
        var used = Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs")) && !f.Contains("/obj/") && !f.Contains("\\obj\\"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"Loc\[""?(\w+)""?\]|Loc\.Format\(""(\w+)""").Select(m => m.Groups[1].Value + m.Groups[2].Value))
            .Concat(typeof(StepPlanner).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (string)f.GetRawConstantValue()!))
            .Where(k => k != "key" && !k.EndsWith("_")).Distinct().ToList();
        Assert.True(used.Count > 20);
        Assert.All(used, k => Assert.Contains(k, en.Keys));
    }
}
