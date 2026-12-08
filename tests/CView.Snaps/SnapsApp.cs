using Avalonia;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using CView.Shell;
using CView.Shell.Themes;
using CView.Shell.ViewModels;
using TKCode.Arc;
using TKCode.Arc.Fonts;

namespace CView.Snaps;

/// <summary>
/// Snaps 专用 Application:手动加载拾光的品牌字典作应用级缺省(卡带窗口在窗口级挂自家那份,见 SnapsWindow),
/// 不在应用级合并产品画刷——同名键几份撞在一起,只有一份能赢。
/// </summary>
public class SnapsApp : Avalonia.Application
{
    public override void Initialize()
    {
        // 不调 AvaloniaXamlLoader.Load(this):没有 App.axaml,资源在代码里手动注册。
        // 品牌色画刷字典(CViewPalette.axaml)从 Shell 资源装载:产品宿主各自合并自家副本,
        // 快照宿主不依赖产品工程,直接挂共享原件——否则 CView* 画刷全部落空,
        // 播放页氛围底/侧栏渐变等在快照里永远不可见,色值问题无从暴露。
        Resources.MergedDictionaries.Add(new SnapsPalette());
        // Arc 主题(WithTheme)由 ShellProgram.ConfigureApp 注册,ShellSidebarView 等运行时
        // 仍从 DynamicResource 读品牌色;headless 快照用 Skia 渲染,品牌色缺失只影响色值不影响布局。
    }
}

/// <summary>Snaps 用的 ShellProduct(与产品宿主 App.axaml.cs 里的定义一致)。</summary>
public static class SnapsProducts
{
    public static readonly ShellProduct CVideo = new(
        Id: "cvideo", Brand: "CVideo", WindowTitle: "本地优先的影视库",
        WelcomeTagline: "本地优先的影视库", WelcomeOpenLabel: "📁 打开媒体库",
        WelcomeCreateLabel: "✨ 新建媒体库", WelcomeHint: "选择一个影片根目录。",
        WizardHeadline: "这个媒体库想拾起哪些能力?",
        DefaultModule: "cinema", AlwaysModules: ["cinema", "netcinema"], OptionalModules: ["tv", "resources", "ai"],
        DefaultMcpPort: 17910,
        AuditPath: null,
        AssetAssembly: null)
    {
        WizardLabels =
        [
            ("tv", "📺 网络电视"),
            ("resources", "🌐 网络资源"),
            ("ai", "✨ AI 助手"),
        ],
        RecommendedModelId = "cview-qwen2.5vl:3b",
    };
}
