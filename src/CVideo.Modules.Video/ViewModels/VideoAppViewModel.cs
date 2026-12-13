using System.Collections.ObjectModel;
using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.Platform;
using CVideo.Playback.Engine;
using CVideo.Shell.ViewModels;
using CVideo.Shell.ViewModels.Ai;
using CommunityToolkit.Mvvm.ComponentModel;
using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;
using ShellLang = CVideo.Shell.Localization.Language;
using ShellTr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>
/// 影视产品外壳:影院/网络影院/网络资源/电视四模块装配 + 内置源播种;
/// 壳层导航与播放管线在 <see cref="ShellViewModel"/>。
/// </summary>
public partial class VideoAppViewModel : ShellViewModel
{
    public VideoAppViewModel(
        ShellProduct product,
        ILibrarySessionFactory sessionFactory,
        Func<VideoPlayerSession> playerFactory,
        SettingsStore settings)
        : base(product, sessionFactory, playerFactory, settings)
    {
    }

    /// <summary>电视模块(开库后创建)。</summary>
    public TVViewModel? TvModule { get; private set; }

    /// <summary>影院模块(开库后创建)。</summary>
    public CinemaViewModel? CinemaModule { get; private set; }

    /// <summary>网络资源模块(开库后创建)。</summary>
    public ResourceViewModel? ResourceModule { get; private set; }

    /// <summary>网络影院模块(开库后创建;CMS 源聚合海报墙)。</summary>
    public NetworkCinemaViewModel? NetworkCinemaModule { get; private set; }

    /// <summary>AI 助手模块(开库后创建,工具面 = 影院/资源/电视)。</summary>
    public override AiViewModel? AiModule { get; set; }

    /// <summary>CVideo 工具箱:影院 + 网络资源 + 电视(网络影院暂无独立工具)。</summary>
    /// <summary>产品配置的 AI 欢迎案例(product.json 的 welcomeCases);未配置返回 null 走默认集。</summary>
    public IReadOnlyList<WelcomeCaseViewModel>? ProductWelcomeCases() =>
        Product.WelcomeCases.Count == 0
            ? null
            : Product.WelcomeCases.Select(w => new WelcomeCaseViewModel(
                w.Title, w.Detail, w.Prompt, w.TitleEn, w.DetailEn, w.PromptEn)).ToList();

    public override IReadOnlySet<CVideo.Infrastructure.Intelligence.AiToolModule>? ProductToolModules() =>
        new HashSet<CVideo.Infrastructure.Intelligence.AiToolModule>
        {
            CVideo.Infrastructure.Intelligence.AiToolModule.Cinema,
            CVideo.Infrastructure.Intelligence.AiToolModule.Resource,
            CVideo.Infrastructure.Intelligence.AiToolModule.Tv,
            CVideo.Infrastructure.Intelligence.AiToolModule.NetCinema,
        };

    /// <summary>CVideo 侧栏(腾讯式文字导航):媒体分区(频道带预置筛选) + 管理分区。</summary>
    protected override List<ShellNavItem> BuildNavItems() =>
    [
        new("", ShellTr.R(ShellLang.Nav.SectionMedia), "", isSection: true, accent: "CVideoModeCinema"),
        new("home", "首页", "House"),
        new("channel:movie", "电影", "Clapperboard"),
        new("channel:series", "电视剧", "TvMinimal"),
        new("channel:anime", "动漫", "Sparkle"),
        new("channel:variety", "综艺", "Mic"),
        new("cinema", ShellTr.R(ShellLang.Nav.Cinema), "Library"),
        new("netcinema", ShellTr.R(ShellLang.Nav.NetCinema), "Film"),
        new("resources", ShellTr.R(ShellLang.Nav.Resources), "Globe"),
        new("tv", ShellTr.R(ShellLang.Nav.Tv), "Tv"),
        new("", ShellTr.R(ShellLang.Nav.SectionManage), "", isSection: true, accent: "CVideoModeGallery"),
        new("sources", ShellTr.R(ShellLang.Nav.Sources), "Database"),
        new("favorites", "我的收藏", "Heart"),
        new("following", "我的追剧", "Bookmark"),
        new("downloads", "下载任务", "Download"),
        new("history", "播放记录", "History"),
        ..base.BuildNavItems(),
    ];

    /// <summary>设置里的 TMDB Key:优先取影院模块的即时值。</summary>
    protected override string? TmdbApiKeyForSettings() =>
        CinemaModule is not null && CinemaModule.TmdbApiKey.Length > 0
            ? CinemaModule.TmdbApiKey
            : Settings.Load().TmdbApiKey;

    /// <summary>首次开库即扫描用户选择的影片根目录,避免新库进入首页后一直是空白。</summary>
    protected override async Task OnLibraryOpenedAsync()
    {
        if (CinemaModule is { } cinema && LibraryPath is { } root && Directory.Exists(root))
        {
            await cinema.ScanFolderAsync(root);
        }
    }

    /// <summary>侧栏重新扫描:优先使用影院记住的影片根目录,否则回退当前库根目录。</summary>
    public override async Task RescanAsync()
    {
        var root = CinemaModule?.MoviesRoot ?? LibraryPath;
        if (CinemaModule is { } cinema && root is not null && Directory.Exists(root))
        {
            await cinema.ScanFolderAsync(root);
        }
    }

    /// <summary>
    /// 顶部频道承接:电影/剧集/动漫/综艺落影院模块并应用预置筛选(真实分类/类型,库里没有的类型回全部);
    /// 精选/本地影院/网络影院/电视走壳层默认映射。
    /// </summary>
    public override async Task NavigateToChannelAsync(string channel)
    {
        if (channel is "movie" or "series" or "anime" or "variety")
        {
            await NavigateToAsync("cinema");
            CinemaModule?.ApplyChannelPreset(channel);
            ActiveChannel = channel;
            return;
        }

        await base.NavigateToChannelAsync(channel);
    }

    /// <summary>侧栏/菜单动作:影院视图模式直达(海报墙/列表;影院未就绪时忽略)。</summary>
    public override void RunSidebarAction(string action)
    {
        if (CinemaModule is { } cinema)
        {
            switch (action)
            {
                case "viewmode:posters":
                    cinema.SetViewModeIndex(1);
                    return;
                case "viewmode:list":
                    cinema.SetViewModeIndex(3);
                    return;
            }
        }

        base.RunSidebarAction(action);
    }

    /// <summary>导航前置钩子:进影院页时把影片目录增量导入一次。</summary>
    protected override async Task OnNavigateModuleAsync(string module)
    {
        if (module != "cinema")
        {
            return;
        }

        var module0 = CinemaModule;
        if (module0 is not null && module0.MoviesRoot is not null)
        {
            var cinema = Cinema!;
            var count = await Task.Run(() => cinema.ImportFolder(module0.MoviesRoot));
            module0.Reload();
            if (count > 0)
            {
                module0.StatusLine = Tr.F(Lang.Vm.AppNewImportsFormat, count);
            }
        }
    }

    /// <summary>标题栏功能搜索:落到网络影院关键词(跨源聚合墙)。</summary>
    public override async Task RouteSearchAsync(string query)
    {
        await NavigateToAsync("netcinema");
        if (NetworkCinemaModule is { } net)
        {
            net.SearchText = query;
            net.Reload();
        }
    }

    /// <summary>模块随库重建:影视数据都在旁挂目录里。</summary>
    protected override void ConstructModules()
    {
        var session = _session!;
        TvModule = new TVViewModel(session.TV, _playerFactory, PlayFile, PlayLiveTv,
            () => CVideo.Playback.Engine.VideoPlayerSession.CreateOnSharedCore());
        CinemaModule = new CinemaViewModel(
            session.Cinema, _settings, _playerFactory, session.Playback, PlayFile, Product.DataRoot);
        ResourceModule = new ResourceViewModel(session.Resources, _playerFactory, session.NetworkCinema)
        {
            Downloads = session.Downloads,
            OpenPlayer = OpenEmbeddedPlayer,
        };
        NetworkCinemaModule = new NetworkCinemaViewModel(
            session.NetworkCinema, session.Resources, _settings, session.Playback)
        {
            PlayerFactory = _playerFactory,
            Downloads = session.Downloads,
            OpenPlayer = OpenEmbeddedPlayer,
        };
        NetworkCinemaModule.BuildCategories();
        NetworkCinemaModule.Reload();
        var aiTools = new CVideo.Infrastructure.Intelligence.AiTools(
            session.Store, session.PhotoRoot, session.Cinema, session.TV,
            session.Resources, session.Playback, PlayFile);
        _aiTools = aiTools;
        AiModule = new AiViewModel(aiTools, _settings, ProductToolModules(), ProductWelcomeCases(),
            defaultApprovalMode: Product.DefaultAiApproval);
        OnPropertyChanged(nameof(TvModule));
        OnPropertyChanged(nameof(CinemaModule));
        OnPropertyChanged(nameof(ResourceModule));
        OnPropertyChanged(nameof(NetworkCinemaModule));
        OnPropertyChanged(nameof(AiModule));
        // 调试/自动化:CVIDEO_AUTOPLAY 指向媒体地址时,模块建好后自动起播(软件帧链路验证)。
        _ = TryAutoPlayFromEnvironmentAsync();
    }

    /// <summary>CVIDEO_AUTOPLAY 指向媒体地址时自动起播(软件帧链路的确定性入口)。</summary>
    private async Task TryAutoPlayFromEnvironmentAsync()
    {
        var url = Environment.GetEnvironmentVariable("CVIDEO_AUTOPLAY");
        if (string.IsNullOrWhiteSpace(url)) return;
        await Task.Delay(3000);
        var player = await PlayerViewModel.CreateAsync("自动播放", new Uri(url));
        OpenEmbeddedPlayer(player);
    }

    /// <summary>语言切换:同步刷新影院/网络影院/网络资源/电视四模块的标签与可见墙。</summary>
    protected override async Task OnLanguageChanged()
    {
        await base.OnLanguageChanged();
        AiModule?.WelcomeCasesApplyLanguage(IsChineseLanguage);
        CinemaModule?.RefreshLocalized();
        NetworkCinemaModule?.RefreshLocalized();
        ResourceModule?.RefreshLocalized();
        TvModule?.RefreshLocalized();
    }
}
