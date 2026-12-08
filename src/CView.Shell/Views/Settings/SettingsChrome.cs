using Avalonia;
using Avalonia.Controls;

namespace CView.Shell.Views.Settings;

/// <summary>
/// 设置分区的外壳开关(附加属性):缺省画分区自己的卡片外壳(面板底 + 细线描边 + 18 圆角 + 16 内边距);
/// 自带卡片版式的宿主(卡带的两列设置网格)把它设成 false,只取分区内容。
/// </summary>
public sealed class SettingsChrome
{
    private SettingsChrome()
    {
    }

    public static readonly AttachedProperty<bool> ShowChromeProperty =
        AvaloniaProperty.RegisterAttached<SettingsChrome, Control, bool>("ShowChrome", true);

    public static bool GetShowChrome(Control control) => control.GetValue(ShowChromeProperty);

    public static void SetShowChrome(Control control, bool value) => control.SetValue(ShowChromeProperty, value);
}
