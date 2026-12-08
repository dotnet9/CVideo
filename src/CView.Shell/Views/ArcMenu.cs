using Avalonia;
using Avalonia.Controls;
using TKCode.Arc;

namespace CView.Shell.Views;

/// <summary>
/// 在代码里临时弹一张 Arc 菜单。三个产品都只挂 Arc 主题,Avalonia 原生 ContextMenu / MenuItem 没有控件模板——开了也画不出来;
/// 动态拼出来的右键菜单一律从这里走,静态菜单用附加属性 arc:ContextMenu.Menu + arc:MenuSurface。
/// </summary>
public static class ArcMenu
{
    /// <summary>
    /// 在 <paramref name="anchor" /> 上弹菜单:<paramref name="at" /> 是 anchor 坐标系里的点(右键取指针位置),不给则贴着控件下方弹。
    /// 点了某一项、点了别处或按 Esc,菜单都会自己关。
    /// </summary>
    public static MenuSurface Show(Control anchor, Point? at, params MenuEntry[] entries)
    {
        var menu = new MenuSurface { Variant = MenuSurfaceVariant.Context };
        foreach (var entry in entries)
        {
            menu.Items.Add(entry);
        }

        if (at is { } point)
        {
            menu.OpenAt(anchor, point, MenuOpenFocus.Surface);
        }
        else
        {
            menu.Open(anchor, MenuOpenFocus.Surface);
        }

        return menu;
    }
}
