using AwAUI.Shadcn;
using AwAUI.UI;

namespace CVideo.Shell;

/// <summary>
/// 应用级 AwAUI 装配(shadcn/ui 组件栈 + 品牌种子色),与平台无关;
/// 各产品宿主的 Program 接 AwAppBuilder,界面快照工具(CVideo.Snaps)接 HeadlessPlatform。
/// </summary>
public static class ShellProgram
{
    /// <summary>品牌种子色(CVideo 紫荷 #6A48E8;三产品各在 product.json 声明)。</summary>
    public const string DefaultAccentHex = "#6A48E8";

    /// <param name="host">宿主 UIHost(App 组合根 ConfigureHost 回调传入)。</param>
    /// <param name="accentHex">产品主题种子色;缺省 CVideo 紫荷。</param>
    /// <param name="productId">产品 Id(语言资源根预留,桌面恒空)。</param>
    /// <summary>语言 JSON 引导(必须在任何 VM 构造之前调用:VM 会缓存构造期解析的文案)。</summary>
    public static void InitializeLocalization() => Localization.LangBootstrap.Initialize();

    public static void ConfigureHost(UIHost host, string? accentHex = null, string? productId = null)
    {
        InitializeLocalization();

        // shadcn/ui 级联层先注册,再给根元素注入品牌种子色(主色 + 焦点环)。
        ShadcnTheme.Register();
        ApplyAccent(host.Root, accentHex ?? DefaultAccentHex);
    }

    /// <summary>产品种子色写入 shadcn 主题变量(主色 + 焦点环;亮暗两态都生效)。</summary>
    public static void ApplyAccent(UIRoot root, string accentHex)
    {
        var element = root.RootElement;
        element.SetStyleOverride("--primary", accentHex);
        element.SetStyleOverride("--ring", accentHex);
    }
}
