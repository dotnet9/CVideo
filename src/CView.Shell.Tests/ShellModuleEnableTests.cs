using CVideo.Infrastructure.Platform;
using CVideo.Shell.Product;
using CVideo.Shell.ViewModels;

using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>产品恒开模块:旧版本/跨产品迁移的脏设置(不含恒开键)不得关掉产品本体模块。</summary>
public sealed class ShellModuleEnableTests : IDisposable
{
    private readonly string _dir;
    private readonly SettingsStore _settings;

    public ShellModuleEnableTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"cvideo-shellmod-{Guid.NewGuid():N}");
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
    public void DirtySettings_CannotTurnOffAlwaysModules()
    {
        // 脏设置(旧产品迁移:gallery/cloud/tv/cinema,无 music/ai)
        _settings.Save(new AppSettings(LastLibraryPath: null,
            EnabledModules: ["gallery", "cloud", "tv", "cinema"]));

        var vm = new ShellViewModel(Product(), sessionFactory: null!,
            playerFactory: () => null!, settings: _settings);
        vm.LoadAppSettings();

        Assert.True(vm.IsModuleEnabled("music")); // 产品本体恒开
        Assert.True(vm.IsModuleEnabled("ai")); // 恒开的助手
        Assert.True(vm.IsModuleEnabled("gallery")); // 用户开关仍然生效
        Assert.False(vm.IsModuleEnabled("netcinema")); // 未开模块保持关闭
    }

    [Fact]
    public void EmptySettings_DefaultsToAllModules()
    {
        var vm = new ShellViewModel(Product(), sessionFactory: null!,
            playerFactory: () => null!, settings: _settings);
        vm.LoadAppSettings();

        Assert.True(vm.IsModuleEnabled("music"));
        Assert.True(vm.IsModuleEnabled("gallery"));
    }
}
