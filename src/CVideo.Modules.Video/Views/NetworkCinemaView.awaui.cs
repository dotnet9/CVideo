using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;
using CVideo.Shell.Views;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.Views;

/// <summary>
/// 网络影院海报卡(旧 NCCardView 内联迁移):跨源归并条目,挂载即拉海报,
/// 按卡片 VM 自己的重渲染(海报到位即时上墙),单击直接播放(独立窗跳转,墙面不动)。
/// </summary>
public sealed partial class NCCard : Component
{
    /// <summary>卡 VM。</summary>
    public NCItemViewModel? Card { get; set; }

    private IDisposable? _bind;
    private NCItemViewModel? _bound;

    protected override void OnMount()
    {
        Bind();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _bind?.Dispose();
        _bind = null;
        _bound = null;
        base.OnUnmount();
    }

    protected override bool PropsEqual(Component other) => other is NCCard o && ReferenceEquals(Card, o.Card);

    protected override void AdoptProps(Component other)
    {
        if (other is NCCard o)
        {
            Card = o.Card;
        }

        // 墙面重建后卡 VM 换新:重挂绑定并重查海报。
        if (!ReferenceEquals(_bound, Card))
        {
            Bind();
        }
    }

    void Bind()
    {
        _bind?.Dispose();
        _bind = null;
        _bound = Card;
        if (Card is not { } card)
        {
            return;
        }

        _bind = VmBinder.Attach(card, Invalidate);
        card.RequestPoster();
    }

    /// <summary>卡片节点:140×210 海报区 + 标题/来源/元信息;右上角源数/集数角标。</summary>
    protected override Node Build()
    {
        var root = new Div { Class = "nc-card", OnClick = _ => Card?.PlayDirect() };
        if (Card is not { } card)
        {
            return root;
        }

        // 海报区:无海报露标题占位,右上评分、右下「N 源 / N 集」角标。
        var cover = new Div { Class = "nc-cover" };
        cover.Children.Add(new AwAUI.UI.Text(card.Title) { Class = "nc-covertitle" });
        if (card.Poster is { } poster)
        {
            cover.Children.Add(new AwAUI.UI.Image
            {
                Source = AwAUI.UI.ImageSource.FromBitmap(poster),
                Style = "position:absolute;left:0;top:0;width:100%;height:100%;object-fit:cover;",
            });
        }

        if (card.HasRating)
        {
            cover.Children.Add(new Div
            {
                Class = "nc-badge nc-badge-top",
                Children = [new AwAUI.UI.Text(card.RatingText) { Class = "nc-badgetext" }],
            });
        }

        if (card.HasBadge)
        {
            cover.Children.Add(new Div
            {
                Class = "nc-badge nc-badge-bottom",
                Children = [new AwAUI.UI.Text(card.BadgeText) { Class = "nc-badgetext" }],
            });
        }

        root.Children.Add(cover);
        root.Children.Add(new Div
        {
            Class = "nc-cardbody",
            Children =
            [
                new AwAUI.UI.Text(card.Title) { Class = "nc-cardtitle" },
                new AwAUI.UI.Text(card.SourceLine) { Class = "nc-cardsource" },
                new AwAUI.UI.Text(card.MetaLine) { Class = "nc-cardmeta" },
            ],
        });
        return root;
    }
}

/// <summary>
/// 网页源海报卡(旧 NetworkCinemaView 内联卡迁移):封面经适配器带防盗链头懒加载,
/// 单击进网页源详情。
/// </summary>
public sealed partial class NCWebCard : Component
{
    /// <summary>卡 VM。</summary>
    public WebItemViewModel? Card { get; set; }

    /// <summary>单击回调(宿主转 OpenWebItemCommand)。</summary>
    public Action<WebItemViewModel>? OpenRequested { get; set; }

    private IDisposable? _bind;
    private WebItemViewModel? _bound;

    protected override void OnMount()
    {
        Bind();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _bind?.Dispose();
        _bind = null;
        _bound = null;
        base.OnUnmount();
    }

    protected override bool PropsEqual(Component other) =>
        other is NCWebCard o && ReferenceEquals(Card, o.Card) && OpenRequested == o.OpenRequested;

    protected override void AdoptProps(Component other)
    {
        if (other is NCWebCard o)
        {
            Card = o.Card;
            OpenRequested = o.OpenRequested;
        }

        // 卡片换新:重挂绑定并重查封面。
        if (!ReferenceEquals(_bound, Card))
        {
            Bind();
        }
    }

    void Bind()
    {
        _bind?.Dispose();
        _bind = null;
        _bound = Card;
        if (Card is not { } card)
        {
            return;
        }

        _bind = VmBinder.Attach(card, Invalidate);
        card.RequestPoster();
    }

    /// <summary>卡片节点:150×200 封面区(无封面露标题)+ 标题与备注。</summary>
    protected override Node Build()
    {
        var root = new Div
        {
            Class = "nc-webcard",
            OnClick = _ =>
            {
                if (Card is { } card)
                {
                    OpenRequested?.Invoke(card);
                }
            },
        };
        if (Card is not { } card)
        {
            return root;
        }

        var cover = new Div { Class = "nc-webcover" };
        cover.Children.Add(new AwAUI.UI.Text(card.Title) { Class = "nc-webcovertitle" });
        if (card.Poster is { } poster)
        {
            cover.Children.Add(new AwAUI.UI.Image
            {
                Source = AwAUI.UI.ImageSource.FromBitmap(poster),
                Style = "position:absolute;left:0;top:0;width:100%;height:100%;object-fit:cover;",
            });
        }

        root.Children.Add(cover);
        root.Children.Add(new Div
        {
            Class = "nc-webtext",
            Children =
            [
                new AwAUI.UI.Text(card.Title) { Class = "nc-webtitle" },
                new AwAUI.UI.Text(card.Remark) { Class = "nc-webremark" },
            ],
        });
        return root;
    }
}

/// <summary>
/// 网络影院面板:CMS 源聚合海报墙、选源播放、关注与更新日历;网页源模式带防盗链头。
/// 播放事件(带进度键/防盗链头)在视图侧转成播放会话弹模态播放窗。
/// </summary>
public partial class NetworkCinemaView
{
    /// <summary>详情封面图铺满封面的内联样式。</summary>
    public const string CoverImgStyle = "position:absolute;left:0;top:0;width:100%;height:100%;object-fit:cover;";

    private readonly State<Bitmap?> _detailPoster = new((Bitmap?)null);
    private NetworkCinemaViewModel? _vm;
    private IDisposable? _vmBind;

    /// <summary>聚合墙分页:每页 24,加载更多追加(137 卡全量渲染压渲染管线)。</summary>
    public int WallCount { get; private set; } = 24;

    /// <summary>聚合墙加载更多:翻页 + 重渲染。</summary>
    public void LoadMoreWall()
    {
        WallCount += 24;
        Invalidate();
    }

    /// <summary>挂下一集(M44):分集点击时算好相邻集,播放窗口创建后附上。</summary>
    private (string Title, Func<Task> Play)? _pendingNext;

    /// <summary>网络影院 VM(库切换重建模块时经 setter 重挂事件与绑定)。</summary>
    public NetworkCinemaViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value))
            {
                return;
            }

            DetachVm();
            _vm = value;
            if (IsMounted)
            {
                BindVm();
            }

            Invalidate();
        }
    }

    /// <summary>详情海报位图源(未加载为 null)。</summary>
    public AwAUI.UI.ImageSource? DetailPosterSrc =>
        _detailPoster.Value is { } bitmap ? AwAUI.UI.ImageSource.FromBitmap(bitmap) : null;

    protected override void OnMount()
    {
        BindVm();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        DetachVm();
        base.OnUnmount();
    }

    void BindVm()
    {
        if (_vm is null)
        {
            return;
        }

        // VM PropertyChanged → UI 线程重渲染;详情海报另听 Selected 变化。
        _vmBind = VmBinder.Attach(_vm, Invalidate);
        _vm.PropertyChanged += OnVmPropertyChanged;
        // 播放事件 → 播放窗口(进度键直传,播放器落盘续看;网页源带防盗链头固定 libvlc)。
        _vm.PlayRequested += OnPlayRequested;
        _vm.WebPlayRequested += OnWebPlayRequested;
        _vm.BuildCategories();
        _vm.Reload();
        RefreshDetailPoster();
    }

    void DetachVm()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm.PlayRequested -= OnPlayRequested;
            _vm.WebPlayRequested -= OnWebPlayRequested;
        }

        _vmBind?.Dispose();
        _vmBind = null;
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NetworkCinemaViewModel.Selected))
        {
            AwUi.Post(RefreshDetailPoster);
        }
    }

    /// <summary>详情海报:条目海报 URL 懒加载(用 VM 的加载管线)。</summary>
    void RefreshDetailPoster()
    {
        _detailPoster.Value = null;
        if (_vm?.Selected is not { } card || card.Item.Poster is not { } url)
        {
            return;
        }

        _vm.LoadDetailPosterAsync(url, bitmap => _detailPoster.Value = bitmap);
    }

    // —— 顶栏 ——

    void SetSearch(string value)
    {
        if (_vm is { } vm)
        {
            vm.SearchText = value;
        }
    }

    /// <summary>搜索框回车:套筛选。</summary>
    void SubmitSearch(string value)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        vm.SearchText = value;
        _ = vm.ApplyFiltersCommand.ExecuteAsync(null);
    }

    // —— 详情 ——

    /// <summary>分集点击(M44):先算好相邻下一集,再请求播放。</summary>
    void PlayEpisode(NCEpisodeItem episode)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        var episodes = vm.Episodes;
        var index = episodes.IndexOf(episode);
        _pendingNext = null;
        if (index >= 0 && index + 1 < episodes.Count)
        {
            var next = episodes[index + 1];
            _pendingNext = (next.Episode.Title, () =>
            {
                vm.PlayEpisode(next);
                return Task.CompletedTask;
            });
        }

        vm.PlayEpisode(episode);
    }

    /// <summary>分集下载:CMS 直链进下载队列;队列不可用(没开库)由 VM 状态行提示。</summary>
    void DownloadEpisode(NCEpisodeItem episode) => _vm?.DownloadEpisode(episode);

    /// <summary>网页源卡片单击进详情。</summary>
    /// <summary>网源卡片单击:直接播放(独立窗跳转,墙面不动);详情浏览走页面内既有入口。</summary>
    void OpenWebCard(WebItemViewModel card) => _ = _vm?.PlayWebCardDirectAsync(card);

    // —— 播放:VM 事件 → 模态播放窗 ——

    void OnPlayRequested(object? sender, (string Title, Uri Url, string ProgressKey) request) =>
        _ = OpenPlayerAsync(request.Title, request.Url, request.ProgressKey);

    void OnWebPlayRequested(object? sender, (string Title, Uri Url, IReadOnlyDictionary<string, string> Headers, long ResumeMs) request) =>
        _ = OpenWebPlayerSafeAsync(request.Title, request.Url, request.Headers, request.ResumeMs);

    /// <summary>网页源播放窗打开失败不吞异常:落到状态行(独窗静默失败最难查)。</summary>
    private async Task OpenWebPlayerSafeAsync(string title, Uri url,
        IReadOnlyDictionary<string, string> headers, long resumeMs)
    {
        try
        {
            await OpenWebPlayerAsync(title, url, headers, resumeMs).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (_vm is { } vm)
            {
                vm.WebStatusLine = $"播放窗口打开失败:{ex.Message}";
            }
        }
    }

    /// <summary>CMS 分集播放:进度回写 + 自动连播(设置直读)。播放进主窗内嵌层,不再弹独立窗。</summary>
    private async Task OpenPlayerAsync(string title, Uri source, string progressKey)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        var player = await PlayerViewModel.CreateAsync(title, source,
            persist: (position, duration) => vm.SaveProgress(progressKey, position, duration),
            autoNext: vm.Settings.Load().AutoNextEpisode);
        if (_pendingNext is { } next)
        {
            _pendingNext = null;
            player.AttachNext(next.Title, next.Play);
        }

        AttachCmsSidebar(player, vm, progressKey);
        vm.OpenPlayer?.Invoke(player);
    }

    /// <summary>
    /// CMS 直接播放的右栏挂载:卡片直播快照(全量分集 + 线路)→ 播放窗右栏。
    /// 线路切换 = SwitchCmsLineAsync 换源起播第 1 集(重走本流程,快照自带新态);无快照(详情页分集点播)不挂。
    /// </summary>
    private void AttachCmsSidebar(PlayerViewModel player, NetworkCinemaViewModel vm, string progressKey)
    {
        var (episodes, lines, activeLine, cmsTitle) = vm.TakePendingCms();
        if (episodes.Count == 0)
        {
            return;
        }

        var entries = episodes
            .Select(e => (e.Episode.Title, (Func<Task>)(() =>
            {
                vm.PlayEpisode(e);
                return Task.CompletedTask;
            })))
        .ToList();
        var playLeaf = player.Source.OriginalString.Split('/').LastOrDefault() ?? string.Empty;
        var activeIndex = 0;
        for (var i = 0; i < episodes.Count; i++)
        {
            if (episodes[i].Episode.Url.EndsWith(playLeaf, StringComparison.OrdinalIgnoreCase))
            {
                activeIndex = i;
                break;
            }
        }

        IReadOnlyList<(string Label, Func<Task> Switch)>? lineEntries = null;
        string? activeLineLabel = null;
        if (lines.Count > 1)
        {
            activeLineLabel = lines.FirstOrDefault(l => l.SourceId == activeLine).Label;
            lineEntries = lines
                .Select(l => (l.Label, (Func<Task>)(() => vm.SwitchCmsLineAsync(l.SourceId))))
                .ToList();
        }

        player.AttachEpisodes(cmsTitle, entries, activeIndex,
            qualities: null, activeQuality: null,
            episodeDurations: null,
            detailMeta: null, detailOverview: null,
            lines: lineEntries, activeLine: activeLineLabel);
    }

    /// <summary>
    /// 网页源播放:带请求头起播(进度暂不落库,网页源键与 CMS 不同构)。
    /// 详情开着时右栏挂选集;红果源再挂清晰度档位(切换即重取流续播)。
    /// </summary>
    private async Task OpenWebPlayerAsync(string title, Uri source,
        IReadOnlyDictionary<string, string> headers, long resumeMs)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        var player = await PlayerViewModel.CreateAsync(title, source,
            resumeMs: resumeMs, forceVlc: true, headers: headers);
        if (vm.WebEpisodes.Count > 0)
        {
            var entries = vm.WebEpisodes
                .Select(e => (e.Label, (Func<Task>)(() => vm.PlayWebEpisodeAsync(e))))
                .ToList();
            var durations = vm.WebEpisodes
                .Select(e => e.Episode.DurationSeconds > 0
                    ? $"{e.Episode.DurationSeconds / 60:D2}:{e.Episode.DurationSeconds % 60:D2}"
                    : null)
                .ToList();
            var activeLabel = vm.ActiveWebEpisodeLabel;
            var activeIndex = 0;
            for (var i = 0; i < vm.WebEpisodes.Count; i++)
            {
                if (vm.WebEpisodes[i].Label == activeLabel)
                {
                    activeIndex = i;
                    break;
                }
            }

            IReadOnlyList<(string Label, Func<Task> Switch)>? qualities = null;
            string? activeQuality = null;
            if (vm.IsHongguoSource)
            {
                activeQuality = vm.WebQualityLabel;
                qualities = vm.WebQualityTiers
                    .Select(t => (t.Label, (Func<Task>)(() => vm.SwitchWebQualityAsync(t.Quality, player.CurrentPositionMs))))
                    .ToList();
            }

            player.AttachEpisodes(vm.WebDetailTitle, entries, activeIndex, qualities, activeQuality,
                durations, vm.WebDetailMeta, vm.WebDetailOverview);
        }

        vm.OpenPlayer?.Invoke(player);
    }
}
