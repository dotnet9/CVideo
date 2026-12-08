using Avalonia;
using System.IO;
using Avalonia.Media;
using CView.Shell.Themes;
using TKCode.Arc;
using TKCode.Arc.Fonts;

namespace CView.Shell;

/// <summary>
/// 应用级 Avalonia 配置(Arc 控件家族 + 主题 + 字案 + 桌面直读内核),与平台无关;
/// 各产品宿主的 Program 接 UsePlatformDetect,界面快照工具(CView.Snaps)接 UseHeadless。
/// </summary>
public static class ShellProgram
{
    /// <param name="builder">宿主的 AppBuilder。</param>
    /// <param name="accentHex">产品主题种子色;缺省拾光琥珀。</param>
    /// <param name="productId">产品 Id(Android 语言资源根用)。</param>
    /// <param name="preset">产品主题预设(令牌覆盖);缺省拾光 CView 预设。</param>
    /// <param name="appearance">启动外观(用户存的偏好随后由外观偏好套用);缺省浅色。</param>
    public static AppBuilder ConfigureApp(AppBuilder builder, string? accentHex = null, string? productId = null,
        ArcThemePreset? preset = null, ArcAppearance appearance = ArcAppearance.Light)
    {
        // Android:语言 JSON 在 APK assets,先落盘产品数据目录再引导(JsonLangPlugin 只认文件夹);
        // BaseDirectory 只读不能当资源根。桌面直用 BaseDirectory\I18n。
        var i18nRoot = OperatingSystem.IsAndroid()
            ? CView.Core.Data.AppData.EnsureProductRoot(productId ?? CView.Core.Data.AppData.LegacyFolder)
            : null;
        Localization.LangBootstrap.Initialize(i18nRoot);
        return
        builder
            .WithInterFont()
#if ANDROID
            // Android 无系统字体自动 fallback(桌面 Skia 会落系统字体):CJK 等非拉丁字符
            // 走系统 sans-serif(否则渲染为灰条缺字方块)。Avalonia 12 的 FontFallback 用 CodepointRange。
            .With(new FontManagerOptions
            {
                DefaultFamilyName = "Noto Sans CJK",
                FontFallbacks = new[]
                {
                    // CJK 统一表意+标点走系统 sans-serif(Inter 无中文字形,否则渲染灰条方块)。
                    new FontFallback
                    {
                        FontFamily = "Noto Sans CJK",
                        UnicodeRange = UnicodeRange.Parse("U+3000-U+303F,U+4E00-U+9FFF"),
                    },
                },
            })
#endif
            .WithArcFonts()
            .UseArc(arc => arc
                .UseArcControls()
                // AI 回复富文本:StreamMark 流式渲染(Arc 同门 Markdown 控件)。
                .UseArcMarkdown()
#if !ANDROID && !IOS
                // 桌面直读内核:Windows=Media Foundation / macOS=AVFoundation / Linux=GStreamer;
                // 原生库随包 runtimes/<rid>/native 分发,失败自动回落 simulated(路由层用 IsReal 门控)。
                // 移动端播放内核 M28 定(AVPlayer/Media3/libvlc),桌面专属包不进移动批。
                .UseArcVideoNative()
#endif
                // 不发布具体外观,懒加载的控制主题不会落盘,控件就会"裸奔"。
                // 缺省 = 拾光视觉复刻(琥珀种子 + CView 预设 + 浅色);产品宿主可换自家预设与默认外观(卡带 = 原型的深色)。
                .WithTheme(t => t.Appearance(appearance)
                    .Accent(Color.Parse(accentHex ?? CViewThemePreset.AccentHex))
                    .Preset(preset ?? CViewThemePreset.Create(accentHex ?? CViewThemePreset.AccentHex))));
    }
}
