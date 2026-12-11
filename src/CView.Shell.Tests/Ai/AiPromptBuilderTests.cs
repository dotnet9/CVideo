using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Platform;
using CVideo.Shell.ViewModels.Ai.Prompting;
using Xunit;

namespace CVideo.Shell.Tests.Ai;

/// <summary>系统提示词拼装:角色提示词在前,然后身份、能力边界、工具规则;没开模块就没有身份与边界两段。</summary>
public sealed class AiPromptBuilderTests : IDisposable
{
    private readonly string _dir;
    private readonly SettingsStore _settings;

    public AiPromptBuilderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"cvideo-aiprompt-{Guid.NewGuid():N}");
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

    private string Build(string? role, IReadOnlySet<AiToolModule>? modules)
    {
        _settings.Save(new AppSettings(LastLibraryPath: null) with { AiRolePrompt = role });
        return AiPromptBuilder.Build(_settings, modules);
    }

    [Fact]
    public void RolePrompt_ThenIdentityAndBoundary_ThenToolRules()
    {
        var prompt = Build("你是细致的影像管家", new HashSet<AiToolModule> { AiToolModule.Gallery });

        Assert.StartsWith("你是细致的影像管家\n你是图库模块的助手。", prompt);
        Assert.Contains("工具只覆盖已开启模块:图库;未开启模块的工具调用会被拒绝,不要尝试。", prompt);
        var boundary = prompt.IndexOf("工具只覆盖已开启模块", StringComparison.Ordinal);
        var rules = prompt.IndexOf("回答用中文", StringComparison.Ordinal);
        Assert.True(boundary >= 0 && rules > boundary); // 工具规则永远在最后
        Assert.Contains("ask_user", prompt[(rules..)]);
    }

    [Fact]
    public void EveryEnabledModule_IsNamed()
    {
        var prompt = Build(null, new HashSet<AiToolModule> { AiToolModule.Gallery, AiToolModule.Music });

        Assert.Contains("图库", prompt);
        Assert.Contains("音乐", prompt);
        Assert.Contains("模块的助手。工具只覆盖已开启模块:", prompt); // 身份紧挨着边界
    }

    [Fact]
    public void WithoutModules_ThereIsNoIdentityOrBoundary()
    {
        var rulesOnly = Build(null, null);

        Assert.StartsWith("回答用中文", rulesOnly);
        Assert.DoesNotContain("模块的助手", rulesOnly);
        Assert.Equal(rulesOnly, Build(null, new HashSet<AiToolModule>())); // 模块全部关掉(空集)也一样:两段都留空
    }

    [Fact]
    public void WithARoleButNoModules_TheRoleComesFirst_OnItsOwnLine()
    {
        var prompt = Build("  你是管家  ", null);

        Assert.Equal("你是管家\n" + Build(null, null), prompt); // 角色提示词去掉首尾空白
    }

    [Fact]
    public void UnknownModules_AreNamedByTheirNumber()
    {
        Assert.Equal("999", AiPromptBuilder.ModuleName((AiToolModule)999));
        Assert.Equal("影院", AiPromptBuilder.ModuleName(AiToolModule.Cinema));
    }
}
