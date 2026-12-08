using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace CView.Snaps;

/// <summary>
/// 快照工具的公共动作:等界面落定、把窗口渲染成 PNG 并做布局自检(越界 / 挤压 / 无模板)。
/// 各产品的场景文件只写「做什么、断言什么」,渲染与体检细节都在这里。
/// </summary>
public static class SnapTasks
{
    /// <summary>等调度队列跑空 + 留一拍给异步装载(模板实例化、绑定、fire-and-forget 的起播)。</summary>
    public static async Task SettleAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(900);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    /// <summary>把窗口调到指定尺寸,渲染一帧存 PNG,再做布局体检;返回越界条数。</summary>
    public static async Task<int> SnapAsync(Window window, string name, string outDir, int width, int height, StringBuilder report)
    {
        window.Width = width;
        window.Height = height;
        window.Position = new PixelPoint(0, 0);
        await SettleAsync();

        var frame = window.CaptureRenderedFrame();
        if (frame is not null)
        {
            frame.Save(Path.Combine(outDir, name + ".png"));
            frame.Dispose();
        }

        var clipped = new List<string>();
        var squeezed = new List<string>();
        var untemplated = new List<string>();
        FindOffenders(window, window, false, clipped, squeezed, untemplated);
        if (clipped.Count > 0 || squeezed.Count > 0 || untemplated.Count > 0)
        {
            report.AppendLine($"## {name} ({width}x{height}) 越界 {clipped.Count} / 挤压 {squeezed.Count} / 无模板 {untemplated.Count}");
            foreach (var line in clipped)
            {
                report.AppendLine("  ✂ " + line);
            }

            foreach (var line in squeezed.Take(12))
            {
                report.AppendLine("  ▤ " + line);
            }

            foreach (var line in untemplated.Take(10))
            {
                report.AppendLine("  ⌀ " + line);
            }
        }

        return clipped.Count;
    }

    /// <summary>
    /// 越界:可见的交互控件/文字有一部分落在窗口客户区之外(被窗口边缘切掉)。
    /// 挤压:容器/控件被安排到小于期望尺寸(内容装不下,通常意味着被裁或互相遮挡)。
    /// 无模板:TemplatedControl 没拿到模板(Arc 未覆盖的类型如 ListBox,渲染出来就是空白)。
    /// 滚动内容区内部跳过(滚动区里的内容本来就可以滚出视口)。
    /// </summary>
    public static void FindOffenders(TopLevel root, Visual visual, bool inScroll, List<string> clipped, List<string> squeezed,
        List<string> untemplated)
    {
        if (!visual.IsVisible)
        {
            return;
        }

        var scroll = inScroll || visual is ScrollViewer or ScrollContentPresenter;
        var client = root.ClientSize;
        if (visual is Control control && control.Bounds.Width > 0 && control.Bounds.Height > 0)
        {
            var type = control.GetType().Name;
            var isText = control is TextBlock { Text: { Length: > 0 } };
            var isInteractive = control is Button or TextBox or ToggleButton or Slider;
            // 滚动容器内的元素(含折叠区/压线)可滚动到达,不算越界。
            var hasScrollAncestor = inScroll || control.GetVisualAncestors()
                .OfType<Visual>().Any(a => a is ScrollViewer or ScrollContentPresenter);
            if (!scroll && !hasScrollAncestor && (isText || isInteractive))
            {
                var origin = control.TranslatePoint(default, root);
                if (origin is { } point)
                {
                    var bounds = new Rect(point, control.Bounds.Size);
                    if (bounds.Left < -0.5 || bounds.Top < -0.5
                        || bounds.Right > client.Width + 0.5 || bounds.Bottom > client.Height + 0.5)
                    {
                        clipped.Add($"{type} \"{Describe(control)}\" {bounds} 窗口 {client}");
                    }
                }
            }

            // 带省略号的文字自己会收尾,不算挤压;滚动条/进度条本来就是被拉满的。
            var trims = control is TextBlock { TextTrimming: not null } block && block.TextTrimming != TextTrimming.None;
            if (!scroll && !trims && control is Layoutable layoutable
                && (layoutable.DesiredSize.Width - control.Margin.Left - control.Margin.Right > control.Bounds.Width + 1
                    || layoutable.DesiredSize.Height - control.Margin.Top - control.Margin.Bottom > control.Bounds.Height + 1)
                && control is not (ScrollBar or ProgressBar))
            {
                squeezed.Add($"{type} \"{Describe(control)}\" 期望 {layoutable.DesiredSize - control.Margin} 实际 {control.Bounds.Size}");
            }

            // 无模板检测:Arc 只给部分原生控件做了主题;ListBox 等会以空白呈现。
            // 自己拼子控件的自定义控件(如细进度条)没有模板也画得出来,不算。
            if (!scroll && control is TemplatedControl templated && templated.Template is null
                && !control.GetVisualChildren().Any()
                && control.Bounds.Width > 2 && control.Bounds.Height > 2)
            {
                untemplated.Add($"{type} \"{Describe(control)}\"");
            }
        }

        foreach (var child in visual.GetVisualChildren())
        {
            FindOffenders(root, child, scroll, clipped, squeezed, untemplated);
        }
    }

    /// <summary>控件的简短描述(名字 / 文字内容 / 类型名),体检报告里用。</summary>
    public static string Describe(Control control)
    {
        if (control.Name is { Length: > 0 } name)
        {
            return name;
        }

        if (control is ContentControl { Content: string content })
        {
            return content;
        }

        return control is TextBlock { Text: { Length: > 0 } blockText } ? blockText : control.GetType().Name;
    }
}
