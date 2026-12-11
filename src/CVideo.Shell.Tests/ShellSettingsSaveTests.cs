using CVideo.Infrastructure.Platform;
using CVideo.Shell.Product;
using CVideo.Shell.ViewModels;
using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>
/// 设置落盘只改壳层拥有的字段:保存通用设置不得把别的功能的偏好清回默认值。
/// (以前整体重建 AppSettings:保存一次,外观/音量/桌面歌词/角色提示词就丢一次。)
/// </summary>
public sealed class ShellSettingsSaveTests : IDisposable
{
    private readonly string _dir;
    private readonly SettingsStore _settings;

    public ShellSettingsSaveTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"cvideo-shellsave-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.cmusic.json"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static ShellProduct Product() => ShellProductFileLoader.FromJson("""
        {
          "id": "cmusic", "brand": "CMusic", "chineseName": "卡带",
          "windowTitle": "本地优先的音乐库", "welcomeTagline": "把声音，听清楚",
          "defaultModule": "music", "alwaysModules": ["music", "ai"],
          "optionalModules": [], "accentHex": "#E85570", "defaultMcpPort": 17910
        }
        """);

    [Fact]
    public void SaveAppSettings_KeepsOtherFeaturesPreferences()
    {
        _settings.Save(new AppSettings(LastLibraryPath: null) with
        {
            Appearance = "light",
            Volume = 0.35,
            DeskLyricsEnabled = true,
            DeskLyricsLocked = true,
            MusicPlayMode = "shuffle",
            WindowX = 12,
            WindowWidth = 1360,
        });
        var vm = new ShellViewModel(Product(), sessionFactory: null!, playerFactory: () => null!, settings: _settings);
        vm.LoadAppSettings();

        vm.SaveAppSettings();

        var saved = _settings.Load();
        Assert.Equal("light", saved.Appearance);
        Assert.Equal(0.35, saved.Volume);
        Assert.True(saved.DeskLyricsEnabled);
        Assert.True(saved.DeskLyricsLocked);
        Assert.Equal("shuffle", saved.MusicPlayMode);
        Assert.Equal(12, saved.WindowX);
        Assert.Equal(1360, saved.WindowWidth);
    }

    [Fact]
    public void SaveAppSettings_WritesRolePromptAndLanguage()
    {
        _settings.Save(new AppSettings(LastLibraryPath: null) with { AiRolePrompt = "旧的角色提示词", Language = "en-US" });
        var vm = new ShellViewModel(Product(), sessionFactory: null!, playerFactory: () => null!, settings: _settings);
        vm.LoadAppSettings(); // 语言与角色提示词读回界面状态
        Assert.Equal("旧的角色提示词", vm.AiRolePrompt);

        vm.AiRolePrompt = "  只聊音乐  ";
        vm.SaveAppSettings();

        var saved = _settings.Load();
        Assert.Equal("只聊音乐", saved.AiRolePrompt); // 以前:保存通用设置会把角色提示词清空
        Assert.Equal("en-US", saved.Language);
    }

    [Fact]
    public void AiApproval_StartsFromTheProductDefault_UntilTheUserPicks()
    {
        // 构造即产品默认(卡带清单声明的「高危询问」= 原型默认档),还没读设置文件
        var vm = new ShellViewModel(Product() with { DefaultAiApproval = "highrisk" },
            sessionFactory: null!, playerFactory: () => null!, settings: _settings);
        Assert.Equal("highrisk", vm.AiApprovalMode);

        vm.LoadAppSettings(); // 设置文件里没填档:仍是产品默认
        Assert.Equal("highrisk", vm.AiApprovalMode);

        _settings.Save(new AppSettings(LastLibraryPath: null) with { AiApprovalMode = "bogus" });
        vm.LoadAppSettings();
        Assert.Equal("highrisk", vm.AiApprovalMode); // 填了非法值 = 没填:仍是产品默认

        _settings.Save(new AppSettings(LastLibraryPath: null) with { AiApprovalMode = "each" });
        vm.LoadAppSettings();
        Assert.Equal("each", vm.AiApprovalMode); // 用户选过就以用户为准
    }
}
