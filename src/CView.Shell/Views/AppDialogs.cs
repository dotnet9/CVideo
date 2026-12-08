using Avalonia;
using Avalonia.Controls;

namespace CView.Shell.Views;

/// <summary>
/// 窗口展示统一收口:桌面走模态 ShowDialog / 非模态 Show(owner 解析出宿主窗口);
/// 移动端(Android/iOS 单窗口模型)不支持第二窗口时吞掉异常等 overlay 方案接管,
/// 调用点只此一处,后续换移动端宿主不再改散落各视图。
/// </summary>
public static class AppDialogs
{
    /// <summary>移动端平台判定(Android/iOS/平板;桌面 false)。</summary>
    public static bool IsMobile => OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();

    /// <summary>模态展示:桌面 ShowDialog(宿主窗口);移动端降级为非模态。</summary>
    public static async Task ShowModalAsync(Visual owner, Window dialog)
    {
        if (!IsMobile && ResolveWindow(owner) is { } window)
        {
            await dialog.ShowDialog(window);
            return;
        }

        ShowWithFallback(dialog);
    }

    /// <summary>非模态展示(如编辑器)。</summary>
    public static void ShowModeless(Visual owner, Window dialog)
    {
        if (!IsMobile && ResolveWindow(owner) is { } window)
        {
            dialog.Show(window);
            return;
        }

        ShowWithFallback(dialog);
    }

    /// <summary>owner 本身是窗口直接用;否则(壳层是 UserControl)向上找宿主 TopLevel。</summary>
    private static Window? ResolveWindow(Visual owner) =>
        owner as Window ?? TopLevel.GetTopLevel(owner) as Window;

    private static void ShowWithFallback(Window dialog)
    {
        try
        {
            dialog.Show();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException)
        {
            // 平台不允许第二窗口:吞掉,M28 的 overlay 宿主接管后此处不再走到。
        }
    }
}
