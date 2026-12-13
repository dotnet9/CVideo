using System.Collections.Specialized;
using System.ComponentModel;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell;
using CVideo.Shell.Ui;

using HomeLang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.Views;

/// <summary>CVideo 首页:hero 轮播(真实库条目,定时轮换)+ 快速入口 + 四类型分区行,数据全部来自已开媒体库。</summary>
public partial class HomeView
{
    private VideoAppViewModel? _vm;
    private IDisposable? _vmBind;
    private IDisposable? _cinemaBind;
    private IDisposable? _networkBind;
    private IDisposable? _tvBind;
    private System.Threading.Timer? _heroTimer;
    private int _heroIndex;
    private readonly State<AwAUI.Graphics.Bitmap?> _heroPoster = new((AwAUI.Graphics.Bitmap?)null);
    private string? _heroPosterPath;
    private CinemaCardViewModel? _heroBound;

    private const int HeroSize = 4;
    private static readonly TimeSpan HeroInterval = TimeSpan.FromSeconds(6);
    private static readonly string[] AnimeKeywords = ["动画", "动漫", "anime", "animation"];
    private static readonly string[] VarietyKeywords = ["综艺", "真人秀", "variety", "reality", "talk"];

    private bool _heroMuted;
    private string _hotCategory = "全部";
    private int _hotSeed;

    /// <summary>重磅热播 chips(本地库维度:全部/电影/剧集/动漫/综艺,短名)。</summary>
    public IReadOnlyList<string> HotCategories => new List<string>
    {
        Tr.R(HomeLang.Home.HotAll),
        Tr.R(HomeLang.Home.ChipMovies),
        Tr.R(HomeLang.Home.ChipSeries),
        Tr.R(HomeLang.Home.ChipAnime),
        Tr.R(HomeLang.Home.ChipVariety),
    };

    /// <summary>重磅热播卡:按 chip 过滤 + 换一换种子洗牌,取 8 张。</summary>
    public IReadOnlyList<CinemaCardViewModel> HotCards
    {
        get
        {
            var cards = FilterHot(_vm?.CinemaModule?.Cards ?? []);
            var seed = _hotSeed;
            return cards
                .Select(c => (c, Hash(c.Head.FilePath) + seed))
                .OrderBy(t => t.Item2)
                .Select(t => t.c)
                .Take(8)
                .ToList();
        }
    }

    /// <summary>为你推荐大卡:重磅热播之后的下一批(8..16),错开不重复。</summary>
    public IReadOnlyList<CinemaCardViewModel> RecommendCards
    {
        get
        {
            var cards = FilterHot(_vm?.CinemaModule?.Cards ?? []);
            var seed = _hotSeed;
            return cards
                .Select(c => (c, Hash(c.Head.FilePath) + seed))
                .OrderBy(t => t.Item2)
                .Select(t => t.c)
                .Skip(8)
                .Take(8)
                .ToList();
        }
    }

    /// <summary>横版卡副标:简介截断,缺省落年份/类型。</summary>
    public string WideSub(CinemaCardViewModel card) =>
        string.IsNullOrWhiteSpace(card.Overview)
            ? string.Join(" · ", new[] { card.Year?.ToString(), card.GenresText }.Where(p => !string.IsNullOrEmpty(p)))
            : card.Overview!.Length > 28 ? card.Overview[..28] : card.Overview;

    private static int Hash(string text)
    {
        unchecked
        {
            var hash = 17;
            foreach (var ch in text)
            {
                hash = hash * 31 + ch;
            }

            return hash & 0x7fffffff;
        }
    }

    private IEnumerable<CinemaCardViewModel> FilterHot(IEnumerable<CinemaCardViewModel> cards)
    {
        return _hotCategory switch
        {
            var c when c == Tr.R(HomeLang.Home.ChipMovies) => cards.Where(c2 => !c2.IsSeries),
            var c when c == Tr.R(HomeLang.Home.ChipSeries) => cards.Where(c2 => c2.IsSeries),
            var c when c == Tr.R(HomeLang.Home.ChipAnime) => cards.Where(c2 => MatchesGenre(c2, AnimeKeywords)),
            var c when c == Tr.R(HomeLang.Home.ChipVariety) => cards.Where(c2 => MatchesGenre(c2, VarietyKeywords)),
            _ => cards,
        };
    }

    /// <summary>切重磅热播 chip。</summary>
    public void SetHotCategory(string category)
    {
        _hotCategory = category;
        Invalidate();
    }

    /// <summary>换一换:换洗牌种子,同一批素材出不同顺序。</summary>
    public void ShuffleHot() => _hotSeed++;

    /// <summary>hero 静音钮:视觉态切换(全局音量在播放器控制条)。</summary>
    public void ToggleHeroMute() => _heroMuted = !_heroMuted;

    public VideoAppViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value)) return;
            DetachVm();
            _vm = value;
            _heroIndex = 0;
            if (IsMounted) BindVm();
            Invalidate();
        }
    }

    /// <summary>hero 轮播候选:库内刮削过的条目优先,最多 4 张;空库为空走欢迎卡。</summary>
    public IReadOnlyList<CinemaCardViewModel> HeroCards
    {
        get
        {
            var cards = _vm?.CinemaModule?.Cards;
            if (cards is null || cards.Count == 0)
            {
                return [];
            }

            var matched = cards.Where(c => c.Matched).ToList();
            var pool = matched.Count > 0 ? matched : cards.ToList();
            return pool.OrderByDescending(c => c.Rating ?? 0).Take(HeroSize).ToList();
        }
    }

    /// <summary>hero 元信息行:年份 · ★评分 · 类型(电影/剧集)。</summary>
    public string HeroMeta(CinemaCardViewModel card) =>
        string.Join(" · ", new[]
            {
                card.Year?.ToString(),
                card.Rating is > 0 ? $"★{card.Rating:0.0}" : null,
                Tr.R(card.IsSeries ? HomeLang.Home.KindSeries : HomeLang.Home.KindMovie),
            }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>hero 艺术面板海报源(懒加载;未加载为 null,露渐变底)。</summary>
    public AwAUI.UI.ImageSource? HeroPosterSource =>
        _heroPoster.Value is { } bitmap ? AwAUI.UI.ImageSource.FromBitmap(bitmap) : null;

    /// <summary>hero 海报懒加载:活动卡换了(轮换/跳点/数据变)才重拉,宿主内存缓存去重。</summary>
    private void RefreshHeroPoster()
    {
        var cards = HeroCards;
        if (cards.Count == 0)
        {
            return;
        }

        var active = cards[Math.Clamp(_heroIndex, 0, cards.Count - 1)];
        if (!ReferenceEquals(_heroBound, active))
        {
            _heroBound = active;
            _heroPosterPath = null;
            _heroPoster.Value = null;
        }

        var path = active.PosterPath;
        if (path is null || path == _heroPosterPath)
        {
            return;
        }

        _heroPosterPath = path;
        _heroPoster.Value = null;
        _vm?.CinemaModule?.LoadImageAsync(path, bitmap => _heroPoster.Value = bitmap);
    }

    /// <summary>四类型分区行:电影/剧集按片长类型,动漫/综艺按类型标签关键词;空行不进列表。</summary>
    public IEnumerable<(string Title, string Sub, IReadOnlyList<CinemaCardViewModel> Cards)> SectionRows(
        CinemaViewModel cinema)
    {
        var movies = cinema.Cards.Where(c => !c.IsSeries).ToList();
        if (movies.Count > 0)
        {
            yield return (Tr.R(HomeLang.Home.RowMovies), Tr.R(HomeLang.Home.RowMoviesSub), movies);
        }

        var series = cinema.Cards.Where(c => c.IsSeries).ToList();
        if (series.Count > 0)
        {
            yield return (Tr.R(HomeLang.Home.RowSeries), Tr.R(HomeLang.Home.RowSeriesSub), series);
        }

        var anime = cinema.Cards.Where(c => MatchesGenre(c, AnimeKeywords)).ToList();
        if (anime.Count > 0)
        {
            yield return (Tr.R(HomeLang.Home.RowAnime), Tr.R(HomeLang.Home.RowAnimeSub), anime);
        }

        var variety = cinema.Cards.Where(c => MatchesGenre(c, VarietyKeywords)).ToList();
        if (variety.Count > 0)
        {
            yield return (Tr.R(HomeLang.Home.RowVariety), Tr.R(HomeLang.Home.RowVarietySub), variety);
        }
    }

    private static bool MatchesGenre(CinemaCardViewModel card, string[] keywords) =>
        card.GenresText is { } genres &&
        keywords.Any(k => genres.Contains(k, StringComparison.OrdinalIgnoreCase));

    private Task OpenCinema() => _vm?.NavigateToAsync("cinema") ?? Task.CompletedTask;
    private Task OpenNetworkCinema() => _vm?.NavigateToAsync("netcinema") ?? Task.CompletedTask;
    private Task OpenTv() => _vm?.NavigateToAsync("tv") ?? Task.CompletedTask;
    private Task OpenSources() => _vm?.NavigateToAsync("sources") ?? Task.CompletedTask;
    private Task OpenHistory() => _vm?.NavigateToAsync("history") ?? Task.CompletedTask;

    /// <summary>hero 立即播放:选中条目后走影院模块的播放命令(带续看,详情页同款)。</summary>
    private void PlayHero(CinemaCardViewModel card)
    {
        if (_vm?.CinemaModule is { } cinema)
        {
            cinema.Selected = card;
            cinema.PlayCommand.Execute(null);
        }
    }

    /// <summary>继续观看横卡点击:同 hero 起播(带续看)。</summary>
    private void PlayContinue(CinemaCardViewModel card) => PlayHero(card);

    /// <summary>hero 查看详情:选中条目进影院详情侧栏。</summary>
    private void OpenHeroDetail(CinemaCardViewModel card)
    {
        if (_vm?.CinemaModule is { } cinema)
        {
            cinema.Selected = card;
            _ = _vm.NavigateToAsync("cinema");
        }
    }

    /// <summary>分区行「浏览全部」:电影/剧集 → 影院预置筛选(顶部频道同一承接),动漫/综艺按类型关键词。</summary>
    private Task OpenChannelRow(string title) => _vm?.NavigateToChannelAsync(
        title == Tr.R(HomeLang.Home.RowMovies) ? "movie"
        : title == Tr.R(HomeLang.Home.RowSeries) ? "series"
        : title == Tr.R(HomeLang.Home.RowAnime) ? "anime"
        : title == Tr.R(HomeLang.Home.RowVariety) ? "variety"
        : "cinema") ?? Task.CompletedTask;

    private void JumpHero(int index)
    {
        _heroIndex = index;
        RefreshHeroPoster();
        Invalidate();
    }

    protected override void OnMount()
    {
        BindVm();
        // hero 轮换:定时器只发信号,重绘经 AwUi.Post 回 UI 线程;空库时轮播无意义,停着即可。
        _heroTimer?.Dispose();
        _heroTimer = new System.Threading.Timer(
            _ => AwUi.Post(AdvanceHero), null, HeroInterval, HeroInterval);
        base.OnMount();
    }

    private void AdvanceHero()
    {
        var count = HeroCards.Count;
        if (count == 0)
        {
            return;
        }

        _heroIndex = (_heroIndex + 1) % count;
        RefreshHeroPoster();
        Invalidate();
    }

    protected override void OnUnmount()
    {
        _heroTimer?.Dispose();
        _heroTimer = null;
        DetachVm();
        base.OnUnmount();
    }

    private void DetachVm()
    {
        DetachModules();
        if (_vm is not null) _vm.PropertyChanged -= OnShellPropertyChanged;
        _vmBind?.Dispose();
        _vmBind = null;
    }

    private void BindVm()
    {
        if (_vm is null) return;
        _vmBind = VmBinder.Attach(_vm, OnShellChanged);
        _vm.PropertyChanged += OnShellPropertyChanged;
        BindModules();
    }

    private void OnShellChanged()
    {
        RefreshHeroPoster();
        Invalidate();
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VideoAppViewModel.CinemaModule)
            or nameof(VideoAppViewModel.NetworkCinemaModule)
            or nameof(VideoAppViewModel.TvModule))
        {
            AwUi.Post(BindModules);
        }
        AwUi.Post(Invalidate);
    }

    private void BindModules()
    {
        DetachModules();
        if (_vm?.CinemaModule is { } cinema)
        {
            _cinemaBind = VmBinder.Attach(cinema, Invalidate);
            cinema.Cards.CollectionChanged += OnCollectionChanged;
            cinema.VisibleCards.CollectionChanged += OnCollectionChanged;
            cinema.ContinueWatching.CollectionChanged += OnCollectionChanged;
        }

        if (_vm?.NetworkCinemaModule is { } network)
        {
            _networkBind = VmBinder.Attach(network, Invalidate);
            network.Cards.CollectionChanged += OnCollectionChanged;
            network.VisibleCards.CollectionChanged += OnCollectionChanged;
        }

        if (_vm?.TvModule is { } tv)
        {
            _tvBind = VmBinder.Attach(tv, Invalidate);
            tv.Playlists.CollectionChanged += OnCollectionChanged;
        }

        Invalidate();
    }

    private void DetachModules()
    {
        if (_vm?.CinemaModule is { } cinema)
        {
            cinema.Cards.CollectionChanged -= OnCollectionChanged;
            cinema.VisibleCards.CollectionChanged -= OnCollectionChanged;
            cinema.ContinueWatching.CollectionChanged -= OnCollectionChanged;
        }

        if (_vm?.NetworkCinemaModule is { } network)
        {
            network.Cards.CollectionChanged -= OnCollectionChanged;
            network.VisibleCards.CollectionChanged -= OnCollectionChanged;
        }

        if (_vm?.TvModule is { } tv)
        {
            tv.Playlists.CollectionChanged -= OnCollectionChanged;
        }

        _cinemaBind?.Dispose();
        _networkBind?.Dispose();
        _tvBind?.Dispose();
        _cinemaBind = null;
        _networkBind = null;
        _tvBind = null;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshHeroPoster();
        Invalidate();
    }
}
