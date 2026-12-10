using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using CView.Modules.Video.ViewModels;
using CView.Shell;
using CView.Shell.Ui;
using CView.Shell.ViewModels;
using CView.Shell.Views;

using Lang = CView.Modules.Video.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Modules.Video.Views;

/// <summary>
/// 网络影院海报卡(旧 NCCardView 内联迁移):跨源归并条目,挂载即拉海报,
/// 按卡片 VM 自己的重渲染(海报到位即时上墙),单击进详情。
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
        var root = new Div { Class = "nc-card", OnClick = _ => Card?.OpenDetail() };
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

    void SetWebSearch(string value)
    {
        if (_vm is { } vm)
        {
            vm.WebSearchText = value;
        }
    }

    /// <summary>网页源搜索回车:对当前源搜索。</summary>
    void SubmitWebSearch(string value)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        vm.WebSearchText = value;
        _ = vm.WebSearchCommand.ExecuteAsync(null);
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
    void OpenWebCard(WebItemViewModel card) => _ = _vm?.OpenWebItemCommand.ExecuteAsync(card);

    // —— 播放:VM 事件 → 模态播放窗 ——

    void OnPlayRequested(object? sender, (string Title, Uri Url, string ProgressKey) request) =>
        _ = OpenPlayerAsync(request.Title, request.Url, request.ProgressKey);

    void OnWebPlayRequested(object? sender, (string Title, Uri Url, IReadOnlyDictionary<string, string> Headers) request) =>
        _ = OpenWebPlayerAsync(request.Title, request.Url, request.Headers);

    /// <summary>CMS 分集播放:进度回写 + 自动连播(设置直读)。</summary>
    private async Task OpenPlayerAsync(string title, Uri source, string progressKey)
    {
        if (_vm is not { } vm || Root?.Host?.TopLevel is not { } owner)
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

        ShowPlayerWindow(owner, player);
    }

    /// <summary>网页源播放窗口:带请求头起播(进度暂不落库,网页源键与 CMS 不同构)。</summary>
    private async Task OpenWebPlayerAsync(string title, Uri source,
        IReadOnlyDictionary<string, string> headers)
    {
        if (Root?.Host?.TopLevel is not { } owner)
        {
            return;
        }

        var player = await PlayerViewModel.CreateAsync(title, source, forceVlc: true, headers: headers);
        ShowPlayerWindow(owner, player);
    }

    /// <summary>弹模态播放窗(壳层同规格);关窗释放播放视图。</summary>
    void ShowPlayerWindow(Window owner, PlayerViewModel player)
    {
        var view = new PlayerWindowView { Vm = player };
        var window = new Window(new WindowOptions
        {
            Title = player.Title,
            Size = new Size(1120, 700),
            Owner = owner.Host?.Window,
            IsModal = true,
            StartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        })
        {
            Content = view,
        };
        window.Closed += _ => view.Dispose();
        window.Show();
        view.OnHostAttached(window);
    }
}
