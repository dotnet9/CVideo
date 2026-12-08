using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CView.Snaps;

/// <summary>无头鼠标操作:在目标中心合成按下/抬起(走真实输入管线),每步之后等界面落定。</summary>
public static class HeadlessClick
{
    /// <summary>
    /// 点目标控件中心。attempts=2 是防吞双击;状态型点击(点完即切视图)用 attempts=1:
    /// 第二次会落在状态已变的坐标上误触别处。
    /// </summary>
    public static async Task ClickAsync(TopLevel host, Visual? target, int attempts = 2)
    {
        if (target is null)
        {
            return;
        }

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            var matrix = target.TransformToVisual(host) ?? Matrix.Identity;
            var center = new Point(target.Bounds.Width / 2, target.Bounds.Height / 2).Transform(matrix);
            host.MouseMove(center);
            host.MouseDown(center, MouseButton.Left);
            host.MouseUp(center, MouseButton.Left);
            await SnapTasks.SettleAsync();
        }
    }

    /// <summary>内容文字(或内嵌文字)等于指定值的可见 Arc 按钮。</summary>
    public static TKCode.Arc.Button? ArcButtonWithText(TopLevel host, string text) =>
        host.GetVisualDescendants().OfType<TKCode.Arc.Button>()
            .FirstOrDefault(b => b.IsEffectivelyVisible && TextOf(b) == text);

    /// <summary>按钮上显示的文字:字符串内容,或内容里第一个文本块。</summary>
    public static string? TextOf(ContentControl button) => button.Content switch
    {
        string content => content,
        TextBlock block => block.Text, // 内容本身就是文本块(如 Hero 主键)
        Control content => content.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault()?.Text,
        _ => null,
    };

    /// <summary>带指定 Tag 的第一个可见原生按钮(侧栏导航项)。</summary>
    public static Button? ButtonWithTag(TopLevel host, string prefix) =>
        host.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => (b.Tag as string)?.StartsWith(prefix, StringComparison.Ordinal) == true
                && b.IsEffectivelyVisible);
}
