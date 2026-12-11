using System.Collections.ObjectModel;
using CVideo.Content.WebCatalog;
using AwAUI.Graphics;
using AwAUI.Imaging;
using CVideo.Content.Resources;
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

    public ResourceCardViewModel(CmsVodSummary summary, SemaphoreSlim gate, HttpClient http,
        Action<ResourceCardViewModel> openDetail)
    {
        Summary = summary;
        _gate = gate;
        _http = http;
        OpenDetail = openDetail;
    }

    public CmsVodSummary Summary { get; }

    public Action<ResourceCardViewModel> OpenDetail { get; }

    public int Id => Summary.Id;
    public string Name => Summary.Name;
    public string Remarks => Summary.Remarks ?? string.Empty;
    public bool HasRemarks => !string.IsNullOrEmpty(Summary.Remarks);
    public string MetaLine => string.Join(" · ",
        new[] { Summary.CategoryName, Summary.Year }.Where(s => !string.IsNullOrEmpty(s)));

    [ObservableProperty]
    public partial Bitmap? Poster { get; set; }

    /// <summary>由卡片控件在挂到视觉树时调用。</summary>
    public void RequestPoster()
    {
        if (_posterRequested || string.IsNullOrEmpty(Summary.Pic))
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
                    var bytes = await _http.GetByteArrayAsync(Summary.Pic);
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

/// <summary>
/// 网络资源面板:用户添加苹果 CMS 站点 → 分类筛选海报墙 → 搜索 → 详情分集播放;
/// 站点数据不内置,接口实时拉取。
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

    public ObservableCollection<CmsCategory> Categories { get; } = new();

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
    public partial string DetailLine { get; set; } = string.Empty;

    /// <summary>分类 0 = 全部。</summary>
    private int _categoryId;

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
                new CmsClient(source.ApiUrl, _http).GetCategoriesAsync());
            Categories.Clear();
            Categories.Add(new CmsCategory(0, Tr.R(Lang.Vm.ResAllCategories)));
            foreach (var category in categories)
            {
                Categories.Add(category);
            }

            _categoryId = 0;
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
                or System.Net.Sockets.SocketException or InvalidOperationException)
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
                var client = new CmsClient(source.ApiUrl, _http);
                return string.IsNullOrEmpty(query)
                    ? client.GetVodListAsync(Math.Max(1, _page), _categoryId > 0 ? _categoryId : null)
                    : client.SearchAsync(query, Math.Max(1, _page));
            });
            PageIndex = page.Page;
            PageCount = Math.Max(1, page.PageCount);
            Cards.Clear();
            foreach (var item in page.Items)
            {
                Cards.Add(new ResourceCardViewModel(item, _posterGate, _http, OpenDetail));
            }

            StatusLine = Tr.F(Lang.Vm.ResPageStatusFormat, PageIndex, PageCount, page.Total);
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
        if (parameter is CmsCategory category && SelectedSource is not null)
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
            var detail = await WithFailoverAsync(async source =>
            {
                var client = new CmsClient(source.ApiUrl, _http);
                var details = await client.GetDetailAsync([card.Id]);
                if (details.FirstOrDefault() is { } same)
                {
                    return same;
                }

                // 换源后 vod id 不可复用:按名重搜挑同名再取详情。
                var found = await client.SearchAsync(card.Name);
                var match = SourceFailover.PickMatch(found.Items, card.Name);
                if (match is null)
                {
                    throw new InvalidOperationException(Tr.F(Lang.Vm.ResNoSameNameFormat, source.Name));
                }

                var redetails = await client.GetDetailAsync([match.Id]);
                return redetails.FirstOrDefault()
                    ?? throw new InvalidOperationException(Tr.F(Lang.Vm.ResSourceDetailEmptyFormat, source.Name));
            }, card.Name);
            PlayGroups.Clear();
            if (detail is null)
            {
                DetailLine = Tr.R(Lang.Vm.ResDetailEmpty);
                return;
            }

            foreach (var group in detail.PlayGroups.Select(g =>
                         new ResourcePlayGroup(g.Group,
                             g.Item2.Select(e => new ResourceEpisode(e.Title, e.Url)).ToList())))
            {
                PlayGroups.Add(group);
            }

            DetailLine = string.Join(" · ", new[]
            {
                detail.CategoryName, detail.Year, detail.Area,
                detail.Rating > 0 ? $"★{detail.Rating:0.0}" : null, detail.Remarks,
            }.Where(s => !string.IsNullOrEmpty(s)));

            // M33:演员行 + 关注态(详情接口的 vod_actor 逗号分隔)。
            Actors.Clear();
            foreach (var name in detail.Actors
                         .Split([',', '，', '/', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Take(12))
            {
                Actors.Add(new ResourceActorViewModel(name, _db.IsFollowed(name),
                    actor => _ = OpenActorAsync(actor)));
            }

            _db.AddBookmark(SelectedSource.Id, SelectedSource.Name,
                detail.Id, detail.Name, detail.Pic, detail.Remarks);
            RefreshBookmarks();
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
            var seen = new HashSet<int>();
            foreach (var source in _db.GetSources())
            {
                try
                {
                    var client = new CmsClient(source.ApiUrl, _http);
                    var found = await client.SearchAsync(name);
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

    /// <summary>播放一集;由视图转成播放会话。</summary>
    public event EventHandler<(string Title, Uri Url)>? PlayRequested;

    public void PlayEpisode(ResourceEpisode episode)
    {
        var title = SelectedCard is { } card ? $"{card.Name} {episode.Title}" : episode.Title;
        PlayRequested?.Invoke(this, (title, new Uri(episode.Url)));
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

    /// <summary>从外部资源清单 JSON 导入 CMS 接口源;电视源/网页适配器源计数回报。</summary>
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

        var plan = SourcesImportPlanner.Plan(file);
        foreach (var (item, target) in plan.Items)
        {
            switch (target)
            {
                case SourcesImportTarget.CmsApi when item.BaseUrl is not null:
                    // maccms 条目常只有站点根:接口路径在这里补全(lzzy 等)。
                    var apiUrl = SourcesImportPlanner.CmsApiUrl(item);
                    if (apiUrl.Length > 0)
                    {
                        _db.AddSource(item.Name ?? Tr.R(Lang.Vm.ResDefaultSourceName), apiUrl);
                    }

                    break;
                case SourcesImportTarget.WebCatalog when _webCatalogDatabase is not null
                    && item.BaseUrl is not null && CVideo.Content.WebCatalog.WebCatalogProviders.IsSupportedKind(item.Kind):
                    var root = item.BaseUrl.Trim().TrimEnd('/');
                    _webCatalogDatabase.AddWebSource(
                        item.Kind!.ToLowerInvariant(),
                        item.Name ?? root,
                        root,
                        CVideo.Content.WebCatalog.WebCatalogSupport.DefaultUserAgent,
                        root + "/");
                    break;
            }
        }

        ReloadSources();
        var parts = new List<string>();
        if (plan.CmsApiCount > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResCmsImportedFormat, plan.CmsApiCount));
        }

        if (plan.WebCatalogCount > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResWebImportedFormat, plan.WebCatalogCount));
        }

        if (plan.TelevisionCount > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResTvToTvPageFormat, plan.TelevisionCount));
        }

        if (plan.SkippedCount > 0)
        {
            parts.Add(Tr.F(Lang.Vm.ResSkippedFormat, plan.SkippedCount));
        }

        StatusLine = Tr.F(Lang.Vm.CatalogScopeHeadFormat, file.Scope) + (parts.Count > 0 ? string.Join(";", parts) : Tr.R(Lang.Vm.NothingToImport));
    }

    /// <summary>把站点清单导出为 catalogResource 资源清单 JSON。</summary>
    public async Task ExportSourcesFileAsync(string path)
    {
        try
        {
            var items = _db.GetSources()
                .Select(s => SourcesFileCodec.CmsApiItem(s.Name, s.ApiUrl))
                .ToList();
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
                new CmsVodSummary(bookmark.VodId, bookmark.Name, bookmark.Pic, bookmark.Remarks, 0, bookmark.SourceName, null),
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
                new CmsVodSummary(bookmark.VodId, bookmark.Name, bookmark.Pic, bookmark.Remarks, 0, bookmark.SourceName, null),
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
        if (Categories.Count > 0 && Categories[0].Id == 0)
        {
            Categories[0] = new CmsCategory(0, Tr.R(Lang.Vm.ResAllCategories));
        }
    }
}
