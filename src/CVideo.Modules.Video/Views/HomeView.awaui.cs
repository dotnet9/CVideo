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

/// <summary>
/// 首页(在线优先):hero 轮播 + 重磅热播 + 为你推荐,数据全部来自网络影院聚合墙(多源在线内容);
/// 本地播放只保留「拖入视频文件即播」。
/// </summary>
public partial class HomeView
{
    private VideoAppViewModel? _vm;
    private IDisposable? _vmBind;
    private IDisposable? _networkBind;
    private System.Threading.Timer? _heroTimer;
    private int _heroIndex;

    private bool _heroMuted;
    private string _hotCategory = "all";

    private const int HeroSize = 6;
    private static readonly TimeSpan HeroInterval = TimeSpan.FromSeconds(6);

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

    /// <summary>重磅热播 chips(在线聚合维度:全部/电影/剧集)。</summary>
    public IReadOnlyList<string> HotCategories { get; } = ["all", "movies", "series"];

    private sealed class ChipLabels
    {
        public string All = string.Empty;
        public string Movies = string.Empty;
        public string Series = string.Empty;
    }

    private ChipLabels Labels() => new()
    {
        All = Tr.R(HomeLang.Home.HotAll),
        Movies = Tr.R(HomeLang.Home.ChipMovies),
        Series = Tr.R(HomeLang.Home.ChipSeries),
    };

    /// <summary>chip 文案(全部/电影/剧集)。</summary>
    public string ChipLabel(string key) => key switch
    {
        "movies" => Labels().Movies,
        "series" => Labels().Series,
        _ => Labels().All,
    };

    /// <summary>聚合墙卡池:按 chip 过滤 + 换一换种子洗牌。</summary>
    private IEnumerable<NCItemViewModel> CardPool()
    {
        var cards = _vm?.NetworkCinemaModule?.VisibleCards ?? [];
        return _hotCategory switch
        {
            "movies" => cards.Where(c => !c.IsSeries),
            "series" => cards.Where(c => c.IsSeries),
            _ => cards,
        };
    }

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

    private IEnumerable<NCItemViewModel> OrderedCards()
    {
        var seed = _hotSeed;
        return CardPool()
            .Select(c => (c, Hash(c.Slug) + seed))
            .OrderBy(t => t.Item2)
            .Select(t => t.c);
    }

    private int _hotSeed;

    /// <summary>重磅热播卡:洗牌后取 8。</summary>
    public IReadOnlyList<NCItemViewModel> HotCards => OrderedCards().Take(8).ToList();

    /// <summary>为你推荐大卡:洗牌序的下一批(8..16),错开不重复。</summary>
    public IReadOnlyList<NCItemViewModel> RecommendCards => OrderedCards().Skip(8).Take(8).ToList();

    /// <summary>hero 轮播候选:聚合墙打头 6 张。</summary>
    public IReadOnlyList<NCItemViewModel> HeroCards => OrderedCards().Take(HeroSize).ToList();

    /// <summary>chip 文案下的标签文本(markup 用)。</summary>
    public string ChipText(string key) => ChipLabel(key);

    /// <summary>hero 元信息行:年份 · ★评分 · 类型。</summary>
    public string HeroMeta(NCItemViewModel card) =>
        string.Join(" · ", new[]
            {
                card.Year?.ToString(),
                card.RatingText,
                card.Category,
            }.Where(part => !string.IsNullOrEmpty(part)));

    /// <summary>横版卡副标:简介截断,缺省落来源行。</summary>
    public string WideSub(NCItemViewModel card) =>
        string.IsNullOrWhiteSpace(card.Overview)
            ? card.SourceLine
            : card.Overview!.Length > 28 ? card.Overview[..28] : card.Overview;

    /// <summary>切重磅热播 chip。</summary>
    public void SetHotCategory(string key)
    {
        _hotCategory = key;
        _heroIndex = 0;
        Invalidate();
    }

    /// <summary>换一换:换洗牌种子,同一批素材出不同顺序。</summary>
    public void ShuffleHot() => _hotSeed++;

    /// <summary>hero 静音钮:视觉态切换(全局音量在播放器控制条)。</summary>
    public void ToggleHeroMute() => _heroMuted = !_heroMuted;

    /// <summary>点在线卡:切到网络影院并打开详情(多源选片→播放)。</summary>
    private void OpenItem(NCItemViewModel card)
    {
        if (_vm is null)
        {
            return;
        }

        _ = _vm.NavigateToAsync("netcinema");
        card.OpenDetail();
    }

    private Task OpenNetworkCinema() => _vm?.NavigateToAsync("netcinema") ?? Task.CompletedTask;

    private void JumpHero(int index)
    {
        _heroIndex = index;
        Invalidate();
    }

    protected override void OnMount()
    {
        BindVm();
        // hero 轮换:定时器只发信号,重绘经 AwUi.Post 回 UI 线程;空池时轮播无意义,停着即可。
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
        if (_vm?.NetworkCinemaModule is { } network)
        {
            _networkBind = VmBinder.Attach(network, Invalidate);
            network.Cards.CollectionChanged += OnCollectionChanged;
            network.VisibleCards.CollectionChanged += OnCollectionChanged;
        }

        Invalidate();
    }

    private void DetachModules()
    {
        if (_vm?.NetworkCinemaModule is { } network)
        {
            network.Cards.CollectionChanged -= OnCollectionChanged;
            network.VisibleCards.CollectionChanged -= OnCollectionChanged;
        }

        _networkBind?.Dispose();
        _networkBind = null;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Invalidate();
    }
}
