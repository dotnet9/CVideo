using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using AwAUI.Graphics;
using AwAUI.Imaging;
using CVideo.Content.Cinema;
using CVideo.Infrastructure.Cinema;
using CVideo.Infrastructure.Platform;
using CVideo.Infrastructure.Playback;
using CVideo.Playback.Engine;
using CVideo.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>影院面板:海报墙浏览(书架/海报/卡片/列表),电影与剧集分组,继续观看,筛选排序搜索与播放。</summary>
public partial class CinemaViewModel : ObservableObject
{
    public const string CategoryAll = "all";
    public const string CategoryMovies = "movies";
    public const string CategorySeries = "series";
    public const string CategoryBinge = "binge";
    public const string CategoryWant = "want";
    public const string CategoryFootprint = "footprint";
    public const string CategoryUnmatched = "unmatched";

    private readonly CinemaDatabase _db;
    private readonly SettingsStore _settings;
    private readonly PlaybackProgressStore _playback;
    private readonly HttpClient _http = new();
    private readonly SemaphoreSlim _posterGate = new(4, 4);
    private readonly Action<string, string> _playFile;
    private readonly string _dataRoot;
    private readonly ConcurrentDictionary<string, Bitmap?> _imageCache = new();

    public CinemaViewModel(CinemaDatabase database, SettingsStore settings,
        Func<VideoPlayerSession> playerFactory,
        PlaybackProgressStore playback,
        Action<string, string> playFile,
        string dataRoot = "")
    {
        _db = database;
        _settings = settings;
        _playback = playback;
        _dataRoot = dataRoot;
        PlayerFactory = playerFactory;
        _playFile = playFile;
        BuildCategoryChips();

        Reload();
    }

    /// <summary>按当前语言重建分类芯片(稳定键保留,选中态按当前 Category 恢复)。</summary>
    private void BuildCategoryChips()
    {
        CategoryChips.Clear();
        foreach (var (key, name) in new[]
        {
            (CategoryAll, Tr.R(Lang.Vm.CinemaCategoryAll)),
            (CategoryMovies, Tr.R(Lang.Vm.CinemaCategoryMovies)),
            (CategorySeries, Tr.R(Lang.Vm.CinemaCategorySeries)),
            (CategoryBinge, Tr.R(Lang.Vm.CinemaCategoryBinge)),
            (CategoryWant, Tr.R(Lang.Vm.CinemaCategoryWant)),
            (CategoryFootprint, Tr.R(Lang.Vm.CinemaCategoryFootprint)),
            (CategoryUnmatched, Tr.R(Lang.Vm.CinemaCategoryUnmatched)),
        })
        {
            CategoryChips.Add(new CinemaChipViewModel(name, key == Category,
                chip => SetCategory(chip.Value), key));
        }
    }

    public Func<VideoPlayerSession> PlayerFactory { get; }

    public PlaybackProgressStore Playback => _playback;

    /// <summary>海报墙卡片(全部,未经筛选)。</summary>
    public ObservableCollection<CinemaCardViewModel> Cards { get; } = new();

    /// <summary>当前筛选与排序下的海报墙。</summary>
    public ObservableCollection<CinemaCardViewModel> VisibleCards { get; } = new();

    /// <summary>首页继续观看(可续播,按最近更新)。</summary>
    public ObservableCollection<CinemaCardViewModel> ContinueWatching { get; } = new();

    /// <summary>类型芯片(来自库内数据)。</summary>
    public ObservableCollection<CinemaChipViewModel> GenreChips { get; } = new();

    /// <summary>分类导航芯片:全部 / 电影 / 电视剧 / 未匹配。</summary>
    public ObservableCollection<CinemaChipViewModel> CategoryChips { get; } = new();

    [ObservableProperty]
    public partial CinemaCardViewModel? Selected { get; set; }

    [ObservableProperty]
    public partial string StatusLine { get; set; } = Tr.R(Lang.Vm.CinemaPickFolderHint);

    /// <summary>海报手动挑选(M50):本地图片复制进产品数据目录并锁定,TMDB 刮削不再覆写。</summary>
    public async Task<string> CopyPosterAsync(string pickedImagePath)
    {
        // 产品根(包场 CVideo);根未知(Snaps/测试态)回落旧共享根,行为不变。
        var root = string.IsNullOrWhiteSpace(_dataRoot)
            ? CVideo.Core.Data.AppData.LegacyRoot()
            : _dataRoot;
        var dir = Path.Combine(root, "posters");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"{Guid.NewGuid():N}{Path.GetExtension(pickedImagePath)}");
        await using var source = File.OpenRead(pickedImagePath);
        await using var targetStream = File.Create(target);
        await source.CopyToAsync(targetStream);
        return target;
    }

    /// <summary>锁定海报入库;传 null 解锁恢复 TMDB 海报。</summary>
    public void SetPosterOverride(string entryFilePath, string? overridePath)
    {
        _db.SetPosterOverride(entryFilePath, overridePath);
    }

    [ObservableProperty]
    public partial string TmdbApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CategoryLabel))]
    public partial string Category { get; set; } = CategoryAll;

    [ObservableProperty]
    public partial string? SelectedGenre { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortLabel))]
    public partial int SortIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterLabel))]
    public partial int FilterIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ViewModeLabel))]
    public partial int ViewModeIndex { get; set; }

    public bool HasCards => Cards.Count > 0;
    public bool HasContinue => ContinueWatching.Count > 0;

    public string SortLabel => SortLabels[SortIndex];
    public string FilterLabel => FilterLabels[FilterIndex];
    public string ViewModeLabel => ViewModeLabels[ViewModeIndex];
    public string CategoryLabel => Category;

    public IReadOnlyList<string> SortLabels => [Tr.R(Lang.Vm.SortRecent), Tr.R(Lang.Vm.SortTitle), Tr.R(Lang.Vm.SortYear), Tr.R(Lang.Vm.SortRating), Tr.R(Lang.Vm.SortRuntime)];
    public IReadOnlyList<string> FilterLabels => [Tr.R(Lang.Vm.FilterAllStates), Tr.R(Lang.Vm.StateUnwatched), Tr.R(Lang.Vm.StateWatching), Tr.R(Lang.Vm.StateWatched), Tr.R(Lang.Vm.FilterFavorites), Tr.R(Lang.Vm.FilterThisWeek)];
    public IReadOnlyList<string> ViewModeLabels => [Tr.R(Lang.Vm.ViewShelf), Tr.R(Lang.Vm.ViewPosters), Tr.R(Lang.Vm.ViewCards), Tr.R(Lang.Vm.ViewList)];

    private void RefreshViewModeLabel()
    {
        OnPropertyChanged(nameof(ViewModeLabels));
        OnPropertyChanged(nameof(ViewModeLabel));
    }

    private void RefreshSortLabel()
    {
        OnPropertyChanged(nameof(SortLabels));
        OnPropertyChanged(nameof(SortLabel));
    }

    private void RefreshFilterLabel()
    {
        OnPropertyChanged(nameof(FilterLabels));
        OnPropertyChanged(nameof(FilterLabel));
    }

    /// <summary>语言切换:重建分类芯片、刷新视图/排序/筛选标签、逐卡刷新本地化文案并重建可见墙。</summary>
    public void RefreshLocalized()
    {
        BuildCategoryChips();
        RefreshViewModeLabel();
        RefreshSortLabel();
        RefreshFilterLabel();
        // VisibleCards / ContinueWatching / ActorWorks 复用 Cards 实例,逐卡通知本地化属性重译。
        foreach (var card in Cards)
        {
            card.RefreshLocalizedTexts();
        }

        RebuildVisible();
    }

    /// <summary>详情变化(收藏/进度)通知外壳刷新。</summary>
    public event EventHandler? LibraryChanged;

    /// <summary>扫描根目录;外壳「重新扫描影院」复用。</summary>
    public string? MoviesRoot { get; private set; }

    public async Task ScanFolderAsync(string folder)
    {
        MoviesRoot = folder;
        StatusLine = Tr.R(Lang.Vm.CinemaScanning);
        var count = await Task.Run(() => _db.ImportFolder(folder));
        Reload();
        StatusLine = Tr.F(Lang.Vm.CinemaScanDoneFormat, count, _db.GetAll().Count);
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ScrapeAsync()
    {
        var key = TmdbApiKey.Trim();
        if (key.Length == 0)
        {
            StatusLine = Tr.R(Lang.Vm.TmdbKeyAutoHint);
            return;
        }

        _settings.Save(_settings.Load() with { TmdbApiKey = key });
        var client = new TmdbClient(key);
        var hit = 0;

        // 第一段:NFO 带 TMDB ID 入库的行有 id 无海报,按 id 直拉详情,不走搜索。
        var withIds = _db.GetIdsWithoutArt();
        foreach (var item in withIds)
        {
            StatusLine = item.IsSeries
                ? Tr.F(Lang.Vm.FillDetailsSeriesFormat, item.SeriesTitle ?? item.Title)
                : Tr.F(Lang.Vm.FillDetailsFormat, item.Title);
            try
            {
                if (item.IsSeries)
                {
                    var seriesTitle = item.SeriesTitle ?? item.Title;
                    var detail = await client.GetTvAsync(item.TmdbId!.Value);
                    if (detail is not null && _db.SaveTvMatch(seriesTitle, detail, item.TmdbId.Value) > 0)
                    {
                        hit++;
                    }
                }
                else
                {
                    var detail = await client.GetMovieAsync(item.TmdbId!.Value);
                    if (detail is not null)
                    {
                        _db.SaveMatch(item.FilePath, detail, item.TmdbId.Value);
                        hit++;
                    }
                }
            }
            catch (Exception)
            {
                // 单项失败不中断整轮;状态行最后统一汇报。
            }
        }

        // 第二段:完全没有 id 的,标题搜索取最佳。
        var pending = _db.GetUnmatched();
        foreach (var item in pending)
        {
            StatusLine = item.IsSeries
                ? Tr.F(Lang.Vm.ScrapingSeriesFormat, item.SeriesTitle)
                : Tr.F(Lang.Vm.ScrapingFormat, item.Title);
            try
            {
                if (item.IsSeries)
                {
                    var seriesTitle = item.SeriesTitle ?? item.Title;
                    var results = await client.SearchTvAsync(seriesTitle);
                    var best = results.FirstOrDefault();
                    if (best is null)
                    {
                        continue;
                    }

                    var detail = await client.GetTvAsync(best.Id);
                    if (detail is not null)
                    {
                        hit++;
                        _db.SaveTvMatch(seriesTitle, detail, best.Id);
                    }
                }
                else
                {
                    var results = await client.SearchMovieAsync(item.Title, item.Year);
                    var best = results.FirstOrDefault();
                    if (best is null)
                    {
                        continue;
                    }

                    var detail = await client.GetMovieAsync(best.Id);
                    if (detail is not null)
                    {
                        _db.SaveMatch(item.FilePath, detail, best.Id);
                        hit++;
                    }
                }
            }
            catch (Exception)
            {
                // 单项失败不中断整轮;状态行最后统一汇报。
            }
        }

        Reload();
        StatusLine = Tr.F(Lang.Vm.ScrapeDoneFormat, hit, withIds.Count + pending.Count);
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    // —— 手动重配:搜索候选 → 选择写回 ——

    /// <summary>重新匹配的候选列表(搜索结果)。</summary>
    public ObservableCollection<TmdbSearchItem> RematchCandidates { get; } = new();

    [ObservableProperty]
    public partial string RematchQuery { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsRematchOpen { get; set; }

    private TmdbClient CreateClient()
    {
        var key = TmdbApiKey.Trim();
        if (key.Length == 0)
        {
            throw new InvalidOperationException(Tr.R(Lang.Vm.TmdbKeyMissing));
        }

        return new TmdbClient(key);
    }

    /// <summary>展开重配面板,查询预填当前标题。</summary>
    [RelayCommand]
    private void OpenRematch()
    {
        if (Selected is null)
        {
            StatusLine = Tr.R(Lang.Vm.SelectCardForRematch);
            return;
        }

        RematchQuery = Selected.Title;
        RematchCandidates.Clear();
        IsRematchOpen = true;
    }

    [RelayCommand]
    private void CloseRematch() => IsRematchOpen = false;

    [RelayCommand]
    public async Task SearchRematchAsync()
    {
        var card = Selected;
        var query = RematchQuery.Trim();
        if (card is null || query.Length == 0)
        {
            return;
        }

        try
        {
            var client = CreateClient();
            var results = card.IsSeries
                ? await client.SearchTvAsync(query)
                : await client.SearchMovieAsync(query, card.Year);
            RematchCandidates.Clear();
            foreach (var item in results.Take(12))
            {
                RematchCandidates.Add(item);
            }

            StatusLine = RematchCandidates.Count > 0
                ? Tr.F(Lang.Vm.RematchFoundFormat, query, RematchCandidates.Count)
                : Tr.F(Lang.Vm.RematchNoneFormat, query);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
            or System.Net.Sockets.SocketException or TaskCanceledException)
        {
            StatusLine = Tr.F(Lang.Vm.SearchFailedFormat, ex.Message);
        }
    }

    /// <summary>把候选写回:电影更新单片,剧集先清旧系列再整系列覆盖。</summary>
    [RelayCommand]
    public async Task ApplyRematchAsync(TmdbSearchItem? candidate)
    {
        var card = Selected;
        if (candidate is null || card is null)
        {
            return;
        }

        try
        {
            var client = CreateClient();
            if (card.IsSeries)
            {
                var detail = await client.GetTvAsync(candidate.Id);
                if (detail is null)
                {
                    StatusLine = Tr.R(Lang.Vm.DetailFetchFailed);
                    return;
                }

                _db.ClearSeriesMatch(card.Title);
                _db.SaveTvMatch(card.Title, detail, candidate.Id);
            }
            else
            {
                var detail = await client.GetMovieAsync(candidate.Id);
                if (detail is null)
                {
                    StatusLine = Tr.R(Lang.Vm.DetailFetchFailed);
                    return;
                }

                _db.SaveMatch(card.Head.FilePath, detail, candidate.Id);
            }

            IsRematchOpen = false;
            RematchCandidates.Clear();
            Reload();
            Selected = Cards.FirstOrDefault(c => c.Head.FilePath == card.Head.FilePath);
            StatusLine = Tr.F(Lang.Vm.RematchedFormat, candidate.Title);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
            or System.Net.Sockets.SocketException or TaskCanceledException)
        {
            StatusLine = Tr.F(Lang.Vm.RematchFailedFormat, ex.Message);
        }
    }

    /// <summary>导出 Kodi 系 NFO:电影写同名 .nfo;剧集写 tvshow.nfo + 每集同名 .nfo。网盘行不支持。</summary>
    [RelayCommand]
    private async Task ExportNfoAsync()
    {
        var card = Selected;
        if (card is null)
        {
            StatusLine = Tr.R(Lang.Vm.SelectCardForExport);
            return;
        }

        if (card.IsCloud)
        {
            StatusLine = Tr.R(Lang.Vm.CloudNoNfoHint);
            return;
        }

        try
        {
            var written = await Task.Run(() =>
            {
                var count = 0;
                if (card.IsSeries)
                {
                    var show = card.Episodes[0];
                    File.WriteAllText(
                        Path.Combine(Path.GetDirectoryName(show.FilePath) ?? ".", "tvshow.nfo"),
                        NfoFile.WriteTvShow(TmdbTvDetailFrom(card), card.Head.TmdbId ?? 0));
                    count++;
                    foreach (var episode in card.Episodes)
                    {
                        File.WriteAllText(
                            Path.ChangeExtension(episode.FilePath, ".nfo"),
                            NfoFile.WriteEpisode(card.Title, episode.Title,
                                episode.Season, episode.Episode,
                                episode.Overview, episode.Rating, episode.TmdbId));
                        count++;
                    }
                }
                else
                {
                    File.WriteAllText(
                        Path.ChangeExtension(card.Head.FilePath, ".nfo"),
                        NfoFile.WriteMovie(TmdbDetailFrom(card), card.Head.TmdbId ?? 0));
                    count++;
                }

                return count;
            });
            StatusLine = Tr.F(Lang.Vm.NfoExportedFormat, written);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException)
        {
            StatusLine = Tr.F(Lang.Vm.ExportFailedFormat, ex.Message);
        }
    }

    /// <summary>库内数据 → 详情记录(导出 NFO 不再回访网络,缓存里有什么写什么)。</summary>
    private static TmdbMovieDetail TmdbDetailFrom(CinemaCardViewModel card) => new(
        card.Head.TmdbId ?? 0,
        card.Title,
        null,
        card.Overview,
        card.PosterPath ?? string.Empty,
        card.BackdropPath ?? string.Empty,
        card.Year is { } year ? $"{year}-01-01" : null,
        card.Rating ?? 0,
        (card.GenresText ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        card.RuntimeMinutes ?? 0,
        [],
        card.Cast,
        null);

    private static TmdbTvDetail TmdbTvDetailFrom(CinemaCardViewModel card) => new(
        card.Head.TmdbId ?? 0,
        card.Title,
        null,
        card.Overview,
        card.PosterPath ?? string.Empty,
        card.BackdropPath ?? string.Empty,
        card.Year is { } year ? $"{year}-01-01" : null,
        card.Rating ?? 0,
        (card.GenresText ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        card.SeasonCount,
        card.Cast,
        null);

    /// <summary>请求播放:详情页按钮 / 海报卡双击;统一走外壳播放管线。</summary>
    [RelayCommand]
    private void Play()
    {
        if (Selected is { } card)
        {
            PlayEpisode(card.ResumeTarget ?? card.Episodes[0]);
        }
    }

    public void PlayEpisode(CinemaMovie episode)
    {
        var title = episode.IsSeries
            ? $"{episode.SeriesTitle ?? episode.Title} S{episode.Season ?? 1:E2}E{episode.Episode:00}"
            : episode.Title;
        _playFile(title, episode.FilePath);
    }

    [RelayCommand]
    private void CycleSort()
    {
        SortIndex = (SortIndex + 1) % SortLabels.Count;
        ApplyFilters();
    }

    [RelayCommand]
    private void CycleFilter()
    {
        FilterIndex = (FilterIndex + 1) % FilterLabels.Count;
        ApplyFilters();
    }

    [RelayCommand]
    private void CycleViewMode()
    {
        ViewModeIndex = (ViewModeIndex + 1) % ViewModeLabels.Count;
    }

    /// <summary>列表视图单独走 ListBox 模板,其余三态共用海报卡模板。</summary>
    public bool IsListView => ViewModeIndex == 3;

    [RelayCommand]
    private void SetCategory(string? category)
    {
        if (category is not null)
        {
            SelectCategory(category);
        }
    }

    /// <summary>公开分类选择(顶部频道条预置用):更新芯片选中态并重算可见墙。</summary>
    public void SelectCategory(string category)
    {
        Category = category;
        foreach (var chip in CategoryChips)
        {
            chip.SetSelected(chip.Value == Category);
        }

        ApplyFilters();
    }

    [RelayCommand]
    private void SetGenre(string? genre) => SelectGenre(SelectedGenre == genre ? null : genre);

    /// <summary>公开类型选择(null = 清类型;顶部菜单/频道条用);芯片选中态同步。</summary>
    public void SelectGenre(string? genre)
    {
        SelectedGenre = genre;
        foreach (var chip in GenreChips)
        {
            chip.SetSelected(chip.Name == SelectedGenre);
        }

        ApplyFilters();
    }

    /// <summary>直接设视图模式(菜单「海报墙/列表视图」用):0 书架 / 1 海报 / 2 卡片 / 3 列表。</summary>
    public void SetViewModeIndex(int index) => ViewModeIndex = Math.Clamp(index, 0, ViewModeLabels.Count - 1);

    /// <summary>
    /// 顶部频道预置(原型 8 频道由影院承接):电影/电视剧按分类,动漫/综艺按类型名关键词;
    /// 库里没有对应类型时回全部分类 —— 频道永远是真实数据,不造演示墙。
    /// </summary>
    public void ApplyChannelPreset(string channel)
    {
        switch (channel)
        {
            case "movie":
                SelectCategory(CategoryMovies);
                SelectGenre(null);
                break;
            case "series":
                SelectCategory(CategorySeries);
                SelectGenre(null);
                break;
            case "anime":
            case "variety":
            {
                SelectCategory(CategoryAll);
                string[] keywords = channel == "anime"
                    ? ["动画", "动漫", "anime", "animation"]
                    : ["综艺", "真人秀", "variety", "reality", "talk"];
                var hit = GenreChips.FirstOrDefault(chip =>
                    keywords.Any(k => chip.Name.Contains(k, StringComparison.OrdinalIgnoreCase)));
                SelectGenre(hit?.Name);
                break;
            }
        }
    }

    [RelayCommand]
    private void ApplyFilters() => RebuildVisible();

    /// <summary>详情页收藏开关:剧集收藏整个系列。</summary>
    public void ToggleFavorite(CinemaCardViewModel card)
    {
        var target = !card.Favorite;
        foreach (var episode in card.Episodes)
        {
            _db.SetFavorite(episode.FilePath, target);
        }

        card.SetFavorite(target);
        if (FilterIndex == 4)
        {
            ApplyFilters();
        }
    }

    /// <summary>想看开关(整系列同改;想看分类下取消即从墙上消失)。</summary>
    public void ToggleWant(CinemaCardViewModel card)
    {
        var target = !card.Want;
        foreach (var episode in card.Episodes)
        {
            _db.SetWant(episode.FilePath, target);
        }

        card.SetWant(target);
        StatusLine = Tr.F(target ? Lang.Vm.WantAddedFormat : Lang.Vm.WantRemovedFormat, card.Title);
        if (Category == CategoryWant)
        {
            ApplyFilters();
        }
    }

    /// <summary>个人星级(整系列同分;0 = 清除)。</summary>
    public void SetMyRating(CinemaCardViewModel card, int rating)
    {
        foreach (var episode in card.Episodes)
        {
            _db.SetMyRating(episode.FilePath, rating);
        }

        card.SetMyRating(rating);
        StatusLine = rating == 0
            ? Tr.F(Lang.Vm.RatingClearedFormat, card.Title)
            : Tr.F(Lang.Vm.RatingSetFormat, card.Title, rating);
    }

    // —— 演员作品页:点详情侧栏的头像,列出该演员在本库的全部作品 ——

    /// <summary>演员作品墙(演员覆盖层)。</summary>
    public ObservableCollection<CinemaCardViewModel> ActorWorks { get; } = new();

    [ObservableProperty]
    public partial string ActorName { get; set; } = string.Empty;

    /// <summary>演员覆盖层可见(优先级高于海报墙)。</summary>
    public bool InActorMode => ActorWorks.Count > 0;

    public bool HasActorWorks => ActorWorks.Count > 0;

    /// <summary>打开某演员的作品页(按卡片 Cast 匹配)。</summary>
    public void OpenActor(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        ActorName = name;
        ActorWorks.Clear();
        foreach (var card in Cards.Where(c => c.Cast.Any(a =>
                     string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))))
        {
            ActorWorks.Add(card);
        }

        OnPropertyChanged(nameof(InActorMode));
        OnPropertyChanged(nameof(HasActorWorks));
        StatusLine = ActorWorks.Count > 0
            ? Tr.F(Lang.Vm.ActorStatusFormat, name, ActorWorks.Count)
            : Tr.F(Lang.Vm.ActorNoWorksFormat, name);
    }

    public void CloseActor()
    {
        ActorWorks.Clear();
        OnPropertyChanged(nameof(InActorMode));
        OnPropertyChanged(nameof(HasActorWorks));
    }

    /// <summary>播放窗口关闭后刷新观看状态(重建卡片,保留选中)。</summary>
    public void RefreshProgress()
    {
        var selectedPath = Selected?.Head.FilePath;
        Reload();
        if (selectedPath is not null)
        {
            Selected = Cards.FirstOrDefault(c => c.Head.FilePath == selectedPath);
        }
    }

    /// <summary>
    /// 海报/背景懒加载:内存缓存 → 本地文件(NFO 库约定)→ 网络 → 位图回 UI 线程。
    /// URL 不含 :// 即按本地路径处理。
    /// </summary>
    public void LoadImageAsync(string? url, Action<Bitmap?> done)
    {
        if (string.IsNullOrEmpty(url))
        {
            done(null);
            return;
        }

        if (_imageCache.TryGetValue(url, out var cached))
        {
            done(cached);
            return;
        }

        if (!url.Contains("://"))
        {
            _ = Task.Run(() => File.Exists(url) ? ImageDecoder.Load(url) : null)
                .ContinueWith(t =>
                {
                    var bitmap = t.Result;
                    _imageCache[url] = bitmap;
                    if (bitmap is not null)
                    {
                        AwUi.Post(() => done(bitmap));
                    }
                });
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _posterGate.WaitAsync();
                try
                {
                    var bytes = await _http.GetByteArrayAsync(url);
                    return bytes.Length == 0 ? null : ImageDecoder.Decode(bytes);
                }
                finally
                {
                    _posterGate.Release();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }).ContinueWith(t =>
        {
            var bitmap = t.Result;
            _imageCache[url] = bitmap;
            if (bitmap is not null)
            {
                AwUi.Post(() => done(bitmap));
            }
        });
    }

    public void Reload()
    {
        var movies = _db.GetAll();
        var progressMap = _playback.GetAll();

        Cards.Clear();
        foreach (var group in movies
                     .GroupBy(m => m.IsSeries ? m.SeriesTitle ?? m.Title : null)
                     .OrderBy(g => g.Key, StringComparer.CurrentCulture))
        {
            var card = group.Key is null
                ? new CinemaCardViewModel(group.First(), null, PlayEpisode, SelectCard, ToggleFavorite)
                : new CinemaCardViewModel(group.ToList(), PlayEpisode, SelectCard, ToggleFavorite);
            card.SetProgress(progressMap);
            Cards.Add(card);
        }

        RebuildGenres();
        RebuildContinue(progressMap);
        RebuildVisible();
        TmdbApiKey = _settings.Load().TmdbApiKey ?? string.Empty;
        OnPropertyChanged(nameof(HasCards));
        OnPropertyChanged(nameof(HasContinue));
    }

    private void SelectCard(CinemaCardViewModel card) => Selected = card;

    private void RebuildGenres()
    {
        GenreChips.Clear();
        foreach (var genre in Cards
                     .SelectMany(c => (c.GenresText ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries))
                     .Select(g => g.Trim())
                     .Where(g => g.Length > 0)
                     .GroupBy(g => g)
                     .OrderByDescending(g => g.Count())
                     .Take(12)
                     .Select(g => g.Key))
        {
            GenreChips.Add(new CinemaChipViewModel(genre, genre == SelectedGenre,
                chip => SetGenre(chip.Name)));
        }
    }

    private void RebuildContinue(IReadOnlyDictionary<string, PlaybackPosition> progressMap)
    {
        ContinueWatching.Clear();
        var resumable = Cards
            .Where(c => c.ResumeTarget is not null && c.Resume is not null)
            .Select(c => (
                Card: c,
                At: progressMap.TryGetValue(c.ResumeTarget!.FilePath, out var p) ? p.UpdatedAtMs : 0L))
            .OrderByDescending(x => x.At)
            .Take(12);
        foreach (var (card, _) in resumable)
        {
            ContinueWatching.Add(card);
        }
    }

    private void RebuildVisible()
    {
        var query = SearchText.Trim();
        IEnumerable<CinemaCardViewModel> cards = Cards;

        if (Category == CategoryMovies)
        {
            cards = cards.Where(c => !c.IsSeries);
        }
        else if (Category == CategorySeries)
        {
            cards = cards.Where(c => c.IsSeries);
        }
        else if (Category == CategoryUnmatched)
        {
            cards = cards.Where(c => !c.Matched);
        }
        else if (Category == CategoryBinge)
        {
            // 在看的剧集(看过≥1集且没看完);卡片级的看/没看口径由 CinemaCardViewModel 统一算。
            cards = cards.Where(c => c.IsSeries && c.IsWatching);
        }
        else if (Category == CategoryWant)
        {
            cards = cards.Where(c => c.Want);
        }
        else if (Category == CategoryFootprint)
        {
            // 看过(有观看记录)的影片,按最后观看时间倒序——这是足迹页的口径。
            cards = cards.Where(c => c.LastWatchedAtMs > 0);
        }
        else if (Category == CategoryAll && SearchText.Trim().Length == 0)
        {
            // 全部分类默认不夹带网盘行,网盘在专属分类里看;搜索时放行全库。
            cards = cards.Where(c => !c.IsCloud);
        }

        if (SelectedGenre is { } genre)
        {
            cards = cards.Where(c => (c.GenresText ?? "").Contains(genre));
        }

        if (FilterIndex == 1)
        {
            cards = cards.Where(c => !c.IsWatched && !c.IsWatching);
        }
        else if (FilterIndex == 2)
        {
            cards = cards.Where(c => c.IsWatching);
        }
        else if (FilterIndex == 3)
        {
            cards = cards.Where(c => c.IsWatched);
        }
        else if (FilterIndex == 4)
        {
            cards = cards.Where(c => c.Favorite);
        }
        else if (FilterIndex == 5)
        {
            // 更新流:近 7 天入库的新片/新集。
            var nowMs = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            cards = cards.Where(c => CVideo.Infrastructure.Cinema.CinemaFollow.AddedWithinDays(c.Head.AddedAt, nowMs, 7));
        }

        if (query.Length > 0)
        {
            var q = query.ToLowerInvariant();
            cards = cards.Where(c => c.SearchText.Contains(q));
        }

        cards = Category == CategoryFootprint
            ? cards.OrderByDescending(c => c.LastWatchedAtMs).ThenByDescending(c => c.Head.AddedAt)
            : SortIndex switch
            {
                0 => cards.OrderByDescending(c => c.Head.AddedAt).ThenBy(c => c.Title),
                1 => cards.OrderBy(c => c.Title, StringComparer.CurrentCulture),
                2 => cards.OrderByDescending(c => c.Year ?? 0),
                3 => cards.OrderByDescending(c => c.Rating ?? 0),
                4 => cards.OrderByDescending(c => c.RuntimeMinutes ?? 0),
                _ => cards,
            };

        VisibleCards.Clear();
        foreach (var card in cards)
        {
            VisibleCards.Add(card);
        }

        StatusLine = Tr.F(Lang.Vm.CardsCountFormat, VisibleCards.Count, Cards.Count);
    }
}
