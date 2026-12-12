using CVideo.Shell.ViewModels.Ai;
using Xunit;

namespace CVideo.Awaui.Integration.Tests;

/// <summary>无头宿主共享集合:全部集成测试用例共用一个开好库的夹具(xunit 顺序执行,状态安全)。</summary>
[CollectionDefinition(nameof(HeadlessCollection))]
public sealed class HeadlessCollection : ICollectionFixture<HeadlessHarness>
{
}

/// <summary>
/// 壳层集成:真实视图挂无头宿主,断言侧栏导航结构与模块切换联动。
/// 迁移回归面——Avalonia 时代由 Snaps 截图保证的"导航行渲染",这里以元素树断言进 dotnet test 门禁。
/// </summary>
[Collection(nameof(HeadlessCollection))]
public sealed class ShellIntegrationTests
{
    private readonly HeadlessHarness _harness;

    public ShellIntegrationTests(HeadlessHarness harness) => _harness = harness;

    [Fact]
    public void Sidebar_RendersSectionAndNavRows()
    {
        var sections = _harness.ElementsByClass("sb-section");
        var rows = _harness.ElementsByClass("sb-row");
        var sectionCount = _harness.Vm.NavItems.Count(n => n.IsSection);
        var rowCount = _harness.Vm.NavItems.Count(n => !n.IsSection);

        Assert.Equal(sectionCount, sections.Count);
        Assert.Equal(rowCount, rows.Count);
        Assert.True(rowCount >= 4, $"导航行过少:{rowCount}");
    }

    [Fact]
    public void Sidebar_Selection_FollowsModuleNavigation()
    {
        var vm = _harness.Vm;
        // UIRoot 线程亲和:导航后要 Pump 推帧,测试体必须全程留在夹具线程;
        // await 续延可能跳到线程池线程,RunFrame 的 VerifyAccess 会抛"owned by a different thread"。
        vm.NavigateToAsync("cinema").GetAwaiter().GetResult(); // 集合夹具状态共享:先显式回影院再断言联动
        _harness.Pump();
        Assert.True(vm.ShowCinema);

        vm.NavigateToAsync("tv").GetAwaiter().GetResult();
        _harness.Pump();

        var selected = vm.NavItems.Where(n => n.IsSelected).ToList();
        var item = Assert.Single(selected);
        Assert.Equal("tv", item.Module);
        Assert.True(vm.ShowTV);
        Assert.False(vm.ShowCinema);

        _harness.Pump();
        var rows = _harness.ElementsByClass("sb-row");
        Assert.Equal(vm.NavItems.Count(n => !n.IsSection), rows.Count);
    }

    [Fact]
    public void SettingsView_MountsWithAllSections()
    {
        // 同上:留在夹具线程,避免 await 续延跳线程后 Pump 触发 UIRoot 线程亲和异常。
        _harness.Vm.NavigateToAsync("settings").GetAwaiter().GetResult();
        _harness.Pump(60);

        // 设置四分区(外观/AI/本地模型/MCP)挂在同一个 st-root 下。
        Assert.True(_harness.ElementsByClass("st-root").Count >= 1, "设置页根未渲染");
        Assert.False(_harness.Vm.ShowTV);
        Assert.True(_harness.Vm.ShowSettings);
    }
}

/// <summary>AI 面板集成:挂载 + 未配置模型时的发送链路(错误卡回执,不依赖网络)。</summary>
[Collection(nameof(HeadlessCollection))]
public sealed class AiIntegrationTests
{
    private readonly HeadlessHarness _harness;

    public AiIntegrationTests(HeadlessHarness harness) => _harness = harness;

    [Fact]
    public void AiView_MountsAndSendWithErrorCard_WhenUnconfigured()
    {
        var ai = _harness.Vm.AiModule ?? throw new InvalidOperationException("AI 模块未构建");
        // 同上:留在夹具线程,避免 await 续延跳线程后 Pump 触发 UIRoot 线程亲和异常。
        _harness.Vm.NavigateToAsync("ai").GetAwaiter().GetResult();
        _harness.Pump(60);

        Assert.True(_harness.ElementsByClass("ai-root").Count >= 1, "AI 面板根未渲染");
        var before = ai.Messages.Count;

        ai.Input = "帮我找一部电影";
        ai.SendCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        _harness.Pump(60);

        Assert.True(ai.Messages.Count > before, "发送后未产生消息");
        Assert.Contains(ai.Messages, m => m.IsUser);
        // 未配置模型:短路的助手卡回执(NotConfigured),不走网络。
        Assert.Contains(ai.Messages, m => m.IsAssistant);
        Assert.False(ai.IsBusy);
    }

    [Fact]
    public void AiView_WelcomeCases_RenderAsCards()
    {
        // 自包含:自己导航,不依赖同类其他用例留下的挂载/消息状态(执行顺序无关)。
        _harness.Vm.NavigateToAsync("ai").GetAwaiter().GetResult();
        _harness.Pump(60);
        var ai = _harness.Vm.AiModule!;
        Assert.True(_harness.ElementsByClass("ai-root").Count >= 1, "AI 面板根未渲染");

        if (ai.ShowWelcome)
        {
            Assert.True(_harness.ElementsByClass("ai-case").Count >= ai.WelcomeCases.Count,
                "案例卡渲染不全");
        }
        else
        {
            // 对话已开始(同夹具的发送用例先行):退而验证消息行真实挂树。
            Assert.True(_harness.ElementsByClass("ai-userrow").Count + _harness.ElementsByClass("ai-row").Count > 0,
                "消息行未渲染");
        }
    }
}

/// <summary>无头渲染基本面:窗口出帧,宿主就绪。</summary>
[Collection(nameof(HeadlessCollection))]
public sealed class RenderIntegrationTests
{
    private readonly HeadlessHarness _harness;

    public RenderIntegrationTests(HeadlessHarness harness) => _harness = harness;

    [Fact]
    public void Window_ProducesFramebuffer()
    {
        _harness.Pump(30);
        Assert.True(_harness.Root.Host is not null);
        var frame = _harness.Window.Framebuffer;
        Assert.NotNull(frame);
        Assert.True(frame.Width > 0 && frame.Height > 0);
    }
}
