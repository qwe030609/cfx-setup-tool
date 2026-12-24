using CfxSetup.Core;
using CfxSetup.ViewModels;

namespace CfxSetup.Tests;

public class AccessTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly SieStore _store;
    private string PasswordFile => _folder.File("t1b_password.json");

    public AccessTests()
    {
        _store = new SieStore(_folder.File("sie_config.json"));
        _store.Update(TestData.Sie(("L01", "192.0.2.10"), ("L02", "192.0.2.11")));
    }

    public void Dispose() => _folder.Dispose();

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

    /// <summary>等同重新開啟工具。</summary>
    private MainViewModel Start()
    {
        var loc = TestData.Loc();
        var access = new AccessControl(PasswordFile);
        var recipes = new RecipeStore(_folder.File("recipes"));
        var machine = new FakeMachine();
        return new MainViewModel(loc, new GenerateViewModel(_store, _dialogs, loc), new SieLinesViewModel(_store, _dialogs, loc, "me", access),
            new RunViewModel(recipes, machine, new FakeHost(), _dialogs, loc, () => new[] { "HOST" }, new[] { _folder.File("logs") }),
            new TemplateViewModel(_store, _dialogs, loc, "HOST"), new BuilderViewModel(new NoScanner(), machine, recipes, _dialogs, loc), new ScanViewModel(new NoScanner(), _dialogs, loc), _dialogs, access);
    }

    private void SetPassword(MainViewModel main, params string?[] answers)
    {
        foreach (var answer in answers)
            _dialogs.Passwords.Enqueue(answer);
        main.PasswordCommand.Execute();
    }

    [Fact]
    public void 第一次開啟為T1B模式_設定密碼後預設AE模式()
    {
        var main = Start();
        Assert.True(main.IsT1B);
        Assert.NotEqual("", main.PasswordHint);
        Assert.False(main.LogoutCommand.CanExecute());
        SetPassword(main, "secret1", "secret1");
        Assert.True(main.IsT1B);
        Assert.Equal("", main.PasswordHint);
        Assert.DoesNotContain("secret1", File.ReadAllText(PasswordFile));

        var next = Start();
        Assert.False(next.IsT1B);
        Assert.True(next.IsRunPage);
    }

    [Fact]
    public void AE模式_不能發佈修改匯入_但可查看複製()
    {
        SetPassword(Start(), "secret1", "secret1");
        var main = Start();
        main.IsSiePage = true;
        var sie = main.SieLines;
        Assert.Equal(2, sie.Lines.Count);
        sie.SelectedLine = sie.Lines[0];
        sie.NewLine = "L09";
        sie.NewIp = "192.0.2.9";
        Assert.All(new[] { sie.PublishCommand, sie.UnlockCommand, sie.AddCommand, sie.EditCommand, sie.DeleteCommand, sie.SaveLineCommand, sie.ImportCommand, sie.ApplyCommand },
            c => Assert.False(c.CanExecute()));
        sie.PublishCommand.Execute();   // 直接呼叫也不會執行
        Assert.False(_store.IsLocked);
        Assert.True(sie.CopyIpCommand.CanExecute());

        main.IsGeneratePage = main.IsTemplatePage = main.IsBuilderPage = main.IsScanPage = true;
        Assert.True(main.IsSiePage);   // 其他頁面無法進入
    }

    [Fact]
    public void 登入登出()
    {
        SetPassword(Start(), "secret1", "secret1");
        var main = Start();
        _dialogs.Passwords.Enqueue("wrong");
        main.LoginCommand.Execute();
        Assert.False(main.IsT1B);
        Assert.Single(_dialogs.Errors);
        _dialogs.Passwords.Enqueue("secret1");
        main.LoginCommand.Execute();
        Assert.True(main.IsT1B);

        main.IsSiePage = true;
        main.SieLines.SelectedLine = main.SieLines.Lines[0];
        main.SieLines.EditCommand.Execute();
        main.LogoutCommand.Execute();
        Assert.False(main.SieLines.IsEditing);
        Assert.False(main.SieLines.CanEdit);
    }

    [Fact]
    public void 設定密碼_太短或不一致時不儲存()
    {
        var main = Start();
        SetPassword(main, "abc");
        SetPassword(main, "secret1", "secret2");
        SetPassword(main, "secret1", null);
        Assert.Equal(2, _dialogs.Errors.Count);
        Assert.False(File.Exists(PasswordFile));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"iterations\":\"x\",\"salt\":\"!\",\"hash\":1}")]
    public void 密碼檔損毀時不會放行(string content)
    {
        File.WriteAllText(PasswordFile, content);
        var access = new AccessControl(PasswordFile);
        Assert.False(access.IsT1B);
        Assert.False(access.Login(""));
        Assert.False(access.Login("secret1"));
        Assert.Throws<InvalidOperationException>(() => access.SetPassword("secret1"));
    }
}
