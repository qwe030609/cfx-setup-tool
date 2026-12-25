using CfxSetup.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CfxSetup.Tests;

public class CoreTests
{
    private static readonly SieConfig Sie = TestData.Sie(("L01", "192.0.2.10"), ("L02", "192.0.2.11"));

    private static string[] Codes(ConfigItem item, params ConfigItem[] others) =>
        ConfigBatch.Validate(item, others.Prepend(item).ToList()).Select(i => i.Code).ToArray();

    [Theory]
    [InlineData("amqp://HOST000001:30100", "HOST000001", 30100)]
    [InlineData("amqp://192.0.2.10:30031", "192.0.2.10", 30031)]
    public void Endpoint_解析主機與埠號(string text, string host, int port)
    {
        var endpoint = AmqpEndpoint.Parse(text)!;
        Assert.Equal((host, port), (endpoint.Host, endpoint.Port));
        Assert.Equal(text, endpoint.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("HOST:30100")]
    [InlineData("http://HOST:30100")]
    [InlineData("amqp://HOST")]
    [InlineData("amqp://HOST:0")]
    [InlineData("amqp://HOST:65536")]
    [InlineData("amqp://HOST:30100/path")]
    [InlineData("amqp://HOST:30100\n")]
    [InlineData("amqp://HO ST:30100")]
    public void Endpoint_拒絕錯誤格式(string? text) => Assert.Null(AmqpEndpoint.Parse(text));

    [Theory]
    [InlineData("Auto Coating machine", MachineTypes.RtmCoating)]
    [InlineData("auto insertion machine ", MachineTypes.AutoInsertion)]
    [InlineData("Auto 3D Soldering AOI Machine", MachineTypes.Aoi3D)]
    [InlineData("Auto UV Machine", MachineTypes.AutoUv)]
    [InlineData("Auto UVX Machine", "AUTO_UVX")]
    [InlineData("Auto coating AOI machine", "AUTO_COATING_AOI")]
    [InlineData(" ERSA  Soldering-Machine ", "ERSA_SOLDERING")]
    [InlineData("../a\\b", "A_B")]
    [InlineData("自動機台", null)]
    [InlineData("", null)]
    [InlineData("Auto Burn-in Machine", "AUTO_BURN_IN")]
    public void 依alias判斷機台類型(string alias, string? expected) => Assert.Equal(expected, MachineTypes.FromAlias(alias));

    [Fact]
    public void 正常檔案沒有任何問題()
    {
        var item = TestData.Item(Sie);
        Assert.Empty(Codes(item));
        Assert.Equal("OT00000001", item.Device.EquipmentId);
        Assert.Equal("192.0.2.10", item.Sie!.SieIp);
    }

    [Fact]
    public void 輸出只多出cfxSetup_其他值與順序不變()
    {
        string source = TestData.Json();
        var text = DeviceFile.Parse("/in/a.json", source).ToJson(MachineTypes.RtmCoating, new AmqpEndpoint("192.0.2.10", 30031));

        var settings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Decimal };
        var before = JsonConvert.DeserializeObject<JObject>(source, settings)!;
        var after = JsonConvert.DeserializeObject<JObject>(text, settings)!;
        Assert.Equal(before.Properties().Select(p => p.Name).Append("cfxSetup"), after.Properties().Select(p => p.Name));
        Assert.Equal("amqp://192.0.2.10:30031", (string?)after["cfxSetup"]!["sieRemoteUrl"]);
        Assert.Equal("RTM_COATING", (string?)after["cfxSetup"]!["machineType"]);
        Assert.Contains("\"ratio\": 1.10", text);
        Assert.Contains("ภาษาไทย", text);
        after.Remove("cfxSetup");
        Assert.Equal(before.ToString(), after.ToString());
    }

    [Fact]
    public void 重新產生時取代舊的cfxSetup()
    {
        string first = DeviceFile.Parse("/a.json", TestData.Json()).ToJson("AOI_3D", new AmqpEndpoint("192.0.2.1", 1));
        string second = DeviceFile.Parse("/a.json", first).ToJson("RTM_COATING", new AmqpEndpoint("192.0.2.2", 2));
        Assert.DoesNotContain("AOI_3D", second);
        Assert.Single(JObject.Parse(second).Properties(), p => p.Name == "cfxSetup");
    }

    [Fact]
    public void 檢查_各種錯誤()
    {
        Assert.Equal(new[] { "E-103" }, Codes(TestData.Item(Sie, name: "CFX.X00.OT99999999")));
        Assert.Equal(new[] { "E-105" }, Codes(TestData.Item(Sie, uri: "HOST:30100")));
        Assert.Empty(Codes(TestData.Item(Sie, alias: "Auto Burn-in Machine")));   // 沒見過的機台也能直接輸出
        var noAlias = TestData.Item(Sie, alias: "");
        Assert.Equal("TYPE_OT0000", noAlias.MachineType);
        noAlias.MachineType = null;
        Assert.Equal(new[] { "E-106" }, Codes(noAlias));
        Assert.Equal(new[] { "E-107" }, Codes(TestData.Item(Sie, line: "L99")));
        Assert.Equal(new[] { "E-104" }, Codes(TestData.Item(Sie, "OT1/../../x", host: "HOSTA")));
    }

    [Fact]
    public void 檢查_選擇不同線體只是警告()
    {
        var item = TestData.Item(Sie);
        item.Sie = Sie.Find("L02");
        var issue = Assert.Single(ConfigBatch.Validate(item, new[] { item }));
        Assert.Equal((Severity.Warning, "W-201"), (issue.Severity, issue.Code));
    }

    [Fact]
    public void 檢查_整批重複()
    {
        var a = TestData.Item(Sie, "OT00000001", host: "HOSTA");
        Assert.Equal(new[] { "E-108" }, Codes(a, TestData.Item(Sie, "OT00000001", host: "HOSTB")));
        Assert.Equal(new[] { "E-109" }, Codes(a, TestData.Item(Sie, "OT00000002", host: "hosta")));
        Assert.Empty(Codes(a, TestData.Item(Sie, "OT00000002", host: "HOSTB")));
    }

    [Theory]
    [InlineData("not json", "E-101")]
    [InlineData("[]", "E-101")]
    [InlineData("{} trailing", "E-101")]
    [InlineData("{\"a\":1,\"a\":2}", "E-101")]
    [InlineData("{}", "E-102")]
    [InlineData("{\"device\":{\"name\":\"PLC.X00.OT00000001\"}}", "E-112")]
    [InlineData("{\"device\":{\"name\":\"X\"},\"syncConfig\":{\"protocol\":\"PLC\"}}", "E-112")]
    public void 讀檔失敗會說明原因(string text, string code) =>
        Assert.Equal(code, Assert.Throws<CfxFileException>(() => DeviceFile.Parse("/a.json", text)).Issue.Code);

    [Fact]
    public void 任何一台有錯誤就完全不輸出()
    {
        using var folder = new TempFolder();
        var batch = new[] { TestData.Item(Sie), TestData.Item(Sie, "OT00000002", line: "L99") };
        Assert.Throws<CfxFileException>(() => ConfigBatch.Write(batch, Sie, folder.Path));
        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void 不檢查原始檔名_輸出以設備代號命名()
    {
        using var folder = new TempFolder();
        var batch = new[] { "OT00000001", "OT00000002" }
            .Select(id => new ConfigItem(DeviceFile.Parse($"/in/{id}/下載 (1).json", TestData.Json(id)), Sie)).ToList();
        Assert.All(batch, i => Assert.Empty(ConfigBatch.Validate(i, batch)));
        ConfigBatch.Write(batch, Sie, folder.Path);
        Assert.Equal(new[] { "CFX.X00.OT00000001.json", "CFX.X00.OT00000002.json" },
            Directory.GetFiles(folder.Path).Select(f => Path.GetFileName(f)).Order());
    }

    [Fact]
    public void 可輸出到原始資料夾_內容完整保留()
    {
        using var folder = new TempFolder();
        string path = folder.Write("CFX.X00.OT00000001.json", TestData.Json());
        var batch = new[] { new ConfigItem(DeviceFile.Load(path), Sie) };
        Assert.Equal(new[] { path }, ConfigBatch.Write(batch, Sie, folder.Path));
        var after = JObject.Parse(File.ReadAllText(path));
        Assert.NotNull(after["cfxSetup"]);
        after.Remove("cfxSetup");
        Assert.Equal(JObject.Parse(TestData.Json()).ToString(), after.ToString());
    }

    [Fact]
    public void 範本_自動替換所有相關欄位_其他不變()
    {
        string json = """
        {"device":{"id":"old","name":"CFX.X00.OT00330001","description":"4 , H1 , NA , A003300901 , OT00330001 , H13","additionalProps":{"alias":"A","handle":"CFX.X00.OT00330001",
        "equipment_model":"A003300901","icon_url":"OT00330001.png","index":"4","line_name":"H1"}},"syncConfig":{"protocol":"CFX-ENDPOINT","cfxEndpoint":{"handle":"CFX.X00.OT00330001",
        "networkUri":"amqp://PC1:30100"}},"lastSynchronized":5,"modified":6,"cfxSetup":{"schemaVersion":1}}
        """;
        var template = DeviceFile.Parse("/t.json", json);
        // 新設備編號與範本的部分文字重疊，也不會重複替換
        var result = DeviceTemplate.Create(template, new DeviceIdentity("OT00330002", "PC1", "H1-NEW"), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var text = result.Device.ToJson("AUTO_INSERTION", new AmqpEndpoint("192.0.2.1", 30031));
        var after = JObject.Parse(text);
        Assert.Equal("CFX.X00.OT00330002", (string?)after["device"]!["name"]);
        Assert.Equal("4 , PC1 , NA , A003300901 , OT00330002 , H13", (string?)after["device"]!["description"]);
        Assert.Equal("OT00330002.png", (string?)after["device"]!["additionalProps"]!["icon_url"]);
        Assert.Equal("A003300901", (string?)after["device"]!["additionalProps"]!["equipment_model"]);
        Assert.Equal("amqp://H1-NEW:30100", result.Device.NetworkUri);
        Assert.Equal((0L, 1767225600000L), ((long)after["lastSynchronized"]!, (long)after["modified"]!));
        Assert.Equal("CFX.X00.OT00330001", (string?)after["cfxSetup"]!["createdFrom"]);
        Assert.NotEqual("old", (string?)after["device"]!["id"]);
        Assert.Equal(10, result.Changes.Count);
        Assert.Equal("CFX.X00.OT00330001", DeviceFile.Parse("/x.json", text).CreatedFrom);
        Assert.Equal("CFX.X00.OT00330001", template.Handle);   // 範本本身不受影響
        Assert.True(DeviceTemplate.SameKind(template, "OT00339999"));
        Assert.False(DeviceTemplate.SameKind(template, "OT00380001"));
    }

    [Theory]
    [InlineData(" ot00000001 ", "OT00000001")]
    [InlineData("CFX.A00.OT00000001", "OT00000001")]
    [InlineData("OT0000001", null)]
    [InlineData("", null)]
    public void 設備編號格式(string text, string? expected) => Assert.Equal(expected, DeviceIdentity.ParseEquipmentId(text));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void 存檔_不能取代檔案時改為覆寫(bool denied)
    {
        using var folder = new TempFolder();
        string path = folder.Write("a.json", "old content that is longer");
        JsonText.WriteFile(path, "new", (_, _) => throw (denied ? new UnauthorizedAccessException() : new IOException()));
        Assert.Equal("new", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
        JsonText.WriteFile(path, "again");
        Assert.Equal("again", File.ReadAllText(path));
    }

    [Fact]
    public void Sie_存檔後可讀回相同內容()
    {
        using var folder = new TempFolder();
        Sie.Save(folder.File("s.json"));
        var loaded = SieConfig.Load(folder.File("s.json"));
        Assert.Equal((Sie.Site, Sie.Port), (loaded.Site, loaded.Port));
        Assert.Equal(Sie.Lines.Select(l => l.ToString()), loaded.Lines.Select(l => l.ToString()));
    }

    [Theory]
    [InlineData("""{"schemaVersion":2,"lines":[{"line":"L1","sieIp":"192.0.2.1"}]}""", "schemaVersion")]
    [InlineData("""{"schemaVersion":1,"lines":[]}""", "lines")]
    [InlineData("""{"schemaVersion":1,"defaultPort":70000,"lines":[{"line":"L1","sieIp":"192.0.2.1"}]}""", "defaultPort")]
    [InlineData("""{"schemaVersion":1,"lines":[{"line":"","sieIp":"192.0.2.1"}]}""", "lines[0].line")]
    [InlineData("""{"schemaVersion":1,"lines":[{"line":"L1","sieIp":"192.0.2"}]}""", "lines[0].sieIp")]
    [InlineData("""{"schemaVersion":1,"lines":[{"line":"L1","sieIp":"192.0.2.1"},{"line":"l1","sieIp":"192.0.2.2"}]}""", "lines[1].line = l1")]
    [InlineData("""{"schemaVersion":1,"lines":["L1"]}""", "lines[0].line")]
    public void Sie_指出錯誤位置(string text, string where)
    {
        var issue = Assert.Throws<CfxFileException>(() => SieConfig.Parse(text, "s.json")).Issue;
        Assert.Equal(("E-111", where), (issue.Code, issue.Args[1]));
    }

    [Theory]
    [InlineData("192.0.2.1", true)]
    [InlineData("10.1", false)]
    [InlineData("192.0.2.256", false)]
    [InlineData("192.0.2.01", false)]
    [InlineData("::1", false)]
    public void Ip格式(string ip, bool valid) => Assert.Equal(valid, SieConfig.IsValidIp(ip));

    [Fact]
    public void Sie_合併_新增變更保留()
    {
        var current = TestData.Sie(("L01", "192.0.2.1"), ("L02", "192.0.2.2"), ("L03", "192.0.2.3"));
        var incoming = TestData.Sie(("L02", "192.0.2.2"), ("L03", "192.0.2.33"), ("L04", "192.0.2.4"));
        var changes = SieMerge.Preview(current, incoming);
        Assert.Equal(new[] { "Update L03", "Add L04", "Keep L01" }, changes.Select(c => $"{c.Kind} {c.Line}"));

        var all = SieMerge.Apply(current, incoming, changes);
        Assert.Equal(new[] { "L01  192.0.2.1", "L02  192.0.2.2", "L03  192.0.2.33", "L04  192.0.2.4" }, all.Lines.Select(l => l.ToString()));

        var addOnly = SieMerge.Apply(current, incoming, changes.Where(c => c.Kind == SieChangeKind.Add));
        Assert.Equal("192.0.2.3", addOnly.Find("L03")!.SieIp);
    }

    [Fact]
    public void 範例檔可以直接使用()
    {
        string samples = Path.Combine(AppContext.BaseDirectory, "samples");
        var sie = SieConfig.Load(Path.Combine(samples, "sie_config.sample.json"));
        Assert.Empty(Codes(new ConfigItem(DeviceFile.Load(Path.Combine(samples, "CFX.X00.OT00000001.json")), sie)));
    }
}
