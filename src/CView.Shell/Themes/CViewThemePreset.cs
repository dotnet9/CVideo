using TKCode.Arc;

namespace CView.Shell.Themes;

/// <summary>
/// CView(拾光)2.0 视觉主题预设:按上游精确值覆盖 Arc 设计令牌,深浅双主题一次到位。
/// 数值来源:cview/docs/cview-2.0-sidebar/index.html(CSS 原型 :root)、TVBrand.swift(浅色表)、
/// CViewDesign.swift(品牌色)。只动令牌,不改控件行为;控件(Arc 全家族)自动跟随。
/// </summary>
public static class CViewThemePreset
{
    /// <summary>CView 强调色(amber);同时作为 Accent 种子喂给 ArcThemeBuilder。</summary>
    public const string AccentHex = "#FFC46B";

    /// <summary>徽标 .current 的文字色:amber 底上永远用深字(CView 惯例)。</summary>
    private const string AccentTextHex = "#2A1D06";

    public static ArcThemePreset Create(string accentHex = AccentHex) => ArcThemePreset.Create("cview", b =>
    {
        // —— 深色(默认外观):CSS 原型 :root 精确值 ——
        b.ForDark(x => x
            .Token("Background", "#0D0F13")
            .Token("Surface", "#171A21")            // 面板 rgba(25,28,35,.78) 落底后的等效实色
            .Token("SurfaceRaised", "#1E222B")
            .Token("SurfaceMuted", "#12151B")
            .Token("Scrim", "#AA0B0D12")
            .Token("Foreground", "#E9ECF2")
            .Token("TextSecondary", "#9AA3B2")
            .Token("TextMuted", "#6E7684")
            .Token("Border", "#1AFFFFFF")           // 发丝线 10%
            .Token("BorderSubtle", "#11FFFFFF")     // 6.5%
            .Token("BorderStrong", "#29FFFFFF")     // 16%
            .Token("Accent", accentHex)
            .Token("AccentStrong", accentHex)       // 徽标渐变亮端
            .Token("AccentSubtle", "#24" + accentHex.TrimStart('#'))     // accent-soft 14%
            .Token("AccentForeground", AccentTextHex)
            .Token("ControlOn", AccentTextHex)
            .Token("ControlOnSubtle", "#E9ECF2")
            .Token("ControlGlyph", "#E9ECF2")
            .Token("ControlTrack", "#14FFFFFF")
            .Token("ControlTrackHover", "#1FFFFFFF")
            .Token("ControlThumb", "#F2F4F8")
            .Token("ControlThumbOn", accentHex)
            .Token("ControlFill", "#0EFFFFFF")      // 行悬停 5.5%
            .Token("Success", "#34C759")            // TVBrand 深色信号组
            .Token("Warning", "#FF9F0A")
            .Token("Danger", "#FF453A")
            .Token("SuccessSubtle", "#2434C759")
            .Token("WarningSubtle", "#24FF9F0A")
            .Token("DangerSubtle", "#24FF453A")
            .Token("FocusRing", accentHex)
            .Token("Series1", accentHex)
            .Token("Series2", "#5ED9FF")
            .Token("Series3", "#A88CFF")
            .Token("Series4", "#FF7AC7")
            // CView 圆角阶:控件 8 / 卡 14 / 面板 18 / 胶囊 999。
            .Token("RadiusControl", "8")
            .Token("RadiusSurface", "14")
            .Token("RadiusPanel", "18")
            .Token("RadiusPill", "999")
            // CView 字阶:行 13 / 工具条 11.5 / 帮助 10.5 / 空态标题 15 / 页标题 21。
            .Token("TypeXS", "10.5")
            .Token("TypeSM", "11.5")
            .Token("TypeBase", "13")
            .Token("TypeLG", "15")
            .Token("TypeXL", "18")
            .Token("Type2XL", "21"));

        // —— 浅色:TVBrand 浅色页底/卡底 + 深字反转,amber 强调保持 CView 徽标惯例 ——
        b.ForLight(x => x
            .Token("Background", "#F7F8FB")
            .Token("Surface", "#FFFFFF")
            .Token("SurfaceRaised", "#F2F5FA")
            .Token("SurfaceMuted", "#EDF0F6")
            .Token("Scrim", "#660D0F13")
            .Token("Foreground", "#161920")
            .Token("TextSecondary", "#535B69")
            .Token("TextMuted", "#8A93A3")
            .Token("Border", "#14000000")           // 浅色发丝线 8% 黑
            .Token("BorderSubtle", "#0D000000")
            .Token("BorderStrong", "#24000000")
            .Token("Accent", accentHex)
            .Token("AccentStrong", accentHex)       // 浅色同种子(渐变亮端随品牌,不再写死琥珀)
            .Token("AccentSubtle", "#2E" + accentHex.TrimStart('#'))
            .Token("AccentForeground", AccentTextHex)
            .Token("ControlOn", AccentTextHex)
            .Token("ControlOnSubtle", "#161920")
            .Token("ControlGlyph", "#161920")
            .Token("ControlTrack", "#0F000000")
            .Token("ControlTrackHover", "#16000000")
            .Token("ControlThumb", "#FFFFFF")
            .Token("ControlThumbOn", accentHex)
            .Token("ControlFill", "#0F000000")
            .Token("Success", "#248A3D")
            .Token("Warning", "#B45309")
            .Token("Danger", "#B42318")
            .Token("SuccessSubtle", "#1F248A3D")
            .Token("WarningSubtle", "#1FB45309")
            .Token("DangerSubtle", "#1FB42318")
            .Token("FocusRing", accentHex)
            .Token("Series1", accentHex)
            .Token("Series2", "#0E7C99")
            .Token("Series3", "#7C5CE0")
            .Token("Series4", "#D63384")
            .Token("RadiusControl", "8")
            .Token("RadiusSurface", "14")
            .Token("RadiusPanel", "18")
            .Token("RadiusPill", "999")
            .Token("TypeXS", "10.5")
            .Token("TypeSM", "11.5")
            .Token("TypeBase", "13")
            .Token("TypeLG", "15")
            .Token("TypeXL", "18")
            .Token("Type2XL", "21"));
    });
}
