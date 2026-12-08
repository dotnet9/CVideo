namespace CView.Shell.Theming;

/// <summary>
/// 深浅外观的取值词表:设置文件与产品配置里存的是文本(light / dark),套到主题时换成 Arc 的枚举。
/// 只认这两种——原型(卡带)的月亮按钮就是深浅二选一,没有"跟随系统"。
/// </summary>
public static class ShellAppearance
{
    /// <summary>浅色。</summary>
    public const string Light = "light";

    /// <summary>深色。</summary>
    public const string Dark = "dark";

    /// <summary>把文本规整成取值;不是取值的(空、拼错、旧数据)返回 null,由调用方决定回落什么。</summary>
    public static string? Normalize(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        Dark => Dark,
        Light => Light,
        _ => null,
    };

    /// <summary>取值 → Arc 外观;认不出的按浅色。</summary>
    public static TKCode.Arc.ArcAppearance Parse(string? text) =>
        Normalize(text) == Dark ? TKCode.Arc.ArcAppearance.Dark : TKCode.Arc.ArcAppearance.Light;

    /// <summary>Arc 外观 → 取值(跟随系统的按当前实际深浅落)。</summary>
    public static string Name(bool isDark) => isDark ? Dark : Light;
}
