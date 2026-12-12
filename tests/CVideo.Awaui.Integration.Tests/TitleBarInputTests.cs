using AwAUI.Headless;
using Xunit;

namespace CVideo.Awaui.Integration.Tests;

/// <summary>
/// 自绘标题栏输入回归:标题栏整条绑了拖动(onpointerdown → BeginDragMove),
/// 菜单/搜索/窗口钮必须阻断 pointerdown 冒泡 —— 否则 Win32 模态拖动循环吞掉 click,
/// 窗口钮/标题栏搜索全部失灵。HeadlessWindow.DragMoveCount 让「点击是否冒泡成拖动」可断言;
/// 无头宿主不设 UIHost.TopLevel(SingleView 生命周期),窗口钮自身的窗控动作在此不可断言,
/// 由实机验证覆盖。
/// </summary>
[Collection(nameof(HeadlessCollection))]
public sealed class TitleBarInputTests
{
    private readonly HeadlessHarness _harness;

    public TitleBarInputTests(HeadlessHarness harness) => _harness = harness;

    private AwAUI.Headless.HeadlessWindow Window => _harness.Window;

    [Fact]
    public void WindowButtons_PointerDownDoesNotBubbleToDragMove()
    {
        _harness.Pump(30);

        // 窗口钮三颗共用 tb-win(最小化/最大化/关闭):逐颗点击,任何一颗都不许冒泡成拖动请求。
        var buttons = _harness.ElementsByClass("tb-win");
        Assert.True(buttons.Count == 3, $"标题栏应有最小化/最大化/关闭三颗钮,实际 {buttons.Count} 颗。");

        var dragBefore = Window.DragMoveCount;
        foreach (var button in buttons)
        {
            _harness.Click(button);
        }

        _harness.Pump(10);
        Assert.Equal(dragBefore, Window.DragMoveCount);
    }

    [Fact]
    public void ThemeButton_TogglesAppearanceWithoutDragMove()
    {
        _harness.Pump(30);

        var actions = _harness.ElementsByClass("tb-action");
        Assert.True(actions.Count >= 2, "标题栏 AI/主题钮缺失");
        var wasDark = _harness.Vm.Appearance.IsDark;

        var dragBefore = Window.DragMoveCount;
        _harness.Click(actions[^1]); // 第二颗 = 主题切换
        _harness.Pump(10);

        Assert.NotEqual(wasDark, _harness.Vm.Appearance.IsDark);
        Assert.Equal(dragBefore, Window.DragMoveCount);
    }

    [Fact]
    public void MenuBarArea_PointerDownDoesNotBubbleToDragMove()
    {
        _harness.Pump(30);

        // 菜单触发钮也在阻断容器里:点击「文件」菜单不许触发拖动。
        var menu = Assert.Single(_harness.ElementsByClass("tb-menu-wrap"));
        var bounds = menu.GetBoundingClientRect();

        var dragBefore = Window.DragMoveCount;
        _harness.ClickAt(new AwAUI.Point(bounds.Center.X, bounds.Center.Y));
        _harness.Pump(10);

        Assert.Equal(dragBefore, Window.DragMoveCount);

        // 收尾:再点一次触发钮收起下拉弹层,别把菜单浮层留给同夹具的后续用例。
        _harness.ClickAt(new AwAUI.Point(bounds.Center.X, bounds.Center.Y));
        _harness.Pump(10);
    }
}
