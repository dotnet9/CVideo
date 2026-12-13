using System.Collections.ObjectModel;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Playback.Engine;
using CVideo.Shell.ViewModels.Ai;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

using CVideo.Shell.Product;
using CVideo.Shell.Theming;

namespace CVideo.Shell.ViewModels;

/// <summary>产品身份:品牌文案、默认模块、恒开/可插拔模块集、MCP 端口与数据路径。三个薄壳 exe 各自声明。</summary>
public sealed record ShellProduct(
    string Id,
    string Brand,
    string WindowTitle,
    string WelcomeTagline,
    string WelcomeOpenLabel,
    string WelcomeCreateLabel,
    string WelcomeHint,
    string WizardHeadline,
    string DefaultModule,
    IReadOnlyList<string> AlwaysModules,
    IReadOnlyList<string> OptionalModules,
    int DefaultMcpPort,
    string? AuditPath = null,
    string? SettingsFallbackPath = null,
    string? AssetAssembly = null)
{
    /// <summary>向导勾选项;key 对应 ShellViewModel 的 Enable* 开关属性。</summary>
    public IReadOnlyList<(string Key, string Label)> WizardLabels { get; init; } =
        Array.Empty<(string, string)>();

    /// <summary>产品中文展示名(窗口标题/欢迎页/设备桌面名)。</summary>
    public string ChineseName { get; init; } = string.Empty;

    /// <summary>产品数据根(%LocalAppData%/&lt;Brand&gt;;ShellProductFileLoader 装配时注入,模块经它落盘产品私有数据)。</summary>
    public string DataRoot { get; init; } = string.Empty;

    /// <summary>按产品需求预选的本地模型档(相纸 4B-VL / 包场 3B-VL / 卡带 1.5B;首次使用自动选)。</summary>
    public string RecommendedModelId { get; init; } = string.Empty;

    /// <summary>产品主题种子色(晨青/绛紫/珊瑚),Arc WithTheme 的 accent。</summary>
    public string AccentHex { get; init; } = "#FFC46B";

    /// <summary>产品默认外观(ShellAppearance.Light / Dark):用户没选过深浅时用它(卡带 = 原型默认的深色)。</summary>
    public string DefaultAppearance { get; init; } = ShellAppearance.Light;

    /// <summary>产品默认 AI 审批档(each / highrisk / auto):用户没选过审批档时用它(卡带 = 原型默认的「高危询问」)。</summary>
    public string DefaultAiApproval { get; init; } = "each";

    /// <summary>AI 欢迎页案例卡(按产品定制;缺省用 AiViewModel 内置的通用集)。</summary>
    public IReadOnlyList<ShellWelcomeCase> WelcomeCases { get; init; } =
        Array.Empty<ShellWelcomeCase>();
}

/// <summary>建库向导的模块勾选项(Label 展示,IsChecked 读写产品的 Enable* 开关)。</summary>
public sealed partial class WizardOption : ObservableObject
{
    private readonly Func<bool> _get;
    private readonly Action<bool> _set;

    public WizardOption(string label, Func<bool> get, Action<bool> set)
    {
        Label = label;
        _get = get;
        _set = set;
    }

    public string Label { get; }

    public bool IsChecked
    {
        get => _get();
        set
        {
            _set(value);
            OnPropertyChanged(nameof(IsChecked));
        }
    }
}

/// <summary>
/// 侧栏导航项:分区头或行。行携带模块键(Tag)与 Lucide 图标名;
/// 分区头携带模式色资源键(Accent)。
/// </summary>
public sealed partial class ShellNavItem : ObservableObject
{
    public ShellNavItem(string module, string label, string icon,
        bool isSection = false, bool isSub = false, string? accent = null, double sectionTopSpacing = 18)
    {
        Module = module;
        Label = label;
        Icon = icon;
        IsSection = isSection;
        IsSub = isSub;
        Accent = accent;
        SectionTopSpacing = sectionTopSpacing;
    }

    /// <summary>模块键(导航 Tag);分区头为空串。</summary>
    public string Module { get; }

    public string Label { get; }

    /// <summary>Lucide 图标名(如 Images / Clapperboard);分区头为空串。</summary>
    public string Icon { get; }

    public bool IsSection { get; }

    /// <summary>子级行(库操作,缩进小字)。</summary>
    public bool IsSub { get; }

    /// <summary>分区头竖胶囊的模式色资源键(如 CVideoModeGallery)。</summary>
    public string? Accent { get; }

    /// <summary>分区头标题的上边距(卡带原型 .nav-label:首区 8 / 后续区 24;缺省 18 维持其余产品现状)。</summary>
    public double SectionTopSpacing { get; }

    /// <summary>当前是否高亮(分区头恒 false)。</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>顶部频道条目(原型 8 频道):键是频道数据,落哪个模块见 <see cref="ShellViewModel.ChannelModule" />。</summary>
public sealed record ShellChannel(string Key, string Label);

/// <summary>
/// 壳层状态:模块导航与开关、播放管线(图库视频/影院/电视/网盘汇入)、
/// 设置持久化、AI/MCP/本地模型装配。产品外壳(图库/影视/音乐)继承后
/// 只补各自模块的装配与视图,共享层不再感知产品差异。
/// </summary>
public partial class ShellViewModel : ObservableObject
{
    protected readonly ILibrarySessionFactory _sessionFactory;
    protected readonly Func<VideoPlayerSession> _playerFactory;
    protected readonly SettingsStore _settings;

    protected ILibrarySession? _session;
    protected CVideo.Infrastructure.Intelligence.AiTools? _aiTools;

    protected IReadOnlyList<string> _enabledModules = AppSettings.AllModules;

    /// <summary>产品身份(品牌/模块集/端口);由宿主注入。</summary>
    public ShellProduct Product { get; }

    public ShellViewModel(
        ShellProduct product,
        ILibrarySessionFactory sessionFactory,
        Func<VideoPlayerSession> playerFactory,
        SettingsStore settings)
    {
        Product = product;
        _sessionFactory = sessionFactory;
        _playerFactory = playerFactory;
        _settings = settings;
        LocalLlm = new LocalLlmViewModel(new CVideo.Infrastructure.Intelligence.LocalLlmRuntime(), this);
        // 审计日志落产品数据根;产品配置显式指定 AuditPath 时优先(DataRoot 空 = Snaps/测试态,回落服务默认)。
        var auditPath = product.AuditPath
            ?? (string.IsNullOrEmpty(product.DataRoot) ? null : Path.Combine(product.DataRoot, "mcp-audit.jsonl"));
        var mcpAudit = auditPath is null
            ? new CVideo.Infrastructure.Mcp.McpOperationAuditService()
            : new CVideo.Infrastructure.Mcp.McpOperationAuditService(auditPath);
        var mcpGate = new UiMcpConfirmationGate();
        var mcpDispatcher = new CVideo.Infrastructure.Mcp.CVideoMcpToolDispatcher(
            () => _aiTools,
            () => _session?.PhotoRoot,
            () => Mcp.CommittedConfig.RequireConfirmation,
            mcpGate,
            mcpAudit,
            ProductToolModules());
        var mcpHost = new CVideo.Infrastructure.Mcp.CVideoMcpServerHost(() => Mcp.CommittedConfig, mcpDispatcher);
        Mcp = new McpViewModel(settings, mcpHost, mcpGate, product.DefaultMcpPort);
        Appearance = new AppearancePreference(settings, product.DefaultAppearance);
        AiApprovalMode = CVideo.Infrastructure.Intelligence.AiPolicy.NormalizeApprovalMode(product.DefaultAiApproval);
        CurrentModule = product.DefaultModule;
        Title = string.IsNullOrWhiteSpace(product.ChineseName) ? product.Brand : product.ChineseName;
        RebuildChannels();
        ActiveChannel = Channels.FirstOrDefault(c => ChannelModule(c.Key) == CurrentModule)?.Key ?? string.Empty;
        Sources = new SourcesViewModel(this);
        HistoryPage = new HistoryViewModel(this);
        Favorites = new CollectionsViewModel(this, following: false);
        Following = new CollectionsViewModel(this, following: true);
        DownloadsPage = new DownloadsViewModel(this);
        RebuildNavItems();
    }

    /// <summary>最近一次就绪的播放器会话(菜单「播放/暂停」用;新会话就绪即覆盖)。</summary>
    public PlayerViewModel? CurrentPlayer { get; private set; }

    // —— 内嵌播放层(腾讯视频节奏:不弹独立窗,播放器占满内容区,导航/关闭即收回) ——

    /// <summary>内嵌播放层展开中;收起即停(进度在视图卸载时落盘)。</summary>
    [ObservableProperty]
    public partial bool IsPlayerOpen { get; set; }

    /// <summary>当前内嵌播放的会话;模板按它 @key 重建播放器视图。</summary>
    [ObservableProperty]
    public partial PlayerViewModel? ActivePlayer { get; set; }

    partial void OnActivePlayerChanged(PlayerViewModel? value)
    {
        if (CurrentPlayer is not null)
        {
            CurrentPlayer.RequestClose -= OnPlayerRequestClose;
        }

        CurrentPlayer = value;
        if (value is not null)
        {
            value.RequestClose += OnPlayerRequestClose;
        }
    }

    /// <summary>播放器内部请求关闭(关闭钮/Esc/播完自动关)→ 关独立播放窗;没开独立窗时收内嵌层。</summary>
    private void OnPlayerRequestClose(object? sender, EventArgs e)
    {
        if (Application.Current?.WindowManager?.Find(PlayerWindowKey) is { IsClosed: false } window)
        {
            window.Close();
            return;
        }

        ClosePlayer();
    }

    /// <summary>收起内嵌播放层;会话的进度落盘与释放在播放视图卸载时完成。</summary>
    public void ClosePlayer() => IsPlayerOpen = false;

    /// <summary>
    /// 外部(模块视图自建会话,如网络源带防盗链头)把就绪播放器送进播放层。
    /// 桌面多窗环境进独立播放窗(owned,右栏详情/切集);单窗平台回落内嵌层。
    /// </summary>
    public void OpenEmbeddedPlayer(PlayerViewModel player)
    {
        // 播放请求可能从异步链尾(线程池续体)到达:窗与 ActivePlayer 的 UI 状态必须回到 UI 线程装配。
        AwUi.Post(() =>
        {
            try
            {
                ActivePlayer = player;
                if (Application.Current?.WindowManager is { SupportsMultipleWindows: true } wm
                    && wm.MainWindow is { IsClosed: false } owner)
                {
                    OpenPlayerWindow(wm, owner, player);
                    return;
                }

                IsPlayerOpen = true;
                PlayerReady?.Invoke(this, player);
            }
            catch (Exception ex)
            {
                // 窗装配失败不能静默(独窗路径无状态行可落)——落诊断文件。
                try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/player-open.log", "OpenEmbeddedPlayer ERR: " + ex.Message + " @ " + ex.StackTrace + Environment.NewLine); } catch { }
            }
        });
    }

    /// <summary>独立播放窗的命名单例键。</summary>
    internal const string PlayerWindowKey = "cvideo-player";

    /// <summary>
    /// 独立播放窗(owned):SizeToContent.Manual + 显示后 SetClientSize 驻留,窗体尺寸不随内容漂移
    /// (软帧位图协商收缩曾把内容驱动窗塌到 147x22 且不可见)。换集/换片 = 关窗重开:
    /// 旧内容视图卸载即落进度/停会话,与内嵌收层同一语义。
    /// </summary>
    private void OpenPlayerWindow(WindowManager wm, Window owner, PlayerViewModel player)
    {
        if (wm.Find(PlayerWindowKey) is { IsClosed: false } existing)
        {
            // 从播放器窗内点选集/换画质时,本调用栈还跑在旧窗的按钮事件里:
            // 同步 Close+Show 会重入炸掉重开(窗没了会话还在 = 只有声音)。
            // 拆两拍:先关旧窗,下一拍再开新窗。
            existing.Closed -= OnPlayerWindowClosed;
            AwUi.Post(() =>
            {
                existing.Close();
                ShowPlayerWindow(wm, owner, player);
            });
            return;
        }

        ShowPlayerWindow(wm, owner, player);
    }

    private void ShowPlayerWindow(WindowManager wm, Window owner, PlayerViewModel player)
    {
        var window = new Window(new WindowOptions
        {
            Title = player.Title,
            Size = new AwAUI.Size(1180, 700),
            MinWidth = 760,
            MinHeight = 460,
            SizeToContent = SizeToContent.Manual,
            StartupLocation = WindowStartupLocation.CenterOwner,
            // 腾讯式无边框:窗即播放器(主窗同款),顶栏/窗控由内容自绘。
            Decorations = WindowDecorations.None,
        })
        {
            Key = PlayerWindowKey,
            Content = new Views.StandalonePlayerView { Vm = player },
        };
        window.Closed += OnPlayerWindowClosed;
        wm.Show(window, owner);
        window.Resize(new AwAUI.Size(1180, 700)); // 驻留:显示后显式钉住客户区(Manual 模式内容不驱动窗体)
    }

    /// <summary>独立窗关闭:清活动播放器(OnActivePlayerChanged 解绑 RequestClose;会话已由视图卸载收尾)。</summary>
    private void OnPlayerWindowClosed(Window window) => ActivePlayer = null;

    /// <summary>菜单/快捷键「播放/暂停」:作用于当前播放器;没有播放器时静默。</summary>
    public void TogglePlayCurrent() => CurrentPlayer?.ToggleCommand.Execute(null);

    /// <summary>播放会话就绪;视频资产走这里(图库视频/影院/电视/网盘)。</summary>
    public event EventHandler<PlayerViewModel>? PlayerReady;

    /// <summary>外壳弹出欢迎窗(首次启动 / 手动打开)。</summary>
    public event EventHandler? RequestWelcome;

    /// <summary>图库就绪(欢迎窗据此关闭)。</summary>
    public event EventHandler? LibraryOpened;

    // —— 当前库的各模块数据库(没开库为 null) ——

    /// <summary>当前库的电视库。</summary>
    public CVideo.Infrastructure.TV.TVDatabase? TV => _session?.TV;

    /// <summary>当前库的影院库。</summary>
    public CVideo.Infrastructure.Cinema.CinemaDatabase? Cinema => _session?.Cinema;

    /// <summary>当前库的网络资源库。</summary>
    public CVideo.Infrastructure.Resources.ResourceDatabase? Resources => _session?.Resources;

    /// <summary>当前库的播放进度库。</summary>
    public CVideo.Infrastructure.Playback.PlaybackProgressStore? Playback => _session?.Playback;

    /// <summary>当前库的播放历史库(观看历史页数据源;没开库为 null)。</summary>
    public CVideo.Infrastructure.Playback.PlaybackHistoryStore? History => _session?.History;

    /// <summary>当前库的下载队列(下载任务页数据源;没开库为 null)。</summary>
    public CVideo.Infrastructure.Downloads.DownloadService? Downloads => _session?.Downloads;

    /// <summary>应用级设置存取(影院读 TMDB Key)。</summary>
    public SettingsStore Settings => _settings;

    /// <summary>深浅外观偏好:启动套用、切换落盘;标题栏月亮钮与设置页「主题」行都以它为准。</summary>
    public AppearancePreference Appearance { get; }

    /// <summary>当前库会话;没开库为 null。</summary>
    public ILibrarySession? Session => _session;

    /// <summary>本地语言模型(一键装 Ollama 运行时 + Qwen,应用级,不随图库)。</summary>
    public LocalLlmViewModel LocalLlm { get; }

    /// <summary>MCP 服务(把助手工具暴露给外部 AI 客户端,应用级)。</summary>
    public McpViewModel Mcp { get; }

    /// <summary>内容源管理页 VM(壳级工具页;聚合 CMS/网页/M3U 三类源,进 sources 页自动 Refresh)。</summary>
    public SourcesViewModel Sources { get; }

    /// <summary>观看历史页 VM(本地文件/直播电视的真实播放记录)。</summary>
    public HistoryViewModel HistoryPage { get; }

    /// <summary>收藏聚合页(影院收藏 + 资源稍后看 + 电视收藏频道)。</summary>
    public CollectionsViewModel Favorites { get; }

    /// <summary>追剧聚合页(网络影院关注 + 影院想看剧集)。</summary>
    public CollectionsViewModel Following { get; }

    /// <summary>下载任务页 VM(真实下载队列:暂停/继续/移除/加任务)。</summary>
    public DownloadsViewModel DownloadsPage { get; }

    [ObservableProperty]
    public partial string CurrentModule { get; set; }

    [ObservableProperty]
    public partial string Title { get; set; }

    [ObservableProperty]
    public partial string StatusLine { get; set; } = Tr.R(Lang.Main.InitialStatus);

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool HasLibrary { get; set; }

    // —— 壳层设置(欢迎页/设置页共用) ——

    /// <summary>产品是否带图库模块(欢迎窗的恒开勾选行显隐)。</summary>
    public bool HasGalleryModule => IsProductModule("gallery");

    /// <summary>欢迎窗恒开勾选行文案;无图库模块返回空串(行隐藏)。</summary>
    public string GalleryRowLabel => HasGalleryModule ? Tr.R(Lang.Welcome.GalleryRow) : string.Empty;

    [ObservableProperty]
    public partial bool EnableTv { get; set; } = true;

    [ObservableProperty]
    public partial bool EnableCinema { get; set; } = true;

    [ObservableProperty]
    public partial bool EnableResource { get; set; } = true;

    /// <summary>网络影院模块开关(CMS 源聚合海报墙)。</summary>
    [ObservableProperty]
    public partial bool EnableNetworkCinema { get; set; } = true;

    [ObservableProperty]
    public partial bool EnableAi { get; set; } = true;

    /// <summary>AI 接口地址(设置页;DeepSeek/Kimi/GLM/Ollama 预设在设置页一键填)。</summary>
    [ObservableProperty]
    public partial string AiBaseUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AiApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AiModel { get; set; } = string.Empty;

    /// <summary>写操作审批档:each 逐项 / highrisk 仅高危 / auto 全免(轨迹仍全量可见);用户没选过 = 产品默认(Product.DefaultAiApproval)。</summary>
    [ObservableProperty]
    public partial string AiApprovalMode { get; set; } = "each";

    /// <summary>AI 工具档:fast 快速 / standard 标准 / deep 深度(件数随产品目录)。</summary>
    [ObservableProperty]
    public partial string AiToolMode { get; set; } = "standard";

    /// <summary>角色提示词(≤800 字;空 = 默认)。</summary>
    [ObservableProperty]
    public partial string AiRolePrompt { get; set; } = string.Empty;

    /// <summary>AI 浮窗展开状态(右下角悬浮按钮点击展开对话)。</summary>
    [ObservableProperty]
    public partial bool IsAiDockOpen { get; set; }

    /// <summary>标题栏搜索输入(回车=功能搜索;「问 AI」=发助手浮窗)。</summary>
    [ObservableProperty]
    public partial string TitleSearch { get; set; } = string.Empty;

    /// <summary>缩略图档位:0 省空间 / 1 均衡 / 2 大空间(随建库记录,后续单元接线渲染)。</summary>
    [ObservableProperty]
    public partial int ThumbProfileIndex { get; set; } = 1;

    public bool ShowSettings => CurrentModule == "settings";

    // —— 壳级工具页(原型 sources/profile/history/favorites/following/downloads):不参与模块开关,数据随库 ——
    // 视图按阶段接入(内容源管理/个人中心/聚合页);先放导航门控,避免后续一PR塞满。

    /// <summary>壳级工具页键:要开库(数据都在库旁挂数据库),但不吃模块开关。</summary>
    public static bool IsUtilityPage(string module) =>
        module is "sources" or "history" or "favorites" or "following" or "downloads";

    public bool ShowSources => CurrentModule == "sources";
    public bool ShowHistory => CurrentModule == "history";
    public bool ShowFavorites => CurrentModule == "favorites";
    public bool ShowFollowing => CurrentModule == "following";
    public bool ShowDownloads => CurrentModule == "downloads";

    // —— 欢迎窗/建库向导文案(产品注入) ——

    public string WelcomeWindowTitle => $"{Product.ChineseName} {Product.Brand} · {Product.WindowTitle}";
    public string WelcomeBrand => Product.ChineseName;

    /// <summary>产品标语(欢迎窗副标题)。</summary>
    public string ProductSlogan => Product.WelcomeTagline;
    public string WelcomeTagline => Product.WelcomeTagline;
    public string WelcomeOpenLabel => Product.WelcomeOpenLabel;
    public string WelcomeCreateLabel => Product.WelcomeCreateLabel;
    public string WelcomeHint => Product.WelcomeHint;
    public string WizardHeadline => Product.WizardHeadline;

    /// <summary>向导勾选项(按产品 WizardLabels 生成,IsChecked 双向接 Enable* 开关)。</summary>
    public IReadOnlyList<WizardOption> WizardOptions { get; private set; } = [];

    /// <summary>有无可选模块勾选(无则向导只剩标题与创建钮,音乐产品即此形态)。</summary>
    public bool HasWizardOptions => WizardOptions.Count > 0;

    /// <summary>产品模块集(恒开 + 可插拔)里有没有某模块。</summary>
    public bool IsProductModule(string key) =>
        Product.AlwaysModules.Contains(key) || Product.OptionalModules.Contains(key);

    /// <summary>产品的 AI/MCP 工具模块集;产品外壳按需收窄(默认 null = 全目录)。</summary>
    public virtual IReadOnlySet<CVideo.Infrastructure.Intelligence.AiToolModule>? ProductToolModules() => null;

    /// <summary>
    /// 能力边界:设置页模块开关的运行时交集推给助手(关掉的模块,工具/提示词一起消失)。
    /// </summary>
    public void PushAiRuntimeBoundary()
    {
        if (AiModule is null)
        {
            return;
        }

        var set = new HashSet<CVideo.Infrastructure.Intelligence.AiToolModule>();
        foreach (var (key, module) in new[]
                 {
                     ("gallery", CVideo.Infrastructure.Intelligence.AiToolModule.Gallery),
                     ("cinema", CVideo.Infrastructure.Intelligence.AiToolModule.Cinema),
                     ("netcinema", CVideo.Infrastructure.Intelligence.AiToolModule.NetCinema),
                     ("resources", CVideo.Infrastructure.Intelligence.AiToolModule.Resource),
                     ("tv", CVideo.Infrastructure.Intelligence.AiToolModule.Tv),
                     ("music", CVideo.Infrastructure.Intelligence.AiToolModule.Music),
                 })
        {
            if (IsModuleEnabled(key))
            {
                set.Add(module);
            }
        }

        var product = ProductToolModules();
        if (product is not null)
        {
            set.IntersectWith(product);
        }

        AiModule.ApplyRuntimeModules(set);
    }

    private void RebuildWizardOptions()
    {
        WizardOptions = Product.WizardLabels
            .Select(o => new WizardOption(o.Label, () => EnableOf(o.Key), v => SetEnableOf(o.Key, v)))
            .ToList();
        OnPropertyChanged(nameof(WizardOptions));
    }

    private bool EnableOf(string key) => key switch
    {
        "tv" => EnableTv,
        "cinema" => EnableCinema,
        "netcinema" => EnableNetworkCinema,
        "resources" => EnableResource,
        "ai" => EnableAi,
        _ => true,
    };

    private void SetEnableOf(string key, bool value)
    {
        switch (key)
        {
            case "tv": EnableTv = value; break;
            case "cinema": EnableCinema = value; break;
            case "netcinema": EnableNetworkCinema = value; break;
            case "resources": EnableResource = value; break;
            case "ai": EnableAi = value; break;
        }
    }

    /// <summary>当前库根目录(设置页展示;侧栏不再露出本地路径,腾讯式纯频道导航)。</summary>
    public string? LibraryPath => _session?.PhotoRoot;

    /// <summary>库根目录状态行(设置页展示,已本地化)。</summary>
    public string LibraryStatusLine => string.IsNullOrWhiteSpace(LibraryPath)
        ? Localization.Tr.R(Localization.Language.Settings.LibraryNone)
        : Localization.Tr.F(Localization.Language.Settings.LibraryCurrent, LibraryPath);

    partial void OnCurrentModuleChanged(string value)
    {
        OnPropertyChanged(nameof(ShowGallery));
        OnPropertyChanged(nameof(ShowTV));
        OnPropertyChanged(nameof(ShowCinema));
        OnPropertyChanged(nameof(ShowResource));
        OnPropertyChanged(nameof(ShowNetworkCinema));
        OnPropertyChanged(nameof(ShowAi));
        OnPropertyChanged(nameof(ShowMusic));
        OnPropertyChanged(nameof(ShowSettings));
        OnPropertyChanged(nameof(ShowSources));
        OnPropertyChanged(nameof(ShowHistory));
        OnPropertyChanged(nameof(ShowFavorites));
        OnPropertyChanged(nameof(ShowFollowing));
        OnPropertyChanged(nameof(ShowDownloads));
        foreach (var item in NavItems)
        {
            item.IsSelected = item.Module == value;
        }

        // 频道语义:当前频道仍指向新模块就保持;否则清空(侧栏不再猜第一个映射频道,
        // 避免「影院」入口被猜出的频道项抢走高亮)。
        if (Channels.Count == 0 || ChannelModule(ActiveChannel) != value)
        {
            ActiveChannel = string.Empty;
        }
        RebuildNavItems();
    }

    partial void OnActiveChannelChanged(string value) => RebuildNavItems();

    public bool IsModuleEnabled(string module) => _enabledModules.Contains(module);

    public bool ShowGallery => CurrentModule == "gallery" && IsModuleEnabled("gallery");
    public bool ShowTV => CurrentModule == "tv" && IsModuleEnabled("tv");
    public bool ShowCinema => CurrentModule == "cinema" && IsModuleEnabled("cinema");
    public bool ShowResource => CurrentModule == "resources" && IsModuleEnabled("resources");
    public bool ShowNetworkCinema => CurrentModule == "netcinema" && IsModuleEnabled("netcinema");
    public bool ShowAi => CurrentModule == "ai" && IsModuleEnabled("ai");
    public bool ShowMusic => CurrentModule == "music" && IsModuleEnabled("music");

    // —— 侧栏导航(数据驱动;产品外壳重写 BuildNavItems 定自家结构) ——

    /// <summary>侧栏导航项(分区头与行混排,顺序即显示顺序)。</summary>
    public IReadOnlyList<ShellNavItem> NavItems { get; private set; } = [];

    protected void RebuildNavItems()
    {
        var items = BuildNavItems();
        // 频道项(channel:movie 等)在当前模块恰为该频道落点模块时优先点亮(腾讯式侧栏高亮);
        // 无频道命中才回落模块项。
        var channelModule = ActiveChannel.Length > 0 ? ChannelModule(ActiveChannel) : null;
        ShellNavItem? channelHit = null;
        if (channelModule is not null && CurrentModule == channelModule)
        {
            var channelKey = "channel:" + ActiveChannel;
            channelHit = items.FirstOrDefault(i => i.Module == channelKey);
        }

        foreach (var item in items)
        {
            item.IsSelected = channelHit is not null
                ? ReferenceEquals(item, channelHit)
                : item.Module == CurrentModule;
        }

        NavItems = items;
        OnPropertyChanged(nameof(NavItems));
    }

    /// <summary>
    /// 高亮侧栏动作项(浏览型动作如在线源直达:Module=action:* 不参与 CurrentModule 匹配,
    /// 动作执行后由产品外壳显式点名;后续模块导航经 CurrentModule 赋值自然清掉)。
    /// </summary>
    public void HighlightNavItem(string module)
    {
        foreach (var item in NavItems)
        {
            item.IsSelected = item.Module == module;
        }
    }

    protected virtual List<ShellNavItem> BuildNavItems() => [];

    /// <summary>侧栏动作键(以 action: 前缀的子级行)由产品 VM 解释;壳层默认无动作。</summary>
    public virtual void RunSidebarAction(string action)
    {
    }

    // —— 顶部频道条(原型 8 频道;条 UI 见 ChannelBarView,预置筛选由产品外壳接) ——

    /// <summary>频道键→模块键映射(在线优先):全部落网络影院(分类预置由产品外壳覆写承接)。</summary>
    public static string ChannelModule(string channel) => channel switch
    {
        "movie" or "series" or "anime" or "variety" or "local" or "network" => "netcinema",
        "tv" => "tv",
        _ => "home",
    };

    /// <summary>顶部频道清单(语言切换重建)。</summary>
    public IReadOnlyList<ShellChannel> Channels { get; private set; } = [];

    /// <summary>当前高亮频道键(切模块时自动跟随;经侧栏导航会回落到映射该模块的第一个频道)。</summary>
    [ObservableProperty]
    public partial string ActiveChannel { get; set; } = string.Empty;

    private void RebuildChannels()
    {
        Channels =
        [
            new("home", Tr.R(Lang.Channel.Featured)),
            new("movie", Tr.R(Lang.Channel.Movies)),
            new("series", Tr.R(Lang.Channel.Series)),
            new("anime", Tr.R(Lang.Channel.Anime)),
            new("variety", Tr.R(Lang.Channel.Variety)),
            new("local", Tr.R(Lang.Channel.Local)),
            new("network", Tr.R(Lang.Channel.Network)),
            new("tv", Tr.R(Lang.Channel.Tv)),
        ];
        OnPropertyChanged(nameof(Channels));
    }

    /// <summary>顶部频道导航:先点名高亮再走模块导航(当前模块变化的高亮回落逻辑不会盖掉同映射频道)。</summary>
    public virtual Task NavigateToChannelAsync(string channel)
    {
        ActiveChannel = channel;
        return NavigateToAsync(ChannelModule(channel));
    }

    /// <summary>把界面上的模块勾选/档位/密钥落盘并即时生效。</summary>
    public void SaveAppSettings()
    {
        // 恒开模块全进清单;可插拔模块按勾选。
        var modules = Product.AlwaysModules.ToList();
        foreach (var key in Product.OptionalModules)
        {
            if (EnableOf(key))
            {
                modules.Add(key);
            }
        }

        _enabledModules = modules;
        _settings.Save(WithShellSettings(LibraryPath, modules, ThumbProfileKey));
        if (CurrentModule is "tv" or "cinema" && !IsModuleEnabled(CurrentModule))
        {
            CurrentModule = "gallery";
        }
        else
        {
            OnPropertyChanged(nameof(ShowTV));
            OnPropertyChanged(nameof(ShowCinema));
        }
    }

    /// <summary>缩略图档位在设置文件里的键(空间优先 / 均衡 / 画质优先)。</summary>
    private string ThumbProfileKey => ThumbProfileIndex switch
    {
        0 => "space",
        2 => "big",
        _ => "balanced",
    };

    /// <summary>
    /// 已落盘的设置 + 壳层当前拥有的字段(库路径/模块开关/档位/接口/角色提示词/MCP/语言)。
    /// 必须基于已落盘记录改:整体重建 AppSettings 会把外观、音量、桌面歌词、窗口位置这些别处维护的偏好
    /// 悄悄清回默认值——开一次库、保存一次通用设置就丢一次。
    /// </summary>
    private AppSettings WithShellSettings(string? libraryPath, IReadOnlyList<string> modules, string thumbProfile)
    {
        var role = AiRolePrompt.Trim();
        return _settings.Load() with
        {
            LastLibraryPath = libraryPath,
            TmdbApiKey = TmdbApiKeyForSettings(),
            EnabledModules = modules,
            ThumbProfile = thumbProfile,
            AiBaseUrl = AiBaseUrl.Trim(),
            AiApiKey = AiApiKey.Trim(),
            AiModel = AiModel.Trim(),
            AiAutoApprove = false,
            AiApprovalMode = AiApprovalMode,
            AiToolMode = AiToolMode,
            AiRolePrompt = role.Length == 0 ? null : role[..Math.Min(800, role.Length)],
            LocalLlmEnabled = LocalLlm.Runtime.IsEnabled,
            LocalLlmModel = LocalLlm.Runtime.SelectedOptionId,
            McpEnabled = Mcp.CommittedConfig.Enabled,
            McpPort = Mcp.CommittedConfig.Port,
            McpToken = Mcp.CommittedConfig.Token,
            McpRequireConfirmation = Mcp.CommittedConfig.RequireConfirmation,
            Language = LanguagePreference,
        };
    }

    /// <summary>设置里的 TMDB Key 读回;产品外壳重写为读影院模块的即时值。</summary>
    protected virtual string? TmdbApiKeyForSettings() => _settings.Load().TmdbApiKey;

    /// <summary>从设置文件载入模块开关与档位(启动时调用一次)。</summary>
    public void LoadAppSettings()
    {
        var app = _settings.Load();
        // 产品恒开模块无条件并入(旧版本/跨产品迁移的设置脏数据不得关掉产品本体)。
        _enabledModules = app.Modules.Union(Product.AlwaysModules).ToList();
        EnableTv = _enabledModules.Contains("tv");
        EnableCinema = _enabledModules.Contains("cinema");
        EnableResource = _enabledModules.Contains("resources");
        EnableNetworkCinema = _enabledModules.Contains("netcinema");
        EnableAi = _enabledModules.Contains("ai");
        RebuildWizardOptions();
        ThumbProfileIndex = app.ThumbProfile switch
        {
            "space" => 0,
            "big" => 2,
            _ => 1,
        };
        AiBaseUrl = app.AiBaseUrl ?? string.Empty;
        AiApiKey = app.AiApiKey ?? string.Empty;
        AiModel = app.AiModel ?? string.Empty;
        AiApprovalMode = CVideo.Infrastructure.Intelligence.AiPolicy.NormalizeApprovalMode(
            app.AiApprovalMode, app.AiAutoApprove, Product.DefaultAiApproval);
        AiToolMode = CVideo.Infrastructure.Intelligence.AiPolicy.NormalizeToolMode(app.AiToolMode);
        AiRolePrompt = app.AiRolePrompt ?? string.Empty;
        LocalLlm.LoadFromSettings(app);
        LanguagePreference = string.IsNullOrEmpty(app.Language) ? "zh-CN" : app.Language;
        Localization.LangBootstrap.SetCulture(LanguagePreference);
        RebuildNavItems();
        PushAiRuntimeBoundary();
        // 外观:读上次选的深浅套到主题(没选过 = 产品默认)。
        Appearance.Initialize();
    }

    /// <summary>界面语言偏好(zh-CN / en-US);设置页语言选择器读写。</summary>
    [ObservableProperty]
    public partial string LanguagePreference { get; set; } = "zh-CN";

    public bool IsChineseLanguage => LanguagePreference == "zh-CN";

    /// <summary>切换界面语言:即时生效(XAML 标记扩展绑 Culture 热刷新),重建导航标签并落盘。</summary>
    [RelayCommand]
    public async Task ApplyLanguage(string culture)
    {
        if (string.IsNullOrWhiteSpace(culture) || culture == LanguagePreference)
        {
            return;
        }

        LanguagePreference = culture;
        Localization.LangBootstrap.SetCulture(culture);
        OnPropertyChanged(nameof(IsChineseLanguage));
        // XAML 标记扩展绑 Culture 即时热刷新;VM 生成的标签/芯片/可见墙等待子类重算完再落盘。
        await RaiseLanguageChanged();
        // 只落语言偏好,不把设置页未保存的草稿一起写盘。
        var app = _settings.Load();
        _settings.Save(app with { Language = culture });
    }

    /// <summary>界面语言切换后触发;订阅方(如窗口级组件)可在此重译自身快照文案。</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>语言切换核心:基类刷新导航/库状态行/本地模型推荐,子类覆写刷自家模块。</summary>
    protected virtual Task OnLanguageChanged()
    {
        _ = LocalLlm.RefreshAsync();
        return Task.CompletedTask;
    }

    private async Task RaiseLanguageChanged()
    {
        RebuildNavItems();
        RebuildChannels();
        OnPropertyChanged(nameof(LibraryStatusLine));
        await OnLanguageChanged();
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    partial void OnLanguagePreferenceChanged(string value) => OnPropertyChanged(nameof(IsChineseLanguage));

    /// <summary>打开欢迎窗。</summary>
    [RelayCommand]
    private void OpenWelcome() => RequestWelcome?.Invoke(this, EventArgs.Empty);

    /// <summary>打开图库完成后通知(欢迎窗关闭)。</summary>
    protected void NotifyLibraryOpened() => LibraryOpened?.Invoke(this, EventArgs.Empty);

    /// <summary>切模块;没开库提示;模块开关在设置里控制;产品钩子先行。壳级工具页要开库(数据随库),但不吃模块开关。</summary>
    public async Task NavigateToAsync(string module)
    {
        if (IsPlayerOpen)
        {
            // 腾讯视频节奏:导航即收起内嵌播放层(进度在播放视图卸载时落盘)。
            ClosePlayer();
        }

        // 首页是壳级入口(外部进程参数直播也落它),不随模块停放收起。
        var isAlwaysOpen = module is "gallery" or "settings" or "home";
        if (!isAlwaysOpen && _session is null)
        {
            StatusLine = Tr.R(Lang.Main.NeedLibrary);
            return;
        }

        if (!isAlwaysOpen && !IsUtilityPage(module) && !IsModuleEnabled(module))
        {
            StatusLine = Tr.R(Lang.Main.ModuleParked);
            return;
        }

        // 进壳级工具页即重新聚合:库里刚发生的增删立刻可见。
        switch (module)
        {
            case "sources":
                Sources.Refresh();
                break;
            case "history":
                HistoryPage.Refresh();
                break;
            case "favorites":
                Favorites.Refresh();
                break;
            case "following":
                Following.Refresh();
                break;
            case "downloads":
                DownloadsPage.Refresh();
                break;
        }

        await OnNavigateModuleAsync(module);
        CurrentModule = module;
    }

    /// <summary>
    /// 聚合页点开条目:广播跨层打开事件(模块可订阅做条目落位)后跳对应模块。
    /// </summary>
    public async Task OpenCollectionItemAsync(CollectionItemViewModel row)
    {
        CVideo.Infrastructure.Messaging.InProcessEventBus.Instance.Publish(
            new CVideo.Infrastructure.Messaging.OpenLibraryItemEvent(row.ModuleKey, row.Payload, row.Title));
        await NavigateToAsync(row.ModuleKey);
    }

    /// <summary>从观看历史重播:本地文件走续看管线,直播起时移播放器;文件已被移走则如实提示。</summary>
    public void ReplayHistoryItem(string kind, string source, string title)
    {
        if (kind == "live")
        {
            PlayLiveTv(title, source);
            return;
        }

        if (File.Exists(source))
        {
            PlayFile(title, source);
            return;
        }

        StatusLine = Tr.F(Lang.History.FileGone, title);
    }

    /// <summary>导航前置钩子(如影院导入影片目录);产品外壳按需重写。</summary>
    protected virtual Task OnNavigateModuleAsync(string module) => Task.CompletedTask;

    /// <summary>打开 AI 浮窗(可选带一句要发的提问)。</summary>
    public async Task OpenAiDockAsync(string? question = null)
    {
        IsAiDockOpen = true;
        AiModule?.RefreshSourceHeadline(); // 来源小字按当下设置重算(设置页改完回来即反映)
        if (!string.IsNullOrWhiteSpace(question) && AiModule is not null)
        {
            AiModule.Input = question.Trim();
            await AiModule.SendCommand.ExecuteAsync(null);
        }
    }

    /// <summary>打开 AI 浮窗并预填草稿(播放页「问问 AI」;不自动发送,用户可改,M96)。</summary>
    public void OpenAiDockDraft(string draft)
    {
        IsAiDockOpen = true;
        AiModule?.RefreshSourceHeadline();
        if (AiModule is { } ai && draft.Length > 0)
        {
            ai.Input = draft;
        }
    }

    /// <summary>收起 AI 浮窗。</summary>
    [RelayCommand]
    private void CloseAiDock() => IsAiDockOpen = false;

    /// <summary>打开 AI 浮窗(FAB 点击):来源小字按当下设置重算。</summary>
    [RelayCommand]
    private void OpenAiDock()
    {
        IsAiDockOpen = true;
        AiModule?.RefreshSourceHeadline();
    }

    /// <summary>标题栏搜索:回车走产品功能搜索;空查询也路由(音乐产品借此清除曲库筛选)。</summary>
    [RelayCommand]
    private async Task SubmitTitleSearchAsync()
    {
        var query = TitleSearch.Trim();
        await RouteSearchAsync(query);
    }

    /// <summary>标题栏「问 AI」:展开浮窗并把问题直接发给助手。</summary>
    [RelayCommand]
    private async Task AskAiAsync()
    {
        var query = TitleSearch.Trim();
        TitleSearch = string.Empty;
        await OpenAiDockAsync(query.Length == 0 ? null : query);
    }

    /// <summary>功能搜索路由:产品外壳各自落到自家模块搜索(图库关键词/网络影院/曲库)。</summary>
    public virtual async Task RouteSearchAsync(string query)
    {
        await NavigateToAsync(Product.DefaultModule);
    }

    /// <summary>导航后的扫描钩子:图库产品重写为首扫 + 首页加载。</summary>
    protected virtual Task OnLibraryOpenedAsync() => Task.CompletedTask;

    /// <summary>侧栏「重新扫描」;图库产品重写,其余产品无操作。</summary>
    public virtual Task RescanAsync() => Task.CompletedTask;

    /// <summary>侧栏「切换库文件夹」按钮文案;产品可改。</summary>
    public virtual string ChooseLibraryLabel => Tr.R(Lang.Main.ChooseLibrary);

    /// <summary>开库:切会话 → 产品装配模块 → 产品首扫 → 设置落盘 → 通知就绪。</summary>
    public async Task OpenLibraryAsync(string photoRoot)
    {
        IsBusy = true;
        try
        {
            SwitchLibrary(photoRoot);
            await OnLibraryOpenedAsync();
            _settings.Save(WithShellSettings(photoRoot, _enabledModules.ToList(), ThumbProfileKey));
            LoadAppSettings();
            NotifyLibraryOpened();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 启动开库(在线优先):有历史库直接开;没有就静默建默认数据目录开,
    /// 不再弹选文件夹引导——内容全部来自在线源,本地目录只是数据库落点。
    /// </summary>
    public async Task OpenLastLibraryAsync()
    {
        try
        {
            var last = _settings.Load().LastLibraryPath;
            if (last is null || !Directory.Exists(last))
            {
                last = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CVideo", "libraries", "default");
                Directory.CreateDirectory(last);
            }

            await OpenLibraryAsync(last);
        }
        finally
        {
            // 开库失败也要放行等待方(启动参数播放/拖入播放挂在这),错误由调用方落状态行。
            _libraryReady.TrySetResult();
        }
    }

    /// <summary>切库:建会话 → 产品装配模块 → 数据库属性通知。</summary>
    protected virtual void SwitchLibrary(string photoRoot)
    {
        _session = _sessionFactory.Create(photoRoot);
        HasLibrary = true;
        // 会话就绪即放行播放等待方(拖入/启动参数):模块构建与聚合墙 Reload 可能因死源长时间阻塞。
        _libraryReady.TrySetResult();
        ConstructModules();
        OnPropertyChanged(nameof(Playback));
        OnPropertyChanged(nameof(History));
        OnPropertyChanged(nameof(Cinema));
        OnPropertyChanged(nameof(Resources));
        OnPropertyChanged(nameof(TV));
        OnPropertyChanged(nameof(LibraryPath));
        OnPropertyChanged(nameof(LibraryStatusLine));
    }

    /// <summary>AI 助手模块(产品外壳覆写;能力边界推送经此)。</summary>
    public virtual AiViewModel? AiModule { get; set; }

    /// <summary>产品装配点:开库后构建自家模块视图模型(电视/影院/AI 等)。</summary>
    protected virtual void ConstructModules()
    {
    }

    // —— 统一播放管线:各产品的视频入口都汇到这里,内核由 PlaybackRouter 选型 ——

    /// <summary>统一视频播放入口;forceVlc 用于失败重开。</summary>
    protected void PlayFile(string title, string filePath) => PlayFile(title, filePath, forceVlc: false);

    protected void PlayFile(string title, string filePath, bool forceVlc)
    {
        var session = _session;
        if (session is null)
        {
            return;
        }

        // 起播即记历史(行按来源键去重),进度落盘时同步位置 —— 观看历史页与原型一致只陈列真实看过的。
        session.History.Record(title, "local", filePath);
        var resume = session.Playback.GetResumable(filePath)?.PositionMs ?? 0;
        _ = OpenLocalAsync(title, new Uri(filePath), resume,
            (position, duration) =>
            {
                _session?.Playback.Save(filePath, position, duration);
                _session?.History.UpdatePosition(filePath, position, duration);
            }, forceVlc);
    }

    /// <summary>起播收尾:路由选内核后展开内嵌播放层(PlayerReady 仅供兼容监听)。</summary>
    private async Task OpenLocalAsync(string title, Uri source, long resume,
        Action<long, long>? persist, bool forceVlc = false)
    {
        var player = await PlayerViewModel.CreateAsync(
            title, source, resume, persist, forceVlc: forceVlc,
            introAutoSkip: Settings.Load().IntroAutoSkip);
        OpenEmbeddedPlayer(player);
    }

    /// <summary>直播电视起播:固定 libvlc(MF 不接 HLS),时移版播放器,不落播放进度。
    /// M45:带同名频道备用线路,起播失败播放器自动换线(关当前窗→用剩余线路重开)。</summary>
    protected void PlayLiveTv(string title, string url, IReadOnlyList<string>? alternateUrls = null)
    {
        if (_session is null)
        {
            return;
        }

        _session.History.Record(title, "live", url);
        _ = OpenLiveTvAsync(title, url, alternateUrls);
    }

    private async Task OpenLiveTvAsync(string title, string url, IReadOnlyList<string>? alternateUrls = null)
    {
        var player = await PlayerViewModel.CreateAsync(title, new Uri(url), isLive: true);
        if (alternateUrls is { Count: > 0 })
        {
            var rest = alternateUrls.Skip(1).ToList();
            player.AttachLiveReopen(() => OpenLiveTvAsync(title, alternateUrls[0], rest));
        }

        OpenEmbeddedPlayer(player);
    }

    /// <summary>菜单「打开媒体文件」:选一个视频文件直接起播(不落库,进度照常续记)。</summary>
    public async Task OpenMediaFileAsync(Window? window)
    {
        var storage = window?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var videoType = new FilePickerFileType(Tr.R(Lang.Picker.VideoFileType));
        foreach (var pattern in new[] { "*.mkv", "*.mp4", "*.avi", "*.mov", "*.wmv", "*.flv", "*.ts", "*.webm", "*.m2ts" })
        {
            videoType.Patterns.Add(pattern);
        }

        var options = new FilePickerOptions { Title = Tr.R(Lang.Picker.MediaFile) };
        options.FileTypes.Add(videoType);
        var file = await storage.OpenFileAsync(options);
        if (file is { } picked && !string.IsNullOrWhiteSpace(picked.Path) && File.Exists(picked.Path))
        {
            PlayFile(Path.GetFileNameWithoutExtension(picked.Path), picked.Path);
        }
    }

    /// <summary>
    /// 进程参数直播(CVideo.exe &lt;url&gt;):外部拉起播放测试,网络流走统一管线进独立播放窗。
    /// 标题取路径末段(空则用主机名)。
    /// </summary>
    /// <summary>拖入视频文件播放(在线优先产品下本地播放的唯一入口)。</summary>
    public void PlayDroppedFiles(IReadOnlyList<string> files)
    {
        var target = files.FirstOrDefault(File.Exists);
        if (target is null)
        {
            return;
        }

        PlayFile(Path.GetFileNameWithoutExtension(target), target);
    }

    /// <summary>开库完成信号:启动参数播放/拖入播放可能早于开库到达,先等库就绪。</summary>
    private readonly TaskCompletionSource _libraryReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task PlayUrlFromArgumentAsync(string url)
    {
        try
        {
            await _libraryReady.Task;
            try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/player-open.log", "arg-play url=" + url + " session=" + (_session is not null) + Environment.NewLine); } catch { }
            if (!(Uri.TryCreate(url, UriKind.Absolute, out var source) && source.Scheme is "http" or "https"))
            {
                // 本地路径:走 PlayFile 同管线(进度/历史照记)。
                if (File.Exists(url))
                {
                    PlayFile(Path.GetFileNameWithoutExtension(url), url);
                }

                return;
            }

            var leaf = source.AbsolutePath.Split('/').LastOrDefault(static s => s.Length > 0);
            var title = string.IsNullOrEmpty(leaf)
                ? source.Host
                : Uri.UnescapeDataString(leaf);
            var player = await PlayerViewModel.CreateAsync(title, source);
            OpenEmbeddedPlayer(player);
        }
        catch (Exception ex)
        {
            try { System.IO.File.AppendAllText(@"D:/github/my/cvideo-debug/player-open.log", "arg-play ERR: " + ex.Message + Environment.NewLine); } catch { }
        }
    }

}
