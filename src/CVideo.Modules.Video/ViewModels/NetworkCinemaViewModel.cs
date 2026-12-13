using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using AwAUI.Graphics;
using AwAUI.Imaging;
using CVideo.Content.Cinema;
using CVideo.Content.WebCatalog;
using CVideo.Infrastructure.Library;
using CVideo.Infrastructure.NetworkCinema;
using CVideo.Infrastructure.Playback;
using CVideo.Infrastructure.Platform;
using CVideo.Infrastructure.Resources;
using CVideo.Playback.Engine;
using CVideo.Shell.ViewModels;
using CVideo.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>网络影院海报墙上的一张卡:跨源归并条目,海报懒加载。</summary>
public sealed partial class NCItemViewModel(NCItem item, NetworkCinemaViewModel host) : ObservableObject
{
    public NCItem Item { get; private set; } = item;

    public string Slug => Item.Slug;
    public string Title => Item.Title;
    public int? Year => Item.Year;
    public string Category => Item.Category;
    public bool IsSeries => Item.IsSeries;
    public string? Overview => Item.Overview;
    public string? Genres => Item.Genres;
    public double? Rating => Item.Rating;

    /// <summary>来源数角标(≥2 才显「N 源」)。</summary>
    public int SourceCount => Item.Sources.Count;

    public string SourceLine =>
        $"{Item.SourceNames}{(Item.MaxEpisodes > 1 ? Tr.F(Lang.Vm.NcSourceEpisodesSuffixFormat, Item.MaxEpisodes) : string.Empty)}";

    public string RatingText => Item.Rating is null or 0 ? string.Empty : $"★{Item.Rating:0.0}";

    public bool HasRating => RatingText.Length > 0;

    /// <summary>右上角标:多源显「N 源」,否则多集显「N 集」。</summary>
    public string BadgeText => SourceCount > 1
        ? Tr.F(Lang.Vm.NcSourceBadgeFormat, SourceCount)
        : Item.MaxEpisodes > 1 ? Tr.F(Lang.Vm.NcEpisodesBadgeFormat, Item.MaxEpisodes) : string.Empty;

    public bool HasBadge => BadgeText.Length > 0;

    public string MetaLine => string.Join(" · ",
        new[] { Item.Year?.ToString(), Item.Category, Item.Area }
            .Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>更新日历的一行时间(MM-dd HH:mm)。</summary>
    public string UpdatedLine => DateTimeOffset.FromUnixTimeMilliseconds(Item.UpdatedAtMs)
        .ToLocalTime().ToString("MM-dd HH:mm");

    public string DayKey => DateTimeOffset.FromUnixTimeMilliseconds(Item.UpdatedAtMs)
        .ToLocalTime().ToString("yyyy-MM-dd");

    [ObservableProperty]
    public partial Bitmap? Poster { get; private set; }

    [ObservableProperty]
    public partial bool IsFollowed { get; set; }

    /// <summary>卡片挂上视觉树后请求海报(4 并发 gate 在 host)。</summary>
    public void RequestPoster() => host.LoadPosterAsync(this);

    /// <summary>单击进详情。</summary>
    public void OpenDetail() => _ = host.OpenDetailAsync(this);

    /// <summary>卡片直接播放:墙面不切详情,直接进独立播放窗(腾讯式跳转)。</summary>
    public void PlayDirect() => _ = host.PlayCardDirectAsync(this);

    internal void SetItem(NCItem item)
    {
        Item = item;
        Poster = null;
        OnPropertyChanged(nameof(SourceCount));
        OnPropertyChanged(nameof(SourceLine));
        OnPropertyChanged(nameof(RatingText));
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(UpdatedLine));
    }

    internal void SetPoster(Bitmap? bitmap) => Poster = bitmap;

    /// <summary>语言切换:通知本地化计算属性刷新。</summary>
    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(SourceLine));
        OnPropertyChanged(nameof(BadgeText));
    }
}

/// <summary>
/// 网络影院:把资源模块里启用的 CMS 影视源聚合成电影/电视剧海报墙——
/// 同名条目跨源归并(「N 源」),详情页选源选线,TMDB 补全,关注与更新日历。
/// 源管理仍在「网络资源」模块,这里只聚合与播放。
/// </summary>
public partial class NetworkCinemaViewModel : ObservableObject
{
    public const string CategoryAll = "all";
    public const string CategoryMovies = "movies";
    public const string CategorySeries = "series";
    public const string CategoryFollows = "follows";
    public const string CategoryContinue = "continue";

    private const string WebChipKeyHome = "__home__";
    private const string WebChipKeySearch = "__search__";

    private readonly NetworkCinemaDatabase _db;
    private readonly ResourceDatabase _sources;
    private readonly SettingsStore _settings;

    /// <summary>设置存储(产品分文件;连播等播放偏好直读)。</summary>
    public SettingsStore Settings => _settings;
    private readonly PlaybackProgressStore _playback;
    private readonly SemaphoreSlim _posterGate = new(4, 4);
    private readonly ConcurrentDictionary<string, Bitmap?> _posterCache = new();

    public NetworkCinemaViewModel(NetworkCinemaDatabase database, ResourceDatabase sources,
        SettingsStore settings, PlaybackProgressStore playback)
    {
        _db = database;
        _sources = sources;
        _settings = settings;
        _playback = playback;
        _db.Initialize();
    }

    public Func<VideoPlayerSession> PlayerFactory { get; set; } = () => throw new InvalidOperationException(Tr.R(Lang.Vm.NcPlayerFactoryMissing));

    /// <summary>分集请求播放(标题 + 直链 + 进度键);由视图转成播放会话。</summary>
    public event EventHandler<(string Title, Uri Url, string ProgressKey)>? PlayRequested;

    public ObservableCollection<NCItemViewModel> Cards { get; } = new();
    public ObservableCollection<NCItemViewModel> VisibleCards { get; } = new();
    public ObservableCollection<CinemaChipViewModel> CategoryChips { get; } = new();
    public ObservableCollection<CalendarDayGroup> CalendarDays { get; } = new();

    [ObservableProperty]
    public partial NCItemViewModel? Selected { get; set; }

    [ObservableProperty]
    public partial string StatusLine { get; set; } = Tr.R(Lang.Vm.NcInitStatus);

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Category { get; set; } = CategoryAll;

    [ObservableProperty]
    public partial bool IsCalendarMode { get; set; }

    public bool HasCards => Cards.Count > 0;

    /// <summary>CMS 聚合面板可见:非日历且非网页源模式。</summary>
    public bool IsCmsMode => !IsCalendarMode && !IsWebMode;
    public bool HasCalendar => CalendarDays.Count > 0;

    /// <summary>详情:选源芯片 + 当前源分集 + 关注。</summary>
    public ObservableCollection<CinemaChipViewModel> SourceChips { get; } = new();
    public ObservableCollection<NCEpisodeItem> Episodes { get; } = new();

    [ObservableProperty]
    public partial NCSource? SelectedSource { get; set; }

    [ObservableProperty]
    public partial string DetailMeta { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FollowLabel { get; set; } = Tr.R(Lang.Vm.NcFollowOff);

    [ObservableProperty]
    public partial bool IsLoadingDetail { get; set; }

    public NetworkCinemaDatabase Db => _db;

    public NetworkCinemaViewModel BuildCategories()
    {
        CategoryChips.Clear();
        foreach (var (key, name) in new[]
        {
            (CategoryAll, Tr.R(Lang.Vm.NcCategoryAll)),
            (CategoryMovies, Tr.R(Lang.Vm.NcCategoryMovies)),
            (CategorySeries, Tr.R(Lang.Vm.NcCategorySeries)),
            (CategoryFollows, Tr.R(Lang.Vm.NcCategoryFollows)),
            (CategoryContinue, Tr.R(Lang.Vm.NcCategoryContinue)),
        })
        {
            CategoryChips.Add(new CinemaChipViewModel(name, key == Category,
                chip => SetCategory(chip.Value), key));
        }

        return this;
    }

    /// <summary>
    /// 标题栏频道预置(在线优先):电影/剧集落 CMS 聚合分类,动漫/综艺没有对应聚合分类回全部。
    /// 网页源模式开着则不动(网页源有自己的分类体系)。
    /// </summary>
    public void ApplyChannelPreset(string channel)
    {
        if (IsWebMode)
        {
            return;
        }

        var category = channel switch
        {
            "movie" => CategoryMovies,
            "series" => CategorySeries,
            _ => CategoryAll,
        };
        SetCategory(category);
    }

    public void SetCategory(string category)
    {
        Category = category;
        foreach (var chip in CategoryChips)
        {
            chip.SetSelected(chip.Value == Category);
        }

        if (category == CategoryContinue)
        {
            RebuildContinueWatching();
        }

        RebuildVisible();
    }

    private void RefreshFollowLabel() =>
        FollowLabel = Tr.R(Selected?.IsFollowed == true ? Lang.Vm.NcFollowOn : Lang.Vm.NcFollowOff);

    /// <summary>语言切换:重建分类/选源/网页源芯片与关注标签,逐卡刷新本地化属性并重建可见墙。</summary>
    public void RefreshLocalized()
    {
        BuildCategories();
        RefreshFollowLabel();
        if (Selected is { } selected)
        {
            RebuildSourceChips(selected.Item, SelectedSource?.SourceId);
        }

        RefreshWebCategoryChipsLocalized();
        // VisibleCards 复用 Cards 实例,逐卡通知本地化属性重译;日历卡同步刷新。
        foreach (var card in Cards)
        {
            card.RefreshLocalizedTexts();
        }

        foreach (var day in CalendarDays)
        {
            foreach (var card in day.Items)
            {
                card.RefreshLocalizedTexts();
            }
        }

        RebuildVisible();
    }

    /// <summary>刷新聚合:逐源拉分类 → 找电影/电视剧类目 → 拉前几页摘要入库归并。</summary>
    [RelayCommand]
    public async Task RefreshAggregatesAsync()
    {
        var sources = _sources.GetSources();
        if (sources.Count == 0)
        {
            StatusLine = Tr.R(Lang.Vm.NcNoSourcesHint);
            return;
        }

        IsBusy = true;
        var nowMs = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var totalInserted = 0;
        var totalMerged = 0;
        try
        {
                foreach (var source in sources)
                {
                    var provider = new MacCMSCatalogProvider();
                    var web = CmsCatalogSource.Of(source);
                    try
                    {
                        var categories = await provider.CategoriesAsync(web);
                        // 电影/电视剧类目按名字启发:含「电视/剧/连续」算剧集;
                        // 站点没分类时全部归「电影」。
                        var series = categories.Where(c => SeriesCategory(c.Name)).ToList();
                        var movies = categories.Where(c => !SeriesCategory(c.Name) && MovieCategory(c.Name)).ToList();
                        if (movies.Count == 0 && series.Count == 0)
                        {
                            movies.Add(new WCCategory("0", "全部"));
                        }

                        foreach (var category in movies)
                        {
                            var pulled = await PullCategoryAsync(provider, web, source, "电影",
                                category.Id == "0" ? null : category, nowMs);
                            totalInserted += pulled.Item1;
                            totalMerged += pulled.Item2;
                        }

                        foreach (var category in series)
                        {
                            var pulled = await PullCategoryAsync(provider, web, source, "电视剧", category, nowMs);
                            totalInserted += pulled.Item1;
                            totalMerged += pulled.Item2;
                        }
                    }
                    catch (Exception ex)
                    {
                        StatusLine = Tr.F(Lang.Vm.NcSourceFailedFormat, source.Name, ex.Message);
                    }
                }

                Reload();
                StatusLine = Tr.F(Lang.Vm.NcAggregateDoneFormat, totalInserted, totalMerged, Cards.Count);
            }
            finally
            {
                IsBusy = false;
            }
    }

    /// <summary>单源单分类拉前 2 页摘要;返回(新增, 归并)。cat 为 null = 全站首页。</summary>
    private async Task<(int Inserted, int Merged)> PullCategoryAsync(MacCMSCatalogProvider provider,
        WCSource web, CVideo.Infrastructure.Resources.ResourceSource source, string category,
        WCCategory? cat, long nowMs)
    {
        var inserted = 0;
        var merged = 0;
        foreach (var page in new[] { 1, 2 })
        {
            try
            {
                var result = await provider.ListAsync(web, cat, page);
                // 库里 vod id 按整数存(CMS 接口的 id 都是数字);个别站点给非数字 id 的条目跳过。
                var summaries = result.Items
                    .Where(item => int.TryParse(item.Id, out _))
                    .Select(item => (int.Parse(item.Id), item.Title, item.CoverUrl, item.Remark,
                        ParseYear(item.Year)))
                    .ToList();
                var (i, m) = _db.UpsertSummaries(source.Id, source.Name, category, summaries, nowMs);
                inserted += i;
                merged += m;
                if (result.Items.Count == 0)
                {
                    break;
                }
            }
            catch (Exception)
            {
                break;
            }
        }

        return (inserted, merged);
    }

    private static int? ParseYear(string? year) =>
        int.TryParse(year?[^4..], out var value) && value is >= 1900 and <= 2100 ? value : null;

    private static bool SeriesCategory(string name) =>
        name.Contains("电视") || name.Contains("剧") || name.Contains("连续");

    private static bool MovieCategory(string name) =>
        name.Contains("电影") || name.Contains("影片") || name.Contains("影院") || name.Length == 0;

    /// <summary>全库重建卡片(聚合/详情写回后调用)。</summary>
    public void Reload()
    {
        var follows = _db.GetFollows().Select(f => f.TitleNorm).ToHashSet();
        Cards.Clear();
        foreach (var item in _db.GetAll())
        {
            Cards.Add(new NCItemViewModel(item, this) { IsFollowed = follows.Contains(item.TitleNorm) });
        }

        OnPropertyChanged(nameof(HasCards));
        RebuildVisible();
    }

    private void RebuildVisible()
    {
        IEnumerable<NCItemViewModel> cards = Cards;
        if (Category == CategoryMovies)
        {
            cards = cards.Where(c => !c.IsSeries);
        }
        else if (Category == CategorySeries)
        {
            cards = cards.Where(c => c.IsSeries);
        }
        else if (Category == CategoryFollows)
        {
            cards = cards.Where(c => c.IsFollowed);
        }
        else if (Category == CategoryContinue)
        {
            cards = cards.Where(HasContinueProgress);
        }

        if (SearchText.Trim().Length > 0)
        {
            var q = SearchText.Trim().ToLowerInvariant();
            cards = cards.Where(c => c.Title.ToLowerInvariant().Contains(q)
                || (c.Item.Actors ?? string.Empty).ToLowerInvariant().Contains(q));
        }

        VisibleCards.Clear();
        foreach (var card in cards)
        {
            VisibleCards.Add(card);
        }

        StatusLine = Tr.F(Lang.Vm.NcVisibleCountFormat, VisibleCards.Count, Cards.Count);
    }

    /// <summary>继续观看口径:该条目任一分集有可续播进度。</summary>
    private bool HasContinueProgress(NCItemViewModel card)
    {
        foreach (var group in LoadPlayGroups(card.Item))
        {
            for (var i = 0; i < group.Episodes.Count; i++)
            {
                var pos = _playback.GetResumable(ProgressKey(card.Item.Slug, group.GroupIndex, i));
                if (pos is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    [RelayCommand]
    private async Task ApplyFiltersAsync()
    {
        await Task.CompletedTask;
        RebuildVisible();
    }

    // —— 详情:选源 → 拉详情(缓存优先,失败换源) → 分集 + 播放 ——

    /// <summary>打开详情侧栏(点卡片)。</summary>
    public async Task OpenDetailAsync(NCItemViewModel card)
    {
        Selected = card;
        _currentSlug = card.Slug;
        DetailMeta = BuildMetaLine(card.Item);
        RefreshFollowLabel();
        RebuildSourceChips(card.Item);
        Episodes.Clear();
        IsLoadingDetail = true;
        try
        {
            // 已有播放缓存且覆盖首选源 → 直接用;否则拉详情补全。
            var cached = LoadPlayGroups(card.Item);
            if (SelectedSource is { } source && cached.FirstOrDefault(g => g.SourceId == source.SourceId) is { } group)
            {
                FillEpisodes(group);
            }
            else
            {
                await LoadDetailAsync(card.Item);
            }
        }
        finally
        {
            IsLoadingDetail = false;
        }
    }

    /// <summary>
    /// 卡片直接播放(腾讯式跳转):拉默认源分集 → 自动起播第 1 集(独立播放窗,右栏带全量选集+线路);
    /// 墙面不切详情(Selected 复位),浏览现场保持原样。
    /// </summary>
    public async Task PlayCardDirectAsync(NCItemViewModel card)
    {
        await OpenDetailAsync(card);
        var first = Episodes.FirstOrDefault();
        if (first is null)
        {
            StatusLine = Tr.R(Lang.Vm.NcEpisodeNoUrl);
            return;
        }

        // 播放窗右栏快照:全量分集 + 线路(多源选片),OpenPlayerAsync 建窗后挂上。
        PendingCmsEpisodes = Episodes.ToList();
        PendingCmsLines = SourceChips
            .Select(c => (Label: c.Name, SourceId: c.Value as string ?? string.Empty))
            .Where(t => t.SourceId.Length > 0)
            .ToList();
        PendingCmsActiveLine = SelectedSource?.SourceId ?? string.Empty;
        PendingCmsTitle = Selected?.Title ?? card.Title;

        PlayEpisode(first);
        Selected = null; // 墙面复位:详情数据已随播放窗走
    }

    /// <summary>CMS 直接播放的右栏快照(分集+线路),OpenPlayerAsync 取用后清空。</summary>
    public IReadOnlyList<NCEpisodeItem> PendingCmsEpisodes { get; private set; } = [];
    public IReadOnlyList<(string Label, string SourceId)> PendingCmsLines { get; private set; } = [];
    public string PendingCmsActiveLine { get; private set; } = string.Empty;
    public string PendingCmsTitle { get; private set; } = string.Empty;

    /// <summary>消费并清空右栏快照(一次性)。</summary>
    public (IReadOnlyList<NCEpisodeItem> Episodes, IReadOnlyList<(string Label, string SourceId)> Lines, string ActiveLine, string Title) TakePendingCms()
    {
        var snapshot = (PendingCmsEpisodes, PendingCmsLines, PendingCmsActiveLine, PendingCmsTitle);
        PendingCmsEpisodes = [];
        PendingCmsLines = [];
        PendingCmsActiveLine = string.Empty;
        PendingCmsTitle = string.Empty;
        return snapshot;
    }

    /// <summary>切播放线路(多源片):换源拉分集 → 起播第 1 集(进度键随源,续看不串)。</summary>
    public async Task SwitchCmsLineAsync(string sourceId)
    {
        if (Selected is null || string.IsNullOrEmpty(sourceId))
        {
            return;
        }

        SelectedSource = Selected.Item.Sources.FirstOrDefault(s => s.SourceId == sourceId);
        await OpenDetailAsync(Selected);
        var first = Episodes.FirstOrDefault();
        if (first is null)
        {
            return;
        }

        PendingCmsEpisodes = Episodes.ToList();
        PendingCmsLines = SourceChips
            .Select(c => (Label: c.Name, SourceId: c.Value as string ?? string.Empty))
            .Where(t => t.SourceId.Length > 0)
            .ToList();
        PendingCmsActiveLine = sourceId;
        PendingCmsTitle = Selected.Title;

        PlayEpisode(first);
        Selected = null;
    }

    /// <summary>选源芯片切换:命中缓存直接展示,否则拉该源详情。</summary>
    public async Task SelectSourceAsync(CinemaChipViewModel chip)
    {
        if (Selected is null || chip.Value is not string sourceId)
        {
            return;
        }

        foreach (var c in SourceChips)
        {
            c.IsSelected = c.Value as string == sourceId;
        }

        SelectedSource = Selected.Item.Sources.FirstOrDefault(s => s.SourceId == sourceId);
        var cached = LoadPlayGroups(Selected.Item)
            .FirstOrDefault(g => g.SourceId == sourceId);
        if (cached is not null)
        {
            FillEpisodes(cached);
            return;
        }

        IsLoadingDetail = true;
        try
        {
            await LoadDetailAsync(Selected.Item, sourceId);
        }
        finally
        {
            IsLoadingDetail = false;
        }
    }

    /// <summary>拉一个源的详情(播放地址+简介)写库并展示。</summary>
    private async Task LoadDetailAsync(NCItem item, string? preferSourceId = null)
    {
        var sources = preferSourceId is null
            ? item.Sources
            : item.Sources.Where(s => s.SourceId == preferSourceId).Concat(
                item.Sources.Where(s => s.SourceId != preferSourceId));
        foreach (var source in sources)
        {
            var api = _sources.GetSources().FirstOrDefault(s => s.Id == source.SourceId);
            if (api is null)
            {
                continue;
            }

            try
            {
                var provider = new MacCMSCatalogProvider();
                var detail = await provider.DetailAsync(CmsCatalogSource.Of(api), source.VodId.ToString());
                var groups = detail.AllLines.Select((line, gi) => new NCPlayGroup(
                    source.SourceId, source.SourceName, gi, line.Name,
                    line.Episodes.Select((e, ei) => new NCEpisode(e.Title, e.PageUrl, gi, ei)).ToList())).ToList();

                // 播放缓存按源合并存库。
                var cache = LoadPlayCache(item) ?? [];
                cache[source.SourceId] = groups;
                _db.UpsertDetail(item.Slug, detail.Meta?.Overview,
                    detail.Meta is { Rating: > 0 } meta ? meta.Rating : null,
                    detail.Meta?.CategoryName, detail.Meta?.Actors, detail.Meta?.Director, detail.Meta?.Area,
                    JsonSerializer.Serialize(cache, JsonOpts), DateTimeOffset.Now.ToUnixTimeMilliseconds());

                if (Selected?.Slug == item.Slug)
                {
                    var fresh = _db.GetItem(item.Slug);
                    if (fresh is not null && Selected is { } card)
                    {
                        card.SetItem(fresh);
                        DetailMeta = BuildMetaLine(fresh);
                    }
                }

                if (SelectedSource is null || SelectedSource.SourceId == source.SourceId)
                {
                    SelectedSource ??= item.Sources[0];
                    FillEpisodes(groups.FirstOrDefault(g => g.SourceId == (SelectedSource?.SourceId ?? "")) ?? groups[0]);
                }

                return;
            }
            catch (Exception)
            {
                // 换下一个源。
            }
        }

        StatusLine = Tr.R(Lang.Vm.NcAllSourcesFailed);
    }

    /// <summary>当前详情条目的 slug(分集进度键用)。</summary>
    private string _currentSlug = string.Empty;

    private void FillEpisodes(NCPlayGroup group)
    {
        Episodes.Clear();
        foreach (var episode in group.Episodes)
        {
            var progress = _playback.GetResumable(ProgressKey(_currentSlug, group.GroupIndex, episode.Index));
            Episodes.Add(new NCEpisodeItem(
                episode,
                progress is not null ? $"{(int)Math.Round(progress.PositionMs * 100.0 / Math.Max(1, progress.DurationMs))}%" : string.Empty));
        }
    }

    private void RebuildSourceChips(NCItem item, string? selectedSourceId = null)
    {
        SourceChips.Clear();
        var activeId = selectedSourceId is not null && item.Sources.Any(s => s.SourceId == selectedSourceId)
            ? selectedSourceId
            : item.Sources.FirstOrDefault()?.SourceId;
        foreach (var source in item.Sources)
        {
            var captured = source;
            SourceChips.Add(new CinemaChipViewModel(
                Tr.F(Lang.Vm.NcSourceChipFormat, source.SourceName, source.EpisodeCount),
                source.SourceId == activeId,
                chip => _ = SelectSourceAsync(chip), captured.SourceId));
        }

        SelectedSource = item.Sources.FirstOrDefault(s => s.SourceId == activeId);
    }

    private static string BuildMetaLine(NCItem item) => string.Join(" · ",
        new[]
        {
            item.Year?.ToString(),
            item.Category,
            item.Area,
            item.Rating is > 0 ? $"★{item.Rating:0.0}" : null,
            item.Genres,
        }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>下载队列(壳层注入;CMS 分集是直链可离线,网页源分集是页面链不提供)。</summary>
    public CVideo.Infrastructure.Downloads.DownloadService? Downloads { get; set; }

    /// <summary>内嵌播放层入口(壳层注入):模块自建会话后送进主窗播放,不再弹独立窗。</summary>
    public Action<PlayerViewModel>? OpenPlayer { get; set; }

    /// <summary>下载一集:入下载队列串行落盘;队列不在(没开库)时提示。</summary>
    public void DownloadEpisode(NCEpisodeItem episode)
    {
        if (Downloads is not { } downloads)
        {
            StatusLine = Tr.R(Lang.Vm.NcDownloadUnavailable);
            return;
        }

        if (string.IsNullOrEmpty(episode.Episode.Url))
        {
            StatusLine = Tr.R(Lang.Vm.NcEpisodeNoUrl);
            return;
        }

        var title = Selected is { } selected ? $"{selected.Title} · {episode.Episode.Title}" : episode.Episode.Title;
        downloads.Enqueue(title, episode.Episode.Url);
        StatusLine = Tr.F(Lang.Vm.NcDownloadQueued, title);
    }

    /// <summary>播放一集:直链 + 进度键发出;视图转播放会话。</summary>
    public void PlayEpisode(NCEpisodeItem episode)
    {
        if (Selected is null || SelectedSource is null || string.IsNullOrEmpty(episode.Episode.Url))
        {
            StatusLine = Tr.R(Lang.Vm.NcEpisodeNoUrl);
            return;
        }

        var key = ProgressKey(Selected.Slug, episode.Episode.GroupIndex, episode.Episode.Index);
        PlayRequested?.Invoke(this,
            ($"{Selected.Title} · {episode.Episode.Title}", new Uri(episode.Episode.Url), key));
    }

    [RelayCommand]
    private void ToggleFollow()
    {
        if (Selected is null)
        {
            return;
        }

        var target = !Selected.IsFollowed;
        _db.SetFollow(Selected.Item.TitleNorm, Selected.Title, target);
        Selected.IsFollowed = target;
        RefreshFollowLabel();
        if (Category == CategoryFollows)
        {
            RebuildVisible();
        }
    }

    // —— 更新日历:近 14 天有更新的条目按天归组 ——

    [RelayCommand]
    public void OpenCalendar()
    {
        IsCalendarMode = true;
        CalendarDays.Clear();
        var nowMs = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        var groups = _db.GetRecent(14, nowMs)
            .GroupBy(i => DateTimeOffset.FromUnixTimeMilliseconds(i.UpdatedAtMs).ToLocalTime().ToString("MM-dd"))
            .OrderByDescending(g => g.Key);
        foreach (var day in groups)
        {
            CalendarDays.Add(new CalendarDayGroup(day.Key,
                day.Select(i => new NCItemViewModel(i, this)).ToList()));
        }

        OnPropertyChanged(nameof(HasCalendar));
    }

    [RelayCommand]
    public void CloseCalendar() => IsCalendarMode = false;

    /// <summary>重建「继续观看」分类的卡片集合(进度键 → 条目)。</summary>
    private void RebuildContinueWatching()
    {
        // 有进度的分集键前缀 nc: → 反查条目。保持轻量:只看库内条目的分集缓存。
        foreach (var card in Cards)
        {
            _ = HasContinueProgress(card);
        }
    }

    // —— 海报懒加载(资源模块同款 4 并发) ——

    public void LoadPosterAsync(NCItemViewModel card)
    {
        if (card.Poster is not null || card.Item.Poster is null)
        {
            return;
        }

        if (_posterCache.TryGetValue(card.Slug, out var cached))
        {
            card.SetPoster(cached);
            return;
        }

        _ = Task.Run(async () =>
        {
            await _posterGate.WaitAsync();
            try
            {
                using var response = await _http.GetAsync(card.Item.Poster);
                var responseBytes = await response.Content.ReadAsByteArrayAsync();
                var bitmap = ImageDecoder.Decode(responseBytes);
                _posterCache[card.Slug] = bitmap;
                AwUi.Post(() => card.SetPoster(bitmap));
            }
            catch (Exception)
            {
                _posterCache[card.Slug] = null;
            }
            finally
            {
                _posterGate.Release();
            }
        });
    }

    /// <summary>详情侧栏海报(同管线,直接回调位图)。</summary>
    public void LoadDetailPosterAsync(string url, Action<Bitmap?> done)
    {
        if (_posterCache.TryGetValue($"detail:{url}", out var cached))
        {
            done(cached);
            return;
        }

        _ = Task.Run(async () =>
        {
            await _posterGate.WaitAsync();
            try
            {
                using var response = await _http.GetAsync(url);
                var responseBytes = await response.Content.ReadAsByteArrayAsync();
                var bitmap = ImageDecoder.Decode(responseBytes);
                _posterCache[$"detail:{url}"] = bitmap;
                AwUi.Post(() => done(bitmap));
            }
            catch (Exception)
            {
                AwUi.Post(() => done(null));
            }
            finally
            {
                _posterGate.Release();
            }
        });
    }

    /// <summary>播放窗口回写的分集进度(nc:slug:group:ep 键)。</summary>
    public void SaveProgress(string progressKey, long positionMs, long durationMs) =>
        _playback.Save(progressKey, positionMs, durationMs);

    private readonly HttpClient _http = new();

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private static string ProgressKey(string slug, int groupIndex, int episodeIndex) =>
        $"nc:{slug}:{groupIndex}:{episodeIndex}";

    /// <summary>播放缓存读库:sourceId → 分组列表。</summary>
    private Dictionary<string, List<NCPlayGroup>>? LoadPlayCache(NCItem item)
    {
        if (string.IsNullOrEmpty(item.PlayJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, List<NCPlayGroup>>>(item.PlayJson, JsonOpts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private List<NCPlayGroup> LoadPlayGroups(NCItem item) =>
        LoadPlayCache(item)?.SelectMany(kv => kv.Value).ToList() ?? [];

    // ── 网页影视源(fofo/ikanpp/iyf)浏览 ──────────────────────────────────────

    /// <summary>网页源播放请求(标题 + 直链 + 防盗链头);由视图转成播放会话。</summary>
    public event EventHandler<(string Title, Uri Url, IReadOnlyDictionary<string, string> Headers, long ResumeMs)>? WebPlayRequested;

    public ObservableCollection<CinemaChipViewModel> WebSourceChips { get; } = new();
    public ObservableCollection<CinemaChipViewModel> WebCategoryChips { get; } = new();
    public ObservableCollection<WebItemViewModel> WebCards { get; } = new();
    public ObservableCollection<WebEpisodeItem> WebEpisodes { get; } = new();

    [ObservableProperty]
    public partial bool IsWebMode { get; set; }

    [ObservableProperty]
    public partial string WebStatusLine { get; set; } = Tr.R(Lang.Vm.NcNoWebSources);

    [ObservableProperty]
    public partial string WebSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsWebBusy { get; set; }

    [ObservableProperty]
    public partial bool HasWebDetail { get; set; }

    [ObservableProperty]
    public partial string WebDetailTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WebDetailMeta { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string WebDetailOverview { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsLoadingWebDetail { get; set; }

    public bool HasWebCards => WebCards.Count > 0;

    private readonly List<(WCSource Source, IWebCatalogProvider Provider)> _webCatalogs = [];
    private List<CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase.WebSource> _webSourceRows = [];
    private WCSource? _selectedWebSource;
    private IWebCatalogProvider? _selectedWebProvider;
    private WCCategory? _selectedWebCategory;
    private int _webPage = 1;
    private bool _webHasMore;
    private WebItemViewModel? _openedWebItem;

    /// <summary>进入 / 退出网页源浏览模式;首次进入自动拉源清单。</summary>
    [RelayCommand]
    public async Task ToggleWebModeAsync()
    {
        IsWebMode = !IsWebMode;
        HasWebDetail = false;
        if (IsWebMode && WebSourceChips.Count == 0)
        {
            await LoadWebSourcesAsync().ConfigureAwait(true);
        }
    }

    /// <summary>拉网页源清单并生成源芯片;红果短剧作为免导入内置源补在首位。</summary>
    [RelayCommand]
    public async Task LoadWebSourcesAsync()
    {
        _webSourceRows = _db.GetWebSources().ToList();
        WebSourceChips.Clear();
        _webCatalogs.Clear();

        // 内置红果源:用户清单里没有(或被删过)也补上;ohg.exe 缺失则静默隐藏。
        if (_webSourceRows.All(r => !string.Equals(r.Kind, "hongguo", StringComparison.OrdinalIgnoreCase)) &&
            CVideo.Content.WebCatalog.WebCatalogProviders.Create("hongguo") is CVideo.Content.Hongguo.HongguoCatalogProvider { IsAvailable: true } hongguo)
        {
            var builtin = CVideo.Content.WebCatalog.WebCatalogProviders.HongguoSource;
            _webCatalogs.Add((builtin, hongguo));
            WebSourceChips.Add(new CinemaChipViewModel(builtin.Name, false, _ => SelectWebSourceAsync(builtin.Name)));
        }

        foreach (var row in _webSourceRows)
        {
            if (CVideo.Content.WebCatalog.WebCatalogProviders.Create(row.Kind) is not { } provider)
            {
                continue;
            }

            var source = new WCSource(row.Kind, row.Name, row.BaseUrl, row.UserAgent, row.Referer);
            _webCatalogs.Add((source, provider));
            WebSourceChips.Add(new CinemaChipViewModel(row.Name, false, _ => SelectWebSourceAsync(row.Name)));
        }

        WebStatusLine = _webCatalogs.Count == 0
            ? Tr.R(Lang.Vm.NcNoWebSourcesAvailable)
            : Tr.F(Lang.Vm.NcWebSourcesReadyFormat, _webCatalogs.Count);
        if (_webCatalogs.Count > 0 && _selectedWebSource is null)
        {
            await SelectWebSourceAsync(_webCatalogs[0].Source.Name).ConfigureAwait(true);
        }
    }

    /// <summary>选源:拉分类骨架并加载第一屏。</summary>
    public async Task SelectWebSourceAsync(string name)
    {
        var found = _webCatalogs.FirstOrDefault(t => t.Source.Name == name);
        if (found.Source is null)
        {
            return;
        }

        _selectedWebSource = found.Source;
        _selectedWebProvider = found.Provider;
        _selectedWebCategory = null;
        _openedWebItem = null;
        HasWebDetail = false;
        IsWebBusy = true;
        WebStatusLine = Tr.F(Lang.Vm.NcWebLoadingFormat, name);
        try
        {
            var categories = await found.Provider.CategoriesAsync(found.Source).ConfigureAwait(true);
            WebCategoryChips.Clear();
            WebCategoryChips.Add(new CinemaChipViewModel(Tr.R(Lang.Vm.NcWebHome), true,
                _ => SelectWebCategoryAsync(null), WebChipKeyHome));
            string? currentGroup = null;
            foreach (var category in categories)
            {
                if (category.IsGroup)
                {
                    currentGroup = category.Name;
                    WebCategoryChips.Add(new CinemaChipViewModel(category.Name, false,
                        _ => SelectWebCategoryAsync(new WCCategory(category.Id, category.Name))));
                    continue;
                }

                var label = category.Group is null ? category.Name : $"{category.Group}·{category.Name}";
                var target = category;
                WebCategoryChips.Add(new CinemaChipViewModel(label, false,
                    _ => SelectWebCategoryAsync(target)));
            }

            WebCategoryChips.Add(new CinemaChipViewModel(Tr.R(Lang.Vm.NcWebSearchChip), false,
                _ => WebSearchAsync(), WebChipKeySearch));
            await SelectWebCategoryAsync(null).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            WebStatusLine = Tr.F(Lang.Vm.NcWebCategoryFailedFormat, name, ex.Message);
        }
        finally
        {
            IsWebBusy = false;
        }
    }

    /// <summary>选分类:首页 / 分类页,载入第一屏。</summary>
    public async Task SelectWebCategoryAsync(WCCategory? category)
    {
        if (_selectedWebSource is null || _selectedWebProvider is null)
        {
            return;
        }

        _selectedWebCategory = category;
        MarkWebChips(category);
        WebCards.Clear();
        OnPropertyChanged(nameof(HasWebCards));
        HasWebDetail = false;
        _webPage = 1;
        IsWebBusy = true;
        WebStatusLine = Tr.F(Lang.Vm.NcWebLoadCategoryFormat, category?.Name ?? Tr.R(Lang.Vm.NcWebHome));
        try
        {
            var page = await _selectedWebProvider.ListAsync(_selectedWebSource, category, 1).ConfigureAwait(true);
            AppendWebCards(page.Items);
            _webHasMore = page.HasMore;
            WebStatusLine = Tr.F(Lang.Vm.NcWebLoadedFormat, _selectedWebSource.Name, WebCards.Count, _webHasMore ? Tr.R(Lang.Vm.NcWebHasMoreSuffix) : string.Empty);
        }
        catch (Exception ex)
        {
            WebStatusLine = Tr.F(Lang.Vm.NcWebLoadFailedFormat, _selectedWebSource.Name, ex.Message);
        }
        finally
        {
            IsWebBusy = false;
        }
    }

    /// <summary>
    /// 标题栏统一搜索入口:进网页源模式用当前源(默认首位红果)搜词;
    /// 网页源不可用回退 CMS 聚合搜索。页内不再放搜索框。
    /// </summary>
    public async Task SearchFromShellAsync(string query)
    {
        if (!IsWebMode)
        {
            await ToggleWebModeAsync().ConfigureAwait(true);
        }

        if (IsWebMode && _selectedWebProvider is not null)
        {
            WebSearchText = query;
            await WebSearchAsync().ConfigureAwait(true);
            return;
        }

        SearchText = query;
        Reload();
    }

    /// <summary>网页源搜索(当前源,第一页)。</summary>
    [RelayCommand]
    public async Task WebSearchAsync()
    {
        if (_selectedWebSource is null || _selectedWebProvider is null)
        {
            return;
        }

        var keyword = WebSearchText.Trim();
        if (keyword.Length == 0)
        {
            WebStatusLine = Tr.R(Lang.Vm.NcWebEnterKeyword);
            return;
        }

        MarkWebChips(null);
        WebCards.Clear();
        OnPropertyChanged(nameof(HasWebCards));
        HasWebDetail = false;
        IsWebBusy = true;
        WebStatusLine = Tr.F(Lang.Vm.NcWebSearchingFormat, keyword);
        try
        {
            var page = await _selectedWebProvider.SearchAsync(_selectedWebSource, keyword, 1).ConfigureAwait(true);
            AppendWebCards(page.Items);
            _webHasMore = false;
            WebStatusLine = Tr.F(Lang.Vm.NcWebSearchDoneFormat, WebCards.Count);
        }
        catch (Exception ex)
        {
            WebStatusLine = Tr.F(Lang.Vm.SearchFailedFormat, ex.Message);
        }
        finally
        {
            IsWebBusy = false;
        }
    }

    /// <summary>翻页:追加下一页(仅分类页)。</summary>
    [RelayCommand]
    public async Task LoadMoreWebAsync()
    {
        if (!IsWebBusy && _webHasMore && _selectedWebSource is not null && _selectedWebProvider is not null)
        {
            _webPage++;
            IsWebBusy = true;
            try
            {
                var page = await _selectedWebProvider.ListAsync(
                    _selectedWebSource, _selectedWebCategory, _webPage).ConfigureAwait(true);
                AppendWebCards(page.Items);
                _webHasMore = page.HasMore;
                WebStatusLine = Tr.F(Lang.Vm.NcWebPageLoadedFormat, _webPage, WebCards.Count);
            }
            catch (Exception ex)
            {
                _webPage--;
                WebStatusLine = Tr.F(Lang.Vm.NcWebPageFailedFormat, ex.Message);
            }
            finally
            {
                IsWebBusy = false;
            }
        }
    }

    /// <summary>
    /// 网源卡片直接播放(腾讯式跳转):拉分集 → 起播第 1 集(独立窗右栏带全量选集);
    /// 墙面不切详情(HasWebDetail 保持 false),浏览现场不动。
    /// </summary>
    public async Task PlayWebCardDirectAsync(WebItemViewModel card)
    {
        var detailShown = HasWebDetail;
        await OpenWebItemAsync(card);
        if (!detailShown)
        {
            HasWebDetail = false; // 详情数据已取走,墙面复位
        }

        var first = WebEpisodes.FirstOrDefault();
        if (first is null)
        {
            WebStatusLine = Tr.R(Lang.Vm.NcEpisodeNoUrl);
            return;
        }

        await PlayWebEpisodeAsync(first);
    }

    /// <summary>打开网页源条目详情:简介 + 分集。</summary>
    [RelayCommand]
    public async Task OpenWebItemAsync(WebItemViewModel card)
    {
        if (_selectedWebProvider is null || _selectedWebSource is null || IsLoadingWebDetail)
        {
            return;
        }

        _openedWebItem = card;
        IsLoadingWebDetail = true;
        HasWebDetail = true;
        WebDetailTitle = card.Title;
        WebDetailMeta = string.Empty;
        WebDetailOverview = string.Empty;
        WebEpisodes.Clear();
        try
        {
            var detail = await _selectedWebProvider.DetailAsync(_selectedWebSource, card.Id).ConfigureAwait(true);
            WebDetailTitle = detail.Item.Title;
            WebDetailMeta = string.Join(" · ", detail.Facts.Select(f => $"{f.Label}:{f.Value}"));
            WebDetailOverview = string.Join("\n", detail.Paragraphs);
            WebEpisodes.Clear();
            foreach (var episode in detail.Episodes)
            {
                WebEpisodes.Add(new WebEpisodeItem(episode));
            }

            WebStatusLine = Tr.F(Lang.Vm.NcWebDetailStatusFormat, detail.Item.Title, detail.Episodes.Count);
        }
        catch (Exception ex)
        {
            WebStatusLine = Tr.F(Lang.Vm.NcWebDetailFailedFormat, ex.Message);
            HasWebDetail = false;
        }
        finally
        {
            IsLoadingWebDetail = false;
        }
    }

    /// <summary>当前正在播的网页源分集(选集侧栏高亮 + 换画质续播定位用)。</summary>
    private WebEpisodeItem? _activeWebEpisode;

    /// <summary>点分集:解析播放地址并请求播放窗口(带防盗链头);resumeMs 换画质续播用。</summary>
    [RelayCommand]
    public async Task PlayWebEpisodeAsync(WebEpisodeItem item) => await PlayWebEpisodeAsync(item, 0);

    public async Task PlayWebEpisodeAsync(WebEpisodeItem item, long resumeMs)
    {
        if (_selectedWebProvider is null || _selectedWebSource is null)
        {
            return;
        }

        try
        {
            var stream = await _selectedWebProvider.StreamAsync(_selectedWebSource, item.Episode)
                .ConfigureAwait(true);
            _activeWebEpisode = item;
            var title = $"{WebDetailTitle} · {item.Label}";
            WebPlayRequested?.Invoke(this, (title, new Uri(stream.Url), stream.Headers, resumeMs));
        }
        catch (Exception ex)
        {
            WebStatusLine = Tr.F(Lang.Vm.NcWebPlayFailedFormat, ex.Message);
        }
    }

    /// <summary>当前网页源是不是红果(红果才有清晰度档位可切)。</summary>
    public bool IsHongguoSource => string.Equals(_selectedWebSource?.Kind, "hongguo", StringComparison.OrdinalIgnoreCase);

    /// <summary>当前画质(ohg --quality 原值;非红果给 null)。</summary>
    public string? WebQuality =>
        FindHongguoProvider()?.Quality;

    /// <summary>清晰度档位:腾讯式标签(1080P 蓝光…),顺序即界面顺序。</summary>
    public IReadOnlyList<(string Label, string Quality)> WebQualityTiers { get; } =
    [
        ("1080P 蓝光", "1080p"),
        ("720P 超清", "720p"),
        ("540P 高清", "540p"),
        ("480P 标清", "480p"),
        ("360P 流畅", "360p"),
    ];

    /// <summary>当前画质对应的界面标签(找不到映射时回退原值;非红果 null)。</summary>
    public string? WebQualityLabel
    {
        get
        {
            var quality = WebQuality;
            if (quality is null)
            {
                return null;
            }

            foreach (var (label, tier) in WebQualityTiers)
            {
                if (tier == quality)
                {
                    return label;
                }
            }

            return quality;
        }
    }

    /// <summary>当前正在播的分集标签(选集侧栏高亮;null = 无)。</summary>
    public string? ActiveWebEpisodeLabel => _activeWebEpisode?.Label;

    /// <summary>
    /// 换清晰度:回写 Provider(按画质分目录缓存,旧档不重下)→ 重取当前集流 → 续播。
    /// </summary>
    public async Task SwitchWebQualityAsync(string quality, long resumeMs)
    {
        if (FindHongguoProvider() is not { } hongguo || _activeWebEpisode is null)
        {
            return;
        }

        hongguo.Quality = quality;
        await PlayWebEpisodeAsync(_activeWebEpisode, resumeMs).ConfigureAwait(true);
    }

    private CVideo.Content.Hongguo.HongguoCatalogProvider? FindHongguoProvider()
    {
        if (!IsHongguoSource)
        {
            return null;
        }

        return _webCatalogs
            .Where(t => t.Source.Name == _selectedWebSource?.Name)
            .Select(t => t.Provider)
            .OfType<CVideo.Content.Hongguo.HongguoCatalogProvider>()
            .FirstOrDefault();
    }

    [RelayCommand]
    private void CloseWebDetail() => HasWebDetail = false;

    /// <summary>网页源封面懒加载(经适配器带防盗链头)。</summary>
    public async Task LoadWebPosterAsync(WebItemViewModel card)
    {
        if (_selectedWebProvider is null || card.Poster is not null || card.Cover.Length == 0)
        {
            return;
        }

        try
        {
            var bytes = await _selectedWebProvider.CoverBytesAsync(_selectedWebSource!, card.Cover)
                .ConfigureAwait(false);
            var bitmap = AwUi.Invoke(() =>
            {
                try
                {
                    // 直接解字节
                    return ImageDecoder.Decode(bytes);
                }
                catch (Exception)
                {
                    return null;
                }
            });
            if (bitmap is not null)
            {
                card.SetPoster(bitmap);
            }
        }
        catch (Exception)
        {
            // 封面失败保持占位,不打断浏览。
        }
    }

    private void AppendWebCards(IEnumerable<WCItem> items)
    {
        foreach (var item in items)
        {
            WebCards.Add(new WebItemViewModel(item.Id, item.Title, item.CoverUrl, item.Remark, this));
        }

        OnPropertyChanged(nameof(HasWebCards));
    }

    /// <summary>语言切换:仅重译网页源芯片里的本地固定项(首页/搜索),保留远端分类与选中态。</summary>
    private void RefreshWebCategoryChipsLocalized()
    {
        for (var i = 0; i < WebCategoryChips.Count; i++)
        {
            var chip = WebCategoryChips[i];
            if (chip.Value == WebChipKeyHome)
            {
                WebCategoryChips[i] = new CinemaChipViewModel(
                    Tr.R(Lang.Vm.NcWebHome), chip.IsSelected, _ => SelectWebCategoryAsync(null), WebChipKeyHome);
            }
            else if (chip.Value == WebChipKeySearch)
            {
                WebCategoryChips[i] = new CinemaChipViewModel(
                    Tr.R(Lang.Vm.NcWebSearchChip), chip.IsSelected, _ => WebSearchAsync(), WebChipKeySearch);
            }
        }
    }

    /// <summary>芯片高亮:分类模式(首页/分类)互斥;搜索态全部熄灭。</summary>
    private void MarkWebChips(WCCategory? category)
    {
        var selectedName = category is null ? null : WebChipLabel(category);
        foreach (var chip in WebCategoryChips)
        {
            chip.IsSelected = category is not null
                && chip.Value != WebChipKeyHome
                && chip.Value != WebChipKeySearch
                && chip.Name == selectedName;
        }

        var homeChip = WebCategoryChips.FirstOrDefault(c => c.Value == WebChipKeyHome);
        if (homeChip is not null)
        {
            homeChip.IsSelected = category is null;
        }
    }

    private static string WebChipLabel(WCCategory category) =>
        category.Group is null ? category.Name : $"{category.Group}·{category.Name}";
}

/// <summary>一个源的播放分组(缓存与分集行共用)。</summary>
public sealed record NCPlayGroup(string SourceId, string SourceName, int GroupIndex, string GroupName,
    IReadOnlyList<NCEpisode> Episodes);

/// <summary>一集:标题 + 直链 + 定位(组/集序号,进度键用)。</summary>
public sealed record NCEpisode(string Title, string Url, int GroupIndex, int Index);

/// <summary>详情页分集行。</summary>
public sealed record NCEpisodeItem(NCEpisode Episode, string ProgressText)
{
    public bool HasProgress => ProgressText.Length > 0;
}

/// <summary>更新日历的一天。</summary>
public sealed record CalendarDayGroup(string Day, IReadOnlyList<NCItemViewModel> Items);

/// <summary>网页影视源(fofo/ikanpp/iyf)列表卡:封面经适配器带防盗链头拉取,懒加载。</summary>
public sealed partial class WebItemViewModel(string id, string title, string cover, string remark,
    NetworkCinemaViewModel host) : ObservableObject
{
    public string Id { get; } = id;

    public string Title { get; } = title;

    public string Cover { get; } = cover;

    public string Remark { get; } = remark;

    [ObservableProperty]
    public partial Bitmap? Poster { get; private set; }

    internal void SetPoster(Bitmap? bitmap) => Poster = bitmap;

    public void RequestPoster() => _ = host.LoadWebPosterAsync(this);
}

/// <summary>网页源详情的一集。</summary>
public sealed partial class WebEpisodeItem(WCEpisode episode) : ObservableObject
{
    public WCEpisode Episode { get; } = episode;

    public string Label => Episode.Title;
}

