using System.Collections.ObjectModel;
using CVideo.Content.WebCatalog;
using AwAUI.Graphics;
using AwAUI.Imaging;
using CVideo.Infrastructure.Interop;
using CVideo.Infrastructure.Resources;
using CVideo.Playback.Engine;
using CVideo.Shell.ViewModels;
using CVideo.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>海报墙卡片:站点条目摘要 + 海报懒加载。</summary>
public partial class ResourceCardViewModel : ObservableObject
{
    private readonly SemaphoreSlim _gate;
    private readonly HttpClient _http;
    private bool _posterRequested;

    public ResourceCardViewModel(WCItem summary, SemaphoreSlim gate, HttpClient http,
        Action<ResourceCardViewModel> openDetail)
    {
        Summary = summary;
        _gate = gate;
        _http = http;
        OpenDetail = openDetail;
    }

    public WCItem Summary { get; }

    public Action<ResourceCardViewModel> OpenDetail { get; }

    public string Id => Summary.Id;
    public string Name => Summary.Title;
    public string Remarks => Summary.Remark ?? string.Empty;
    public bool HasRemarks => !string.IsNullOrEmpty(Summary.Remark);
    public string MetaLine => string.Join(" · ",
        new[] { Summary.CategoryName, Summary.Year }.Where(s => !string.IsNullOrEmpty(s)));

    [ObservableProperty]
    public partial Bitmap? Poster { get; set; }

    partial void OnPosterChanged(Bitmap? value) => OnPropertyChanged(nameof(DetailPoster));

    /// <summary>详情页大图来源(海报位图包装;无海报时 null 走占位)。</summary>
    public AwAUI.UI.ImageSource? DetailPoster =>
        Poster is { } poster ? AwAUI.UI.ImageSource.FromBitmap(poster) : null;

    /// <summary>由卡片控件在挂到视觉树时调用。</summary>
    public void RequestPoster()
    {
        if (_posterRequested || string.IsNullOrEmpty(Summary.CoverUrl))
        {
            return;
        }

        _posterRequested = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await _gate.WaitAsync();
                try
                {
                    var bytes = await _http.GetByteArrayAsync(Summary.CoverUrl);
                    return bytes.Length == 0 ? null : ImageDecoder.Decode(bytes);
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (Exception)
            {
                return null;
            }
        }).ContinueWith(t =>
        {
            if (t.Result is not null)
            {
                AwUi.Post(() => Poster = t.Result);
            }
        });
    }
}

/// <summary>详情页一集。</summary>
public sealed record ResourceEpisode(string Title, string Url);

/// <summary>演员芯片:点名字进作品页;可单独关注。</summary>
public sealed partial class ResourceActorViewModel(string name, bool followed, Action<string> openActor) : ObservableObject
{
    [ObservableProperty]
    public partial bool IsFollowed { get; set; } = followed;

    partial void OnIsFollowedChanged(bool value) => OnPropertyChanged(nameof(FollowGlyph));

    public string Name { get; } = name;

    /// <summary>关注角标(☆ / ♥)。</summary>
    public string FollowGlyph => IsFollowed ? "♥" : "☆";

    [RelayCommand]
    private void Open() => openActor(Name);
}

/// <summary>详情页一条线路。</summary>
public sealed record ResourcePlayGroup(string Name, IReadOnlyList<ResourceEpisode> Episodes);

/// <summary>详情「作品信息」面板一行(键 + 值)。</summary>
public sealed record ResourceInfoRow(string Key, string Value);

/// <summary>
/// 网络资源面板:用户按源清单导入苹果 CMS 站点 → 分类筛选海报墙 → 搜索 → 详情分集播放;
/// 全部经统一接口(IWebCatalogProvider)取数,站点数据不内置。
/// </summary>
public partial class ResourceViewModel : ObservableObject
{
    private readonly ResourceDatabase _db;
    private readonly HttpClient _http = new();
    private readonly SemaphoreSlim _posterGate = new(4, 4);

    /// <summary>网页影视源库(清单导入的 fofo/ikanpp/iyf 落这里,网络影院浏览);可为 null(测试)。</summary>
    private readonly CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase? _webCatalogDatabase;

    public ResourceViewModel(ResourceDatabase database, Func<VideoPlayerSession> playerFactory,
        CVideo.Infrastructure.NetworkCinema.NetworkCinemaDatabase? webCatalogDatabase = null)
    {
        _db = database;
        PlayerFactory = playerFactory;
        _webCatalogDatabase = webCatalogDatabase;
        ReloadSources();
    }

    public Func<VideoPlayerSession> PlayerFactory { get; }

    public ObservableCollection<ResourceSource> Sources { get; } = new();

    public ObservableCollection<ResourceCardViewModel> Cards { get; } = new();

    public ObservableCollection<WCCategory> Categories { get; } = new();

    public ObservableCollection<ResourcePlayGroup> PlayGroups { get; } = new();

    public ObservableCollection<ResourceCardViewModel> Bookmarks { get; } = new();

    [ObservableProperty]
    public partial ResourceSource? SelectedSource { get; set; }

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusLine { get; set; } = Tr.R(Lang.Vm.ResInitStatus);

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial int PageIndex { get; set; } = 1;

    [ObservableProperty]
    public partial int PageCount { get; set; } = 1;

    /// <summary>详情侧栏的当前条目(null = 收起)。</summary>
    [ObservableProperty]
    public partial ResourceCardViewModel? SelectedCard { get; set; }

    /// <summary>详情文本(线路/简介在下面板绑定)。</summary>
    [ObservableProperty]
    public partial string Overview { get; set; } = string.Empty;

    /// <summary>猜你喜欢:同源海报墙中与当前影片不同的前几张。</summary>
    public ObservableCollection<ResourceCardViewModel> GuessCards { get; } = new();
    [ObservableProperty]
    public partial string DetailLine { get; set; } = string.Empty;

    /// <summary>作品信息面板行(类型/年份/地区/评分/备注 + 线路与分集统计)。</summary>
    public IReadOnlyList<ResourceInfoRow> InfoRows { get; private set; } = [];

    /// <summary>分类 0 = 全部。</summary>
    private string? _categoryId;

    private int _page;

    partial void OnSelectedSourceChanged(ResourceSource? value)
    {
        Categories.Clear();
        Cards.Clear();
        SelectedCard = null;
        if (value is null)
        {
            return;
        }

        _ = LoadHomeAsync();
    }

    private async Task LoadHomeAsync()
    {
        if (SelectedSource is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var categories = await WithFailoverAsync(source =>
                new MacCMSCatalogProvider().CategoriesAsync(CmsCatalogSource.Of(source)));
            Categories.Clear();
            Categories.Add(new WCCategory("0", Tr.R(Lang.Vm.ResAllCategories)));
            foreach (var category in categories)
            {
                Categories.Add(category);
            }

            _categoryId = null;
            _page = 1;
            await LoadCardsAsync();
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.ResSiteApiFailedFormat, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 带多源故障转移的调用:首选源打头,失败(网络/超时/该源无此条目)自动换下一源;
    /// 换了源给一条状态提示。全源都挂时抛最后一个错误。
    /// </summary>
    private async Task<T> WithFailoverAsync<T>(Func<ResourceSource, Task<T>> action,
        string? titleForFailover = null)
    {
        var attempts = SourceFailover.Order(Sources.ToList(), SelectedSource);
        Exception? last = null;
        foreach (var source in attempts)
        {
            try
            {
                var result = await action(source);
                if (SelectedSource is { } preferred && source.Id != preferred.Id)
                {
                    StatusLine = Tr.F(Lang.Vm.ResFailoverFormat, preferred.Name, source.Name);
                }

                return result;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                or System.Net.Sockets.SocketException or InvalidOperationException or CatalogHttpException)
            {
                last = ex;
            }
        }

        throw last ?? new InvalidOperationException(Tr.R(Lang.Vm.ResNoSourcesError));
    }

    /// <summary>按分类/页码拉海报墙;搜索模式走 wd。</summary>
    private async Task LoadCardsAsync()
    {
        if (SelectedSource is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var query = SearchText.Trim();
            var page = await WithFailoverAsync(source =>
            {
                var provider = new MacCMSCatalogProvider();
                var web = CmsCatalogSource.Of(source);
                return string.IsNullOrEmpty(query)
                    ? provider.ListAsync(web,
                        string.IsNullOrEmpty(_categoryId) || _categoryId == "0"
                            ? null : new WCCategory(_categoryId, string.Empty),
                        Math.Max(1, _page))
                    : provider.SearchAsync(web, query, Math.Max(1, _page));
            });
            PageIndex = page.Page;
            PageCount = Math.Max(1, page.TotalPages);
            Cards.Clear();
            foreach (var item in page.Items)
            {
                Cards.Add(new ResourceCardViewModel(item, _posterGate, _http, OpenDetail));
            }

            StatusLine = Tr.F(Lang.Vm.ResPageStatusFormat, PageIndex, PageCount, page.TotalCount);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.ResFetchFailedFormat, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectCategory(object? parameter)
    {
        if (parameter is WCCategory category && SelectedSource is not null)
        {
            _categoryId = category.Id;
            SearchText = string.Empty;
            _page = 1;
            _ = LoadCardsAsync();
        }
    }

    [RelayCommand]
    private Task SearchAsync()
    {
        _page = 1;
        return LoadCardsAsync();
    }

    [RelayCommand]
    private Task NextPageAsync()
    {
        if (_page < PageCount)
        {
            _page++;
            return LoadCardsAsync();
        }

        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task PrevPageAsync()
    {
        if (_page > 1)
        {
            _page--;
            return LoadCardsAsync();
        }

        return Task.CompletedTask;
    }

    /// <summary>进入详情:拉全量字段与分集。</summary>
    private async void OpenDetail(ResourceCardViewModel card)
    {
        if (SelectedSource is null)
        {
            return;
        }

        SelectedCard = card;
        IsBusy = true;
        try
        {
            // 先清掉上一次的详情:拉取失败或为空时不残留旧数据。
            PlayGroups.Clear();
            Actors.Clear();
            GuessCards.Clear();
            Overview = string.Empty;
            InfoRows = [];
            OnPropertyChanged(nameof(InfoRows));
            card.RequestPoster();
            var detail = await WithFailoverAsync(async source =>
            {
                var provider = new MacCMSCatalogProvider();
                var web = CmsCatalogSource.Of(source);
                try
                {
                    return await provider.DetailAsync(web, card.Id);
                }
                catch (CatalogNotFoundException)
                {
                    // 换源后 id 不可复用:按名重搜挑同名再取详情。
                    var found = await provider.SearchAsync(web, card.Name, 1);
                    var match = SourceFailover.PickMatch(found.Items, card.Name)
                        ?? throw new InvalidOperationException(Tr.F(Lang.Vm.ResNoSameNameFormat, source.Name));
                    return await provider.DetailAsync(web, match.Id);
                }
            }, card.Name);
            if (detail is null)
            {
                DetailLine = Tr.R(Lang.Vm.ResDetailEmpty);
                return;
            }

            foreach (var line in detail.AllLines)
            {
                PlayGroups.Add(new ResourcePlayGroup(line.Name,
                    line.Episodes.Select(e => new ResourceEpisode(e.Title, e.PageUrl)).ToList()));
            }

            var meta = detail.Meta;
            DetailLine = string.Join(" · ", new[]
            {
                meta?.CategoryName, meta?.Year, meta?.Area,
                meta is { Rating: > 0 } ? $"★{meta.Rating:0.0}" : null, detail.Item.Remark,
            }.Where(s => !string.IsNullOrEmpty(s)));

            Overview = meta?.Overview is { Length: > 0 } o ? CleanOverview(o) : string.Empty;
            foreach (var cand in Cards.Where(c => c.Id != detail.Item.Id).Take(6))
            {
                GuessCards.Add(cand);
            }

            InfoRows = BuildInfoRows(meta, detail.Item.Remark);
            OnPropertyChanged(nameof(InfoRows));

            // M33:演员行 + 关注态(详情接口的 vod_actor 逗号分隔)。
            foreach (var name in (meta?.Actors ?? string.Empty)
                         .Split([',', '，', '/', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Take(12))
            {
                Actors.Add(new ResourceActorViewModel(name, _db.IsFollowed(name),
                    actor => _ = OpenActorAsync(actor)));
            }

            if (int.TryParse(detail.Item.Id, out var vodId))
            {
                _db.AddBookmark(SelectedSource.Id, SelectedSource.Name,
                    vodId, detail.Item.Title, detail.Item.CoverUrl, detail.Item.Remark);
                RefreshBookmarks();
            }
        }
        catch (Exception ex)
        {
            DetailLine = Tr.F(Lang.Vm.ResDetailFailedFormat, ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void CloseDetail() => SelectedCard = null;

    /// <summary>立即播放:第一条线路的第一集。</summary>
    [RelayCommand]
    private void PlayFirst()
    {
        var episode = PlayGroups.FirstOrDefault()?.Episodes.FirstOrDefault();
        if (episode is not null)
        {
            PlayEpisode(episode);
        }
    }

    /// <summary>详情简介清洗:去 HTML 标签,还原常见实体,折叠空白。</summary>
    private static string CleanOverview(string raw)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(raw, "<[^>]+>", "");
        text = text.Replace("&nbsp;", " ").Replace("&amp;", "&")
            .Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&#39;", "'");
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s{2,}", " ").Trim();
    }

    /// <summary>作品信息面板行:类型/年份/地区/评分/备注 + 线路与分集统计。</summary>
    private List<ResourceInfoRow> BuildInfoRows(WCMeta? meta, string? remark)
    {
        var rows = new List<ResourceInfoRow>();
        void Add(string key, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                rows.Add(new ResourceInfoRow(key, value));
            }
        }

        if (meta is { } m)
        {
            Add(Tr.R(Lang.Vm.ResInfoCategory), m.CategoryName);
            Add(Tr.R(Lang.Vm.ResInfoYear), m.Year);
            Add(Tr.R(Lang.Vm.ResInfoArea), m.Area);
            if (m is { Rating: > 0 } rated)
            {
                rows.Add(new ResourceInfoRow(Tr.R(Lang.Vm.ResInfoRating), $"★{rated.Rating:0.0}"));
            }
        }

        Add(Tr.R(Lang.Vm.ResInfoRemark), remark);
        rows.Add(new ResourceInfoRow(Tr.R(Lang.Vm.ResInfoLines), PlayGroups.Count.ToString()));
        rows.Add(new ResourceInfoRow(Tr.R(Lang.Vm.ResInfoEpisodes),
            PlayGroups.Sum(static group => group.Episodes.Count).ToString()));
        return rows;
    }

    // —— 演员作品页与关注(M33):详情侧栏点演员 → 跨源搜其作品;关注列表可回看 ——

    /// <summary>当前详情的演员(头像芯片,可点进作品页)。</summary>
    public ObservableCollection<ResourceActorViewModel> Actors { get; } = new();

    /// <summary>演员作品页的结果墙。</summary>
    public ObservableCollection<ResourceCardViewModel> ActorResults { get; } = new();

    /// <summary>关注的演员(顶部入口)。</summary>
    public ObservableCollection<ResourceActorViewModel> Follows { get; } = new();

    [ObservableProperty]
    public partial string ActorName { get; set; } = string.Empty;

    /// <summary>演员作品页可见(优先于海报墙)。</summary>
    public bool InActorMode => ActorResults.Count > 0;

    public bool HasFollows => Follows.Count > 0;

    /// <summary>打开某演员的作品页:逐启用源 wd 搜索,按名重合并在结果墙。</summary>
    public async Task OpenActorAsync(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        ActorName = name;
        ActorResults.Clear();
        IsBusy = true;
        try
        {
            var seen = new HashSet<string>();
            foreach (var source in _db.GetSources())
            {
                try
                {
                    var provider = new MacCMSCatalogProvider();
                    var found = await provider.SearchAsync(CmsCatalogSource.Of(source), name, 1);
                    foreach (var summary in found.Items)
                    {
                        if (seen.Add(summary.Id))
                        {
                            ActorResults.Add(new ResourceCardViewModel(summary, _posterGate, _http,
                                card => OpenDetail(card)));
                        }
                    }
                }
                catch (Exception)
                {
                    // 单源失败不拦整体。
                }
            }

            OnPropertyChanged(nameof(InActorMode));
            StatusLine = ActorResults.Count > 0
                ? Tr.F(Lang.Vm.ResActorResultsFormat, name, ActorResults.Count)
                : Tr.F(Lang.Vm.ResActorNoResultsFormat, name);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void CloseActor()
    {
        ActorResults.Clear();
        OnPropertyChanged(nameof(InActorMode));
    }

    /// <summary>关注/取关(详情侧栏按钮作用于第一位主演,演员芯片上单独关注各自)。</summary>
    [RelayCommand]
    private void ToggleFollowActor()
    {
        if (Actors.Count == 0)
        {
            return;
        }

        ToggleActorFollow(Actors[0].Name);
    }

    /// <summary>按名字切换关注(演员芯片与详情按钮共用);刷新关注列表。</summary>
    public void ToggleActorFollow(string name)
    {
        var target = !_db.IsFollowed(name);
        _db.SetFollow(name, target);
        var chip = Actors.FirstOrDefault(a => a.Name == name);
        if (chip is not null)
        {
            chip.IsFollowed = target;
        }

        RefreshFollows();
        StatusLine = Tr.F(target ? Lang.Vm.ResFollowedFormat : Lang.Vm.ResUnfollowedFormat, name);
    }

    /// <summary>顶部「关注」入口:刷新关注列表并显示。</summary>
    [RelayCommand]
    private void ShowFollows()
    {
        RefreshFollows();
        if (Follows.Count > 0)
        {
            StatusLine = Tr.F(Lang.Vm.ResFollowsCountHint, Follows.Count);
        }
        else
        {
            StatusLine = Tr.R(Lang.Vm.ResNoFollowsHint);
        }
    }

    private void RefreshFollows()
    {
        Follows.Clear();
        foreach (var (name, _) in _db.GetFollows())
        {
            Follows.Add(new ResourceActorViewModel(name, true, actor => _ = OpenActorAsync(actor)));
        }

        OnPropertyChanged(nameof(HasFollows));
    }

    /// <summary>播放一集;由视图转成播放会话。附带当前线路完整选集(独立播放窗右栏)。</summary>
    public event EventHandler<(string Title, Uri Url, IReadOnlyList<ResourceEpisode> Playlist, ResourceEpisode Active)>? PlayRequested;

    public void PlayEpisode(ResourceEpisode episode)
    {
        // 只带当前线路(跨线路集名重复);找不到所属线路(详情刚清空)时退化为单集。
        var group = PlayGroups.FirstOrDefault(g => g.Episodes.Contains(episode)) ?? PlayGroups.FirstOrDefault();
        var playlist = group?.Episodes ?? new[] { episode };
        var title = SelectedCard is { } card ? $"{card.Name} {episode.Title}" : episode.Title;
        PlayRequested?.Invoke(this, (title, new Uri(episode.Url), playlist, episode));
    }

    /// <summary>下载队列(壳层注入;CMS 站点分集是直链可离线)。</summary>
    public CVideo.Infrastructure.Downloads.DownloadService? Downloads { get; set; }

    /// <summary>内嵌播放层入口(壳层注入):模块自建会话后送进主窗播放,不再弹独立窗。</summary>
    public Action<PlayerViewModel>? OpenPlayer { get; set; }

    /// <summary>下载一集:入下载队列串行落盘;队列不在(没开库)时提示。</summary>
    public void DownloadEpisode(ResourceEpisode episode)
    {
        if (Downloads is not { } downloads)
        {
            StatusLine = Tr.R(Lang.Vm.ResDownloadUnavailable);
            return;
        }

        var title = SelectedCard is { } card ? $"{card.Name} · {episode.Title}" : episode.Title;
        downloads.Enqueue(title, episode.Url);
        StatusLine = Tr.F(Lang.Vm.ResDownloadQueued, title);
    }

    [RelayCommand]
    private void SaveSource()
    {
        if (string.IsNullOrWhiteSpace(NewName) || string.IsNullOrWhiteSpace(NewUrl))
        {
            StatusLine = Tr.R(Lang.Vm.ResNameUrlRequired);
            return;
        }

        _db.AddSource(NewName.Trim(), NewUrl.Trim());
        ReloadSources();
        StatusLine = Tr.F(Lang.Vm.ResSiteAddedFormat, NewName);
    }

    [RelayCommand]
    private void DeleteSource()
    {
        if (SelectedSource is null)
        {
            return;
        }

        _db.DeleteSource(SelectedSource.Id);
        ReloadSources();
        StatusLine = Tr.R(Lang.Vm.ResSiteDeleted);
    }

    /// <summary>从源清单 JSON 导入 CMS 接口源与网页适配器源;电视源提示到电视页导入。</summary>
    public async Task ImportSourcesFileAsync(string path)
    {
        // 按钮处理器是 async void:任何异常逃逸都会整库崩溃(SIGABRT),统一在这里落状态栏。
        try
        {
            await ImportSourcesFileCoreAsync(path);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.CatalogImportFailedFormat, ex.Message);
        }
    }

    private async Task ImportSourcesFileCoreAsync(string path)
    {
        var file = SourcesFileCodec.Parse(await File.ReadAllTextAsync(path));
        if (file is null)
        {
            StatusLine = Tr.R(Lang.Vm.NotSourcesFile);
            return;
        }

        var result = await SourcesImportService.ImportAsync(file, _db, _webCatalogDatabase, null, _http,
            defaultCmsName: Tr.R(Lang.Vm.ResDefaultSourceName));
        ReloadSources();

        var parts = new List<string>();
        if (result.CmsAdded > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResCmsImportedFormat, result.CmsAdded));
        }

        if (result.WebAdded > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResWebImportedFormat, result.WebAdded));
        }

        var alreadyPresent = result.CmsAlreadyPresent + result.WebAlreadyPresent;
        if (alreadyPresent > 0)
        {
            parts.Add(Tr.F(Lang.Vm.CatalogAlreadyPresentFormat, alreadyPresent));
        }

        if (result.TvDeferred > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResTvToTvPageFormat, result.TvDeferred));
        }

        if (result.Unsupported > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResSkippedFormat, result.Unsupported));
        }

        StatusLine = Tr.F(Lang.Vm.CatalogScopeHeadFormat, file.Scope)
            + (parts.Count > 0 ? string.Join(";", parts) : Tr.R(Lang.Vm.NothingToImport));
    }

    /// <summary>把站点清单(CMS 接口源 + 网页适配器源)导出为 catalogResource 源清单 JSON。</summary>
    public async Task ExportSourcesFileAsync(string path)
    {
        try
        {
            var items = _db.GetSources()
                .Select(s => SourcesFileCodec.CmsApiItem(s.Name, s.ApiUrl))
                .ToList();
            if (_webCatalogDatabase is { } webCatalog)
            {
                items.AddRange(webCatalog.GetWebSources()
                    .Select(s => SourcesFileCodec.WebCatalogItem(s.Kind, s.Name, s.BaseUrl, s.UserAgent, s.Referer)));
            }

            await File.WriteAllTextAsync(path, SourcesFileCodec.Build(ExternalSourcesFile.ScopeResource, items, DateTime.UtcNow.ToString("O")));
            StatusLine = Tr.F(Lang.Vm.ResExportedFormat, items.Count);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.CatalogExportFailedFormat, ex.Message);
        }
    }

    [RelayCommand]
    private void ShowBookmarks()
    {
        Cards.Clear();
        foreach (var bookmark in _db.GetBookmarks())
        {
            Cards.Add(new ResourceCardViewModel(
                new WCItem(bookmark.VodId.ToString(), bookmark.Name, bookmark.Pic ?? "",
                    bookmark.Remarks ?? "", CategoryName: bookmark.SourceName),
                _posterGate, _http, OpenDetail));
        }

        StatusLine = Tr.F(Lang.Vm.ResWatchLaterFormat, Cards.Count);
    }

    private void RefreshBookmarks()
    {
        Bookmarks.Clear();
        foreach (var bookmark in _db.GetBookmarks(40))
        {
            Bookmarks.Add(new ResourceCardViewModel(
                new WCItem(bookmark.VodId.ToString(), bookmark.Name, bookmark.Pic ?? "",
                    bookmark.Remarks ?? "", CategoryName: bookmark.SourceName),
                _posterGate, _http, OpenDetail));
        }
    }

    public void ReloadSources()
    {
        Sources.Clear();
        foreach (var source in _db.GetSources())
        {
            Sources.Add(source);
        }

        SelectedSource = Sources.FirstOrDefault();
        RefreshBookmarks();
    }

    /// <summary>
    /// 语言切换:站点/条目/多数分类为远端数据名(不译);仅重译本地生成的「全部」分类芯片(Id == 0)。
    /// 状态行与报错属瞬态消息,随下次操作自然更新。
    /// </summary>
    public void RefreshLocalized()
    {
        if (Categories.Count > 0 && Categories[0].Id == "0")
        {
            Categories[0] = new WCCategory("0", Tr.R(Lang.Vm.ResAllCategories));
        }
    }
}
