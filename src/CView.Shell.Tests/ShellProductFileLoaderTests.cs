using CVideo.Shell.Product;

using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>
/// 产品配置加载语义:内置缺省 → 用户目录可覆盖(优先读用户版);两边都缺抛异常;
/// FromJson/ToJson 往返不丢字段。名字/配色/端口的唯一权威源是 product.json(单源化机制)。
/// </summary>
public sealed class ShellProductFileLoaderTests : IDisposable
{
    private readonly string _userDataDir = Path.Combine(Path.GetTempPath(), "cvideo-shell-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_userDataDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void FromJsonToJson_RoundTrips()
    {
        const string json = """
            {
              "id": "cvideoer",
              "brand": "CVideoer",
              "chineseName": "相纸",
              "windowTitle": "本地优先的相册",
              "welcomeTagline": "照片，像印在纸上一样留着",
              "welcomeOpenLabel": "打开图库",
              "welcomeCreateLabel": "新建图库",
              "welcomeHint": "提示",
              "wizardHeadline": "标题",
              "defaultModule": "gallery",
              "alwaysModules": ["gallery"],
              "optionalModules": ["ai"],
              "accentHex": "#17A88F",
              "defaultAppearance": "dark",
              "defaultAiApproval": "highrisk",
              "defaultMcpPort": 17900,
              "recommendedModelId": "cvideo-qwen3vl:4b",
              "wizardLabels": [{ "key": "tv", "label": "电视" }]
            }
            """;

        var product = ShellProductFileLoader.FromJson(json);
        Assert.Equal("cvideoer", product.Id);
        Assert.Equal("相纸", product.ChineseName);
        Assert.Equal(17900, product.DefaultMcpPort);

        var roundTrip = ShellProductFileLoader.FromJson(ShellProductFileLoader.ToJson(product));
        Assert.Equal(product.Id, roundTrip.Id);
        Assert.Equal(product.ChineseName, roundTrip.ChineseName);
        Assert.Equal(product.DefaultMcpPort, roundTrip.DefaultMcpPort);
        Assert.Equal(product.AccentHex, roundTrip.AccentHex);
        Assert.Equal("dark", product.DefaultAppearance);
        Assert.Equal("dark", roundTrip.DefaultAppearance);
        Assert.Equal("highrisk", product.DefaultAiApproval);
        Assert.Equal("highrisk", roundTrip.DefaultAiApproval);
        Assert.Equal(product.WizardLabels.Count, roundTrip.WizardLabels.Count);
    }

    [Fact]
    public void FromJson_WithoutDefaultAppearance_DefaultsToLight()
    {
        var product = ShellProductFileLoader.FromJson("""{ "id": "cvideoer", "accentHex": "#17A88F" }""");

        Assert.Equal("light", product.DefaultAppearance);
    }

    [Fact]
    public void FromJson_WithoutDefaultAiApproval_DefaultsToEach()
    {
        var product = ShellProductFileLoader.FromJson("""{ "id": "cvideoer", "accentHex": "#17A88F" }""");

        Assert.Equal("each", product.DefaultAiApproval); // 另外两个产品没声明:行为不变
    }

    [Fact]
    public void Load_WelcomeCases_MappedToProduct()
    {
        Directory.CreateDirectory(_userDataDir);
        var embedded = Path.Combine(_userDataDir, "embedded-welcome.json");
        File.WriteAllText(embedded, """
            { "id": "cvideoer",
              "welcomeCases": [
                { "title": "体检我的图库", "detail": "模糊片/相似照片", "prompt": "给图库做一次体检",
                  "titleEn": "Check my library", "detailEn": "Blurry/similar", "promptEn": "Run a library checkup" },
                { "title": "搜一首歌", "detail": "曲目检索", "prompt": "搜一首歌" }
              ] }
            """);

        var product = ShellProductFileLoader.Load(embedded, _userDataDir, "cvideoer");

        Assert.Equal(2, product.WelcomeCases.Count);
        Assert.Equal("体检我的图库", product.WelcomeCases[0].Title);
        Assert.Equal("给图库做一次体检", product.WelcomeCases[0].Prompt);
        Assert.Equal("Check my library", product.WelcomeCases[0].TitleEn);
        Assert.Equal(string.Empty, product.WelcomeCases[1].TitleEn);
    }

    [Fact]
    public void Load_MissingBothFiles_Throws()
    {
        var embedded = Path.Combine(_userDataDir, "no-such.json");
        Assert.Throws<FileNotFoundException>(
            () => ShellProductFileLoader.Load(embedded, _userDataDir, "cvideoer"));
    }

    [Fact]
    public void Load_EmbeddedExists_CopiesToUserDirectoryOnce()
    {
        Directory.CreateDirectory(_userDataDir);
        var embedded = Path.Combine(_userDataDir, "embedded-product.json");
        File.WriteAllText(embedded, """{ "id": "cvideoer", "brand": "CVideoer", "chineseName": "相纸" }""");

        var first = ShellProductFileLoader.Load(embedded, _userDataDir, "cvideoer");
        Assert.Equal("相纸", first.ChineseName);

        var userCopy = Path.Combine(_userDataDir, "product.cvideoer.json");
        Assert.True(File.Exists(userCopy), "首载应把内置版复制到用户目录");

        // 用户改了覆盖版:此后以用户版为准(更新不覆盖用户编辑)。
        File.WriteAllText(userCopy, """{ "id": "cvideoer", "brand": "CVideoer", "chineseName": "自定义名" }""");
        var second = ShellProductFileLoader.Load(embedded, _userDataDir, "cvideoer");
        Assert.Equal("自定义名", second.ChineseName);
    }
}
