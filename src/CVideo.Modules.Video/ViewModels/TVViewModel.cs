using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using AwAUI.Graphics;
using AwAUI.Media;
using AwAUI.Imaging;
using CVideo.Content.Iptv;
using CVideo.Infrastructure.Interop;
using CVideo.Infrastructure.TV;
using CVideo.Playback;
using CVideo.Playback.AwMedia;
using CVideo.Playback.Engine;
using CVideo.Playback.Ffmpeg;
using CVideo.Playback.TvClip;
using CVideo.Shell;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>电视直播面板:分组频道墙、收藏/最近、数字键切台、节目单与回看、30 秒片段录制。</summary>
public partial class TVViewModel : ObservableObject
{
    private readonly TVDatabase _db;
    private readonly TvLogoCache _logoCache;
    private readonly System.Net.Http.HttpClient _logoHttp = new();
    private readonly SemaphoreSlim _logoGate = new(4, 4);
    private readonly Action<string, string> _playFile;
    private readonly Action<string, string, IReadOnlyList<string>?>? _playLive;
    private readonly Func<VideoPlayerSession>? _multiviewFactory;
    private readonly ConcurrentDictionary<string, Bitmap?> _logoMemory = new();
    private readonly List<TVChannelItemViewModel> _allItems = [];
    private IDisposable? _digitTimer;
    private IDisposable? _reminderTimer;
    private IDisposable? _bannerTimer;
    private CancellationTokenSource? _recordCts;

    public TVViewModel(TVDatabase database, Func<VideoPlayerSession> playerFactory,
        Action<string, string> playFile,
        Action<string, string, IReadOnlyList<string>?>? playLive = null,
        Func<VideoPlayerSession>? multiviewFactory = null)
    {
        _db = database;
        PlayerFactory = playerFactory;
        _playFile = playFile;
        _playLive = playLive;
        _multiviewFactory = multiviewFactory;
        _logoCache = new TvLogoCache(
            Path.Combine(Path.GetDirectoryName(database.DbPath) ?? ".", "Logos"));
        ReloadPlaylists();
        RefreshReminders();
        StartReminderWatch();
    }

    public Func<VideoPlayerSession> PlayerFactory { get; }

    /// <summary>悬浮预览用轻会话工厂(独立核心,不与主播放互抢);可能为 null(测试)。</summary>
    public Func<VideoPlayerSession>? PreviewFactory => _multiviewFactory;

    public ObservableCollection<TVPlaylist> Playlists { get; } = new();

    public ObservableCollection<TVChannelItemViewModel> ChannelItems { get; } = new();

    public ObservableCollection<CinemaChipViewModel> GroupChips { get; } = new();

    /// <summary>分组芯片托盘可见:空列表时隐藏,避免渲染一个空胶囊白块。</summary>
    public bool HasGroupChips => GroupChips.Count > 0;

    [ObservableProperty]
    public partial TVPlaylist? SelectedPlaylist { get; set; }

    [ObservableProperty]
    public partial TVChannelItemViewModel? SelectedItem { get; set; }

    [ObservableProperty]
    public partial Bitmap? SelectedLogo { get; private set; }

    [ObservableProperty]
    public partial string StatusLine { get; set; } = Tr.R(Lang.Vm.TvInitStatus);

    /// <summary>内嵌播放中(面板内视频区可见)。</summary>
    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    /// <summary>当前内嵌播放的频道名。</summary>
    [ObservableProperty]
    public partial string PlayingTitle { get; set; } = string.Empty;

    /// <summary>系统全屏播放中(双击画面切换,Esc 同效)。</summary>
    [ObservableProperty]
    public partial bool IsFullscreen { get; set; }

    /// <summary>面板中央提示(等待/异常/起播,2.6 秒自动消失);StatusLine 每次写入都会触达这里。</summary>
    [ObservableProperty]
    public partial string NoticeToast { get; set; } = string.Empty;

    private IDisposable? _toastTimer;

    public bool HasNoticeToast => NoticeToast.Length > 0;

    partial void OnNoticeToastChanged(string value) => OnPropertyChanged(nameof(HasNoticeToast));

    /// <summary>所有状态文案(等待/异常/计数)写 StatusLine 时同步弹中央提示。</summary>
    partial void OnStatusLineChanged(string value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            ShowNotice(value);
        }
    }

    /// <summary>画面中央显示提示 2.6 秒后自动消失。</summary>
    public void ShowNotice(string message)
    {
        NoticeToast = message;
        _toastTimer?.Dispose();
        _toastTimer = AwUi.Schedule(TimeSpan.FromMilliseconds(2600), () =>
        {
            NoticeToast = string.Empty;
            _toastTimer?.Dispose();
            _toastTimer = null;
        });
    }

    /// <summary>内嵌播放的信号中断提示(空 = 正常);libvlc 报错时显示在画面上而非纯黑屏。</summary>
    [ObservableProperty]
    public partial string PlayError { get; set; } = string.Empty;

    public bool HasPlayError => PlayError.Length > 0;

    partial void OnPlayErrorChanged(string value) => OnPropertyChanged(nameof(HasPlayError));

    [ObservableProperty]
    public partial string ImportUrl { get; set; } = string.Empty;

    /// <summary>手动 EPG(XMLTV)地址;留空用列表自带的。</summary>
    [ObservableProperty]
    public partial string EpgOverride { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NowLine { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NextLine { get; set; } = string.Empty;

    [ObservableProperty]
    public partial TVProgram? NowProgram { get; set; }

    [ObservableProperty]
    public partial TVProgram? NextProgram { get; set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilterLabel))]
    public partial int FilterIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    [NotifyPropertyChangedFor(nameof(ViewModeLabel))]
    public partial int ViewModeIndex { get; set; }

    [ObservableProperty]
    public partial string DigitBuffer { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsRecording { get; private set; }

    public bool IsListView => ViewModeIndex == 1;
    public string FilterLabel => FilterLabels[FilterIndex];
    public string ViewModeLabel => ViewModeLabels[ViewModeIndex];
    public IReadOnlyList<string> FilterLabels => [Tr.R(Lang.Vm.TvFilterAll), Tr.R(Lang.Vm.TvFilterFavorites), Tr.R(Lang.Vm.TvFilterRecent)];
    public IReadOnlyList<string> ViewModeLabels => [Tr.R(Lang.Vm.TvViewCards), Tr.R(Lang.Vm.TvViewList)];

    /// <summary>双击/回车频道请求播放;由视图转成播放会话。</summary>
    public event EventHandler<TVChannel>? PlayRequested;

    partial void OnSelectedPlaylistChanged(TVPlaylist? value)
    {
        LoadChannels();
        // 列表自带 EPG 且频道还没有节目单时自动挂一次(手动地址仍优先,走「刷新节目单」)。
        if (value is not null && EpgOverride.Trim().Length == 0
            && !string.IsNullOrEmpty(value.EpgUrl))
        {
            _ = RefreshEpgCommand.ExecuteAsync(null);
        }
    }

    partial void OnSelectedItemChanged(TVChannelItemViewModel? value)
    {
        if (_flaggedSelected is not null)
        {
            _flaggedSelected.IsSelected = false;
            _flaggedSelected = null;
        }

        if (value is not null)
        {
            value.IsSelected = true;
            _flaggedSelected = value;
        }

        SelectedLogo = value?.Logo;
        RefreshNowNext();
    }

    private TVChannelItemViewModel? _flaggedSelected;

    /// <summary>播放列表 → 频道卡(带节目单提示) → 分组芯片 → 墙。</summary>
    private void LoadChannels()
    {
        _allItems.Clear();
        _logoMemory.Clear();
        ChannelItems.Clear();
        var playlist = SelectedPlaylist;
        if (playlist is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvInitStatus);
            return;
        }

        var channels = _db.GetChannels(playlist.Id);
        var nowMap = _db.GetNowPrograms(playlist.Id, DateTimeOffset.Now.ToUnixTimeMilliseconds());
        var number = 0;
        foreach (var channel in channels)
        {
            number++;
            nowMap.TryGetValue(channel.Id, out var program);
            _allItems.Add(new TVChannelItemViewModel(channel, number, FormatNowText(program)));
        }

        RebuildGroups(channels);
        RebuildWall();
        StatusLine = Tr.F(Lang.Vm.TvPlaylistStatusFormat, playlist.Name, channels.Count);
        SelectedItem = ChannelItems.FirstOrDefault();
    }

    private static string FormatNowText(TVProgram? program) => program is not null
        ? Tr.F(Lang.Vm.TvPlayingNowFormat, HHmm(program.StartMs), program.Title)
        : Tr.R(Lang.Vm.TvNoSchedule);

    private void RebuildGroups(IReadOnlyList<TVChannel> channels, string? selectedValue = null)
    {
        GroupChips.Clear();
        var allChip = new CinemaChipViewModel(Tr.R(Lang.Vm.TvGroupAll), true, chip => SelectGroup(chip), string.Empty);
        GroupChips.Add(allChip);
        OnPropertyChanged(nameof(HasGroupChips));

        if (DimensionIndex == 1)
        {
            // 地区维度:按 group-title + 频道名关键词归进地区组。
            foreach (var region in CVideo.Content.Iptv.RegionClassifier.Regions)
            {
                var count = channels.Count(c =>
                    CVideo.Content.Iptv.RegionClassifier.Classify(c.GroupTitle, c.Name) == region);
                if (count > 0)
                {
                    GroupChips.Add(new CinemaChipViewModel($"{region} {count}", false,
                        chip => SelectGroup(chip), $"r:{region}"));
                }
            }

            var others = channels.Count(c => CVideo.Content.Iptv.RegionClassifier.Classify(c.GroupTitle, c.Name) is null);
            if (others > 0)
            {
                GroupChips.Add(new CinemaChipViewModel(Tr.F(Lang.Vm.TvRegionOthersFormat, others), false,
                    chip => SelectGroup(chip), "r:其他"));
            }
        }
        else
        {
            foreach (var group in channels
                         .Select(c => c.GroupTitle?.Trim())
                         .Where(g => !string.IsNullOrEmpty(g))
                         .GroupBy(g => g!)
                         .OrderByDescending(g => g.Count())
                         .Take(24))
            {
                GroupChips.Add(new CinemaChipViewModel(
                    $"{group.Key} {group.Count()}", false, chip => SelectGroup(chip), $"g:{group.Key}"));
            }
        }

        if (!string.IsNullOrEmpty(selectedValue)
            && GroupChips.FirstOrDefault(c => c.Value == selectedValue) is { } restored)
        {
            allChip.SetSelected(false);
            restored.SetSelected(true);
            _selectedGroupChip = restored;
        }
        else
        {
            _selectedGroupChip = null;
        }
    }

    /// <summary>分组维度循环:按分组 → 按地区 → 按分组(重建芯片与墙面)。</summary>
    [RelayCommand]
    public void CycleDimension()
    {
        DimensionIndex = (DimensionIndex + 1) % DimensionLabels.Count;
        _selectedGroupChip = null;
        RebuildGroups(_allItems.Select(i => i.Channel).ToList());
        RebuildWall();
        RefreshDimensionLabel();
    }

    public IReadOnlyList<string> DimensionLabels => [Tr.R(Lang.Vm.TvDimensionByGroup), Tr.R(Lang.Vm.TvDimensionByRegion)];

    public string DimensionLabel => DimensionLabels[DimensionIndex];

    private void RefreshFilterLabel()
    {
        OnPropertyChanged(nameof(FilterLabels));
        OnPropertyChanged(nameof(FilterLabel));
    }

    private void RefreshViewModeLabel()
    {
        OnPropertyChanged(nameof(ViewModeLabels));
        OnPropertyChanged(nameof(ViewModeLabel));
    }

    private void RefreshDimensionLabel()
    {
        OnPropertyChanged(nameof(DimensionLabels));
        OnPropertyChanged(nameof(DimensionLabel));
    }

    /// <summary>语言切换:刷新筛选/视图/维度标签、分组芯片、频道卡节目与角标文案,并重建频道墙与计数提示行。</summary>
    public void RefreshLocalized()
    {
        RefreshFilterLabel();
        RefreshViewModeLabel();
        RefreshDimensionLabel();

        // ChannelItems 复用 _allItems 实例,逐卡重算 NowText 并通知 BadgeText/Favorite 刷新。
        if (_allItems.Count > 0)
        {
            var nowMap = SelectedPlaylist is { } playlist
                ? _db.GetNowPrograms(playlist.Id, DateTimeOffset.Now.ToUnixTimeMilliseconds())
                : null;
            foreach (var item in _allItems)
            {
                TVProgram? program = null;
                nowMap?.TryGetValue(item.Id, out program);
                item.SetNow(FormatNowText(program));
                item.RefreshLocalizedTexts();
            }

            RebuildGroups(_allItems.Select(i => i.Channel).ToList(), _selectedGroupChip?.Value);
        }

        RebuildWall();
        RefreshNowNext();
        OnPropertyChanged(nameof(ChannelCountLine));
        OnPropertyChanged(nameof(HelpLine));
    }

    [ObservableProperty]
    public partial int DimensionIndex { get; set; }

    private CinemaChipViewModel? _selectedGroupChip;

    private void SelectGroup(CinemaChipViewModel chip)
    {
        _selectedGroupChip = chip == _selectedGroupChip ? null : chip;
        foreach (var other in GroupChips)
        {
            other.SetSelected(other == _selectedGroupChip);
        }

        RebuildWall();
    }

    /// <summary>分组 + 全部/收藏/最近 + 搜索 → 墙面。</summary>
    [RelayCommand]
    private void RebuildWall()
    {
        var playlist = SelectedPlaylist;
        var query = SearchText.Trim();
        IEnumerable<TVChannelItemViewModel> items = _allItems;

        if (_selectedGroupChip is { Value.Length: > 0 } group)
        {
            // 芯片值带维度前缀:g:分组名 / r:地区名(其他=分类不了的)。
            if (group.Value.StartsWith("r:", StringComparison.Ordinal))
            {
                var region = group.Value[2..];
                items = region == "其他"
                    ? items.Where(i => CVideo.Content.Iptv.RegionClassifier.Classify(i.GroupTitle, i.Name) is null)
                    : items.Where(i => CVideo.Content.Iptv.RegionClassifier.Classify(i.GroupTitle, i.Name) == region);
            }
            else
            {
                items = items.Where(i => i.GroupTitle == group.Value[2..]);
            }
        }

        if (playlist is not null)
        {
            if (FilterIndex == 1)
            {
                var ids = _db.GetFavorites(playlist.Id).Select(c => c.Id).ToHashSet();
                items = items.Where(i => ids.Contains(i.Id));
            }
            else if (FilterIndex == 2)
            {
                var ids = _db.GetRecent(playlist.Id).Select(c => c.Id).ToHashSet();
                items = items.Where(i => ids.Contains(i.Id));
            }
        }

        if (query.Length > 0)
        {
            var q = query.ToLowerInvariant();
            items = items.Where(i =>
                i.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (i.GroupTitle?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || i.NowText.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        ChannelItems.Clear();
        foreach (var item in items)
        {
            ChannelItems.Add(item);
        }

        OnPropertyChanged(nameof(ChannelCountLine));
        OnPropertyChanged(nameof(HelpLine));
        if (SelectedItem is not null && !ChannelItems.Contains(SelectedItem))
        {
            SelectedItem = ChannelItems.FirstOrDefault();
        }
    }

    public string ChannelCountLine => Tr.F(Lang.Vm.TvChannelCountStatusFormat, ChannelItems.Count, _allItems.Count);

/// <summary>底部操作提示行(本地化;跟随频道计数刷新)。</summary>
public string HelpLine => ChannelCountLine + Tr.R(Lang.Vm.HelpSuffix);

    [RelayCommand]
    private void CycleFilter()
    {
        FilterIndex = (FilterIndex + 1) % FilterLabels.Count;
        RebuildWall();
    }

    [RelayCommand]
    private void CycleViewMode()
    {
        ViewModeIndex = (ViewModeIndex + 1) % ViewModeLabels.Count;
    }

    /// <summary>数字键切台:连输在 1.2 秒窗口内累积,超时按已输数字定位。</summary>
    public void AppendDigit(char digit)
    {
        DigitBuffer += digit;
        if (DigitBuffer.Length > 4)
        {
            DigitBuffer = digit.ToString();
        }

        _digitTimer?.Dispose();
        _digitTimer = AwUi.Schedule(TimeSpan.FromMilliseconds(1200), () =>
        {
            _digitTimer?.Dispose();
            _digitTimer = null;
            JumpToNumber(DigitBuffer);
            DigitBuffer = string.Empty;
        });

        // 已经有精确命中就直接切,不等超时。
        JumpToNumber(DigitBuffer, exactOnly: true);
    }

    private void JumpToNumber(string number, bool exactOnly = false)
    {
        if (!int.TryParse(number, out var target) || target <= 0)
        {
            return;
        }

        var hit = exactOnly
            ? ChannelItems.FirstOrDefault(i => i.Number == target)
            : ChannelItems.FirstOrDefault(i => i.Number == target)
              ?? ChannelItems.FirstOrDefault(i => i.Number.ToString().StartsWith(number));
        if (hit is not null)
        {
            SelectedItem = hit;
        }
    }

    /// <summary>↑↓ 换台。</summary>
    [RelayCommand]
    private void CycleChannel(int direction)
    {
        if (ChannelItems.Count == 0)
        {
            return;
        }

        var index = SelectedItem is null ? -1 : ChannelItems.IndexOf(SelectedItem);
        var next = Math.Clamp(index + direction, 0, ChannelItems.Count - 1);
        SelectedItem = ChannelItems[next];
    }

    [RelayCommand]
    private void ToggleFavorite()
    {
        if (SelectedItem is not { } item)
        {
            return;
        }

        var target = !item.Favorite;
        _db.SetFavorite(item.Id, target);
        var fresh = _db.GetChannels(SelectedPlaylist!.Id).First(c => c.Id == item.Id);
        var index = _allItems.FindIndex(i => i.Id == item.Id);
        if (index >= 0)
        {
            _allItems[index] = new TVChannelItemViewModel(fresh, item.Number, item.NowText);
            if (SelectedItem == item)
            {
                SelectedItem = _allItems[index];
            }
        }

        if (FilterIndex == 1)
        {
            RebuildWall();
        }

        StatusLine = Tr.F(target ? Lang.Vm.TvFavAddedFormat : Lang.Vm.TvFavRemovedFormat, item.Name);
    }

    public void TouchRecent(TVChannel channel)
    {
        _db.TouchRecent(channel.Id);
    }

    // —— 台标 ——

    /// <summary>卡片台标懒加载:内存 → 磁盘缓存 → 网络;结果回填到条目。</summary>
    public void LoadLogoFor(TVChannelItemViewModel item)
    {
        var url = item.LogoUrl;
        if (string.IsNullOrEmpty(url))
        {
            return;
        }

        if (_logoMemory.TryGetValue(url, out var cached))
        {
            item.SetLogo(cached);
            if (item == SelectedItem)
            {
                SelectedLogo = cached;
            }

            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                Bitmap? bitmap = null;
                await _logoGate.WaitAsync();
                try
                {
                    byte[] bytes;
                    if (_logoCache.TryGetCached(url, out var path))
                    {
                        bytes = await File.ReadAllBytesAsync(path);
                    }
                    else
                    {
                        bytes = await _logoHttp.GetByteArrayAsync(url);
                        _logoCache.Write(url, bytes);
                    }

                    bitmap = ImageDecoder.Decode(bytes);
                }
                finally
                {
                    _logoGate.Release();
                }

                _logoMemory[url] = bitmap;
                AwUi.Post(() =>
                {
                    item.SetLogo(bitmap);
                    if (item == SelectedItem)
                    {
                        SelectedLogo = bitmap;
                    }
                });
            }
            catch
            {
                // 台标失败静默,不影响频道功能。
            }
        });
    }

    // —— 播放/节目单/回看 ——

    public async Task ImportFromFileAsync(string path)
    {
        var text = await File.ReadAllTextAsync(path);
        _db.ImportPlaylist(Path.GetFileNameWithoutExtension(path), path, text);
        ReloadPlaylists();
        StatusLine = Tr.F(Lang.Vm.ImportedFormat, Path.GetFileName(path));
    }

    [RelayCommand]
    private async Task ImportFromUrlAsync()
    {
        var url = ImportUrl.Trim();
        if (url.Length == 0)
        {
            return;
        }

        StatusLine = Tr.R(Lang.Vm.TvDownloadingPlaylist);
        try
        {
            var http = SharedHttp;
            var text = await http.GetStringAsync(url);
            var name = new Uri(url).Segments[^1].TrimEnd('/');
            _db.ImportPlaylist(name.Length > 0 ? name : url, url, text);
            ReloadPlaylists();
            StatusLine = Tr.F(Lang.Vm.ImportedFormat, name);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.TvImportFailedFormat, ex.Message);
        }
    }

    /// <summary>从外部资源清单 JSON 导入:电视源逐个拉 M3U 落库,其余条目计数回报。</summary>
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
        if (plan.TelevisionCount == 0)
        {
            StatusLine = ImportSummary(file.Scope, plan, imported: 0, failed: 0);
            return;
        }

        StatusLine = Tr.F(Lang.Vm.TvImportPullingFormat, plan.TelevisionCount);
        var http = SharedHttp;
        var imported = 0;
        var failed = 0;
        var importedPlaylists = new HashSet<string>();
        foreach (var (item, target) in plan.Items)
        {
            if (target != SourcesImportTarget.Television || item.Url is null)
            {
                continue;
            }

            try
            {
                var text = await http.GetStringAsync(item.Url);
                _db.ImportPlaylist(item.Name ?? Tr.R(Lang.Vm.TvDefaultPlaylistName), item.Url, text);
                importedPlaylists.Add(item.Url);
                imported++;
            }
            catch (Exception)
            {
                failed++;
            }
        }

        ReloadPlaylists();
        StatusLine = ImportSummary(file.Scope, plan, imported, failed);
        // 自动选中带 EPG 的第一个新列表并挂节目单(OnSelectedPlaylistChanged 触发)。
        var fresh = _db.GetPlaylists()
            .Where(p => !string.IsNullOrEmpty(p.EpgUrl) && importedPlaylists.Contains(p.Source))
            .OrderByDescending(p => p.Id)
            .FirstOrDefault();
        if (fresh is not null)
        {
            SelectedPlaylist = fresh;
        }
    }

    /// <summary>把播放列表(含各自 EPG 地址)导出为 television 资源清单 JSON。</summary>
    public async Task ExportSourcesFileAsync(string path)
    {
        try
        {
            var items = _db.GetPlaylists()
                .Select(p => SourcesFileCodec.TelevisionItem(p.Name, p.Source, string.IsNullOrEmpty(p.EpgUrl) ? null : p.EpgUrl))
                .ToList();
            await File.WriteAllTextAsync(path, SourcesFileCodec.Build(ExternalSourcesFile.ScopeTelevision, items, DateTime.UtcNow.ToString("O")));
            StatusLine = Tr.F(Lang.Vm.TvExportedFormat, items.Count);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.CatalogExportFailedFormat, ex.Message);
        }
    }

    private static string ImportSummary(string scope, SourcesImportPlan plan, int imported, int failed)
    {
        var parts = new List<string>();
        if (imported > 0 || failed > 0)
        {
            parts.Add(Tr.F(Lang.Vm.TvImportedCountFormat, imported) + (failed > 0 ? Tr.F(Lang.Vm.FailedCountSuffixFormat, failed) : string.Empty));
        }

        if (plan.CmsApiCount > 0)
        {
            parts.Add(Tr.F(Lang.Vm.TvCmsToResourceFormat, plan.CmsApiCount));
        }

        if (plan.SkippedCount > 0)
        {
            parts.Add(Tr.F(Lang.Vm.TvWebSkippedFormat, plan.SkippedCount));
        }

        var head = parts.Count > 0 ? string.Join(";", parts) : Tr.R(Lang.Vm.NothingToImport);
        return Tr.F(Lang.Vm.CatalogScopeHeadFormat, scope) + head;
    }

    [RelayCommand]
    private async Task RefreshEpgAsync()
    {
        var playlist = SelectedPlaylist;
        if (playlist is null)
        {
            return;
        }

        // 手动 EPG 地址优先(iptv-org 这类列表不带 url-tvg 声明)。
        var epgUrl = EpgOverride.Trim();
        if (epgUrl.Length == 0)
        {
            epgUrl = playlist.EpgUrl ?? string.Empty;
        }

        if (epgUrl.Length == 0)
        {
            StatusLine = Tr.R(Lang.Vm.TvEpgMissingHint);
            return;
        }

        StatusLine = Tr.R(Lang.Vm.TvDownloadingEpg);
        try
        {
            var http = SharedHttp;
            var xml = await http.GetStreamAsync(epgUrl);
            var channels = _db.GetChannels(playlist.Id);
            var matched = _db.ImportEpg(xml, channels);
            StatusLine = Tr.F(Lang.Vm.TvEpgMatchedFormat, matched, channels.Count);
            LoadChannels();
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.TvEpgFailedFormat, ex.Message);
        }
    }

    [RelayCommand]
    private void DeletePlaylist()
    {
        if (SelectedPlaylist is null)
        {
            return;
        }

        _db.DeletePlaylist(SelectedPlaylist.Id);
        ChannelItems.Clear();
        ReloadPlaylists();
        StatusLine = Tr.R(Lang.Vm.TvPlaylistDeleted);
    }

    [RelayCommand]
    private void Play()
    {
        if (SelectedItem is { } item)
        {
            PlayChannel(item);
        }
    }

    public void PlayChannel(TVChannelItemViewModel item)
    {
        TouchRecent(item.Channel);
        PendingHeaders = item.Channel.Headers;
        PlayRequested?.Invoke(this, item.Channel);
    }

    /// <summary>直播播放入口:走时移版播放器(带直播状态与回退),没接时退回普通管线。
    /// M45:同名频道跨源聚合备用线路,起播失败由播放器自动换线。</summary>
    private void PlayLive(string name, string url)
    {
        if (_playLive is not null)
        {
            var alternates = CVideo.Infrastructure.TV.TVLinePicker.PickLines(
                _db.GetAllChannels().Select(c => (c.Name, c.PlaylistId, c.Url)).ToList(),
                name, url, string.Empty);
            _playLive(name, url, alternates);
            return;
        }

        _playFile(name, url);
    }

    /// <summary>回看指定档节目:频道带 catchup-source 模板才可用。</summary>
    [RelayCommand]
    public async Task PlayCatchupNowAsync()
    {
        await PlayCatchupAsync(NowProgram, Tr.R(Lang.Vm.TvCatchupNowLabel));
    }

    [RelayCommand]
    public async Task PlayCatchupNextAsync()
    {
        await PlayCatchupAsync(NextProgram, Tr.R(Lang.Vm.TvCatchupNextLabel));
    }

    private async Task PlayCatchupAsync(TVProgram? program, string label)
    {
        var item = SelectedItem;
        if (item is null || program is null)
        {
            return;
        }

        var template = item.Channel.CatchUpSource;
        if (string.IsNullOrWhiteSpace(template))
        {
            StatusLine = Tr.R(Lang.Vm.TvNoCatchupTemplate);
            return;
        }

        var url = CatchupBuilder.Build(template, item.Channel.Url, new CatchupWindow(program.StartMs, program.EndMs));
        if (url is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvCatchupBuildFailed);
            return;
        }

        TouchRecent(item.Channel);
        PendingHeaders = item.Channel.Headers;
        PlayRequestedEvent?.Invoke(this, ($"{label} {program.Title}", new Uri(url)));
        StatusLine = $"{label}:{program.Title}";
        await Task.CompletedTask;
    }

    // —— 30 秒片段录制 ——

    /// <summary>录当前选中频道 30 秒片段(ffmpeg 流拷贝),输出到图库 Clips 目录。</summary>
    [RelayCommand]
    private async Task RecordClipAsync()
    {
        if (SelectedItem is not { } item || IsRecording)
        {
            return;
        }

        var ffmpeg = FfmpegPaths.Resolve();
        if (ffmpeg is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvFfmpegMissing);
            return;
        }

        var dir = Path.Combine(Path.GetDirectoryName(_db.DbPath) ?? ".", "Clips");
        Directory.CreateDirectory(dir);
        var safeName = string.Concat(item.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var target = Path.Combine(dir, $"{safeName}-{DateTime.Now:yyyyMMdd-HHmmss}.ts");

        IsRecording = true;
        _recordCts = new CancellationTokenSource();
        StatusLine = Tr.F(Lang.Vm.TvRecording30Format, item.Name);
        try
        {
            var result = await TvClipRecorder.RecordAsync(ffmpeg, item.Channel.Url, target, 30,
                _recordCts.Token);
            StatusLine = result.Bytes > 0
                ? Tr.F(Lang.Vm.TvRecordDoneKbFormat, Path.GetFileName(result.TargetFile), result.Bytes / 1024)
                : Tr.R(Lang.Vm.TvRecordSourceUnreachable);
        }
        catch (OperationCanceledException)
        {
            StatusLine = Tr.R(Lang.Vm.TvRecordCanceled);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.TvRecordFailedFormat, ex.Message);
        }
        finally
        {
            IsRecording = false;
            _recordCts.Dispose();
            _recordCts = null;
        }
    }

    [RelayCommand]
    private void CancelRecord() => _recordCts?.Cancel();

    /// <summary>录完整节目(M34):当前节目播到结束(EPG 时长);上限 4 小时,需要 ffmpeg 与节目单。</summary>
    [RelayCommand]
    private async Task RecordFullProgramAsync()
    {
        if (SelectedItem is not { } item || IsRecording)
        {
            return;
        }

        if (NowProgram is not { } program)
        {
            StatusLine = Tr.R(Lang.Vm.TvRecordNeedsSchedule);
            return;
        }

        var remaining = (program.EndMs - DateTimeOffset.Now.ToUnixTimeMilliseconds()) / 1000;
        if (remaining <= 0)
        {
            StatusLine = Tr.R(Lang.Vm.TvProgramEnding);
            return;
        }

        remaining = Math.Min(remaining, 4 * 3600);
        var ffmpeg = FfmpegPaths.Resolve();
        if (ffmpeg is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvFfmpegMissing);
            return;
        }

        var dir = Path.Combine(Path.GetDirectoryName(_db.DbPath) ?? ".", "Clips");
        Directory.CreateDirectory(dir);
        var safeName = string.Concat(item.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var target = Path.Combine(dir, $"{safeName}-{DateTime.Now:yyyyMMdd-HHmmss}-full.ts");

        IsRecording = true;
        _recordCts = new CancellationTokenSource();
        StatusLine = Tr.F(Lang.Vm.TvRecordFullStartFormat, item.Name, program.Title, remaining / 60);
        try
        {
            var result = await TvClipRecorder.RecordAsync(ffmpeg, item.Channel.Url, target, (int)remaining,
                _recordCts.Token);
            StatusLine = result.Bytes > 0
                ? Tr.F(Lang.Vm.TvRecordDoneMbFormat, Path.GetFileName(result.TargetFile), result.Bytes / 1024 / 1024)
                : Tr.R(Lang.Vm.TvRecordSourceUnreachable);
        }
        catch (OperationCanceledException)
        {
            StatusLine = Tr.R(Lang.Vm.TvRecordCanceledKeep);
        }
        catch (Exception ex)
        {
            StatusLine = Tr.F(Lang.Vm.TvRecordFailedFormat, ex.Message);
        }
        finally
        {
            IsRecording = false;
            _recordCts = null;
        }
    }

    public void RefreshNowNext()
    {
        var channel = SelectedItem?.Channel;
        if (channel is null)
        {
            NowLine = string.Empty;
            NextLine = string.Empty;
            NowProgram = null;
            NextProgram = null;
            return;
        }

        var around = _db.GetAround(channel.Id, DateTimeOffset.Now.ToUnixTimeMilliseconds());
        NowProgram = around.Count > 0 ? around[0] : null;
        NextProgram = around.Count > 1 ? around[1] : null;
        NowLine = NowProgram is null
            ? Tr.R(Lang.Vm.TvNowEmpty)
            : Tr.F(Lang.Vm.TvNowPlayingFormat, NowProgram.Title, HHmm(NowProgram.StartMs), HHmm(NowProgram.EndMs));
        NextLine = NextProgram is null
            ? string.Empty
            : Tr.F(Lang.Vm.TvNextFormat, HHmm(NextProgram.StartMs), NextProgram.Title);
        RebuildTimeline(channel.Id);
    }

    // —— EPG 时间轴(M34):选中频道前后 6/12 小时的节目条,宽度按时长比例 ——

    /// <summary>时间轴条目(现在播的强调,过去的可回看,未来的可设提醒)。</summary>
    public sealed record TVTimelineItem(
        TVProgram Program, string TimeText, double Width, bool IsNow, bool IsPast)
    {
        public string Title => Program.Title;
    }

    public ObservableCollection<TVTimelineItem> TimelineItems { get; } = new();

    /// <summary>时间轴可见:有 EPG 数据。</summary>
    public bool HasTimeline => TimelineItems.Count > 0;

    private void RebuildTimeline(string channelId)
    {
        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        TimelineItems.Clear();
        foreach (var program in _db.GetTimeline(channelId, now))
        {
            var minutes = Math.Max(1, (program.EndMs - program.StartMs) / 60000);
            var width = Math.Clamp(minutes / 10.0, 46, 240);
            TimelineItems.Add(new TVTimelineItem(
                program,
                $"{HHmm(program.StartMs)} {program.Title}",
                width,
                program.StartMs <= now && now < program.EndMs,
                program.EndMs <= now));
        }

        OnPropertyChanged(nameof(HasTimeline));
    }

    /// <summary>点时间轴条目:过去的回看,未来的设提醒,当前忽略。</summary>
    public void TimelineItemClicked(TVTimelineItem item)
    {
        if (SelectedItem is null)
        {
            return;
        }

        var now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        if (item.IsPast)
        {
            _ = PlayCatchupAtAsync(item.Program);
        }
        else if (item.Program.StartMs > now)
        {
            _db.AddReminder(SelectedItem.Channel.Id, SelectedItem.Channel.Name,
                item.Program.Title, item.Program.StartMs);
            StatusLine = Tr.F(Lang.Vm.TvReminderSetFormat, HHmm(item.Program.StartMs), item.Program.Title);
        }
    }

    /// <summary>按节目窗口回看(时间轴用;节目单按钮走 catchup-now/next)。</summary>
    private async Task PlayCatchupAtAsync(TVProgram program)
    {
        var channel = SelectedItem?.Channel;
        if (channel is null || string.IsNullOrEmpty(channel.CatchUpSource))
        {
            StatusLine = Tr.R(Lang.Vm.TvNoCatchupSupport);
            return;
        }

        var url = CVideo.Content.Iptv.CatchupBuilder.Build(
            channel.CatchUpSource, channel.Url,
            new CVideo.Content.Iptv.CatchupWindow(program.StartMs, program.EndMs));
        if (url is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvCatchupParseFailed);
            return;
        }

        await PlayByRequest(channel.Name, url, Tr.F(Lang.Vm.TvCatchupTitleFormat, program.Title), channel.Headers);
    }

    /// <summary>经外壳播放(不落最近观看的时间戳细节,由外壳管线处理)。</summary>
    /// <summary>最近一次播放请求要带的请求头(频道 UA/Referer 防盗链),视图取用。</summary>
    public IReadOnlyDictionary<string, string>? PendingHeaders { get; private set; }

    private Task PlayByRequest(string title, string url, string note,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        StatusLine = Tr.F(Lang.Vm.TvStartPlayFormat, note);
        PendingHeaders = headers;
        PlayRequestedEvent?.Invoke(this, (title, new Uri(url)));
        return Task.CompletedTask;
    }

    /// <summary>时间轴/更多菜单的播放请求(由视图转播放窗口)。</summary>
    /// <summary>共享 HTTP 客户端:自动解压(gzip/deflate),epg.pw 与部分 m3u 托管是压缩响应。</summary>
    private static readonly HttpClient SharedHttp = new(new System.Net.Http.SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    });

        public event EventHandler<(string Title, Uri Url)>? PlayRequestedEvent;

    private static string HHmm(long ms) =>
        DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("HH:mm");

    public void ReloadPlaylists()
    {
        Playlists.Clear();
        foreach (var playlist in _db.GetPlaylists())
        {
            Playlists.Add(playlist);
        }

        SelectedPlaylist = Playlists.FirstOrDefault();
    }

    // —— 多画面(最多 4 路 HLS) ——

    /// <summary>多画面覆盖层开关;退出时停掉并释放全部子路。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Slots))]
    public partial bool IsMultiview { get; set; }

    public ObservableCollection<MultiviewCellViewModel> MultiviewCells { get; } = new();

    /// <summary>固定 4 槽位(视图按索引绑 VideoView);空槽为 null。</summary>
    public IReadOnlyList<MultiviewCellViewModel?> Slots =>
    [
        MultiviewCells.Count > 0 ? MultiviewCells[0] : null,
        MultiviewCells.Count > 1 ? MultiviewCells[1] : null,
        MultiviewCells.Count > 2 ? MultiviewCells[2] : null,
        MultiviewCells.Count > 3 ? MultiviewCells[3] : null,
    ];

    [RelayCommand]
    private void ToggleMultiview()
    {
        if (IsMultiview)
        {
            ExitMultiview();
            return;
        }

        if (_multiviewFactory is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvMultiviewCoreMissing);
            return;
        }

        IsMultiview = true;
        // 自动铺位:当前选中优先,再按当前墙面顺序补 HLS 频道到 4 路。
        foreach (var item in ChannelItems.Where(i => i.Channel.IsHls).Take(MultiviewPolicy.MaxCells))
        {
            AddCell(item.Channel);
        }

        StatusLine = MultiviewCells.Count == 0
            ? Tr.R(Lang.Vm.TvMultiviewNoHls)
            : Tr.F(Lang.Vm.TvMultiviewCountFormat, MultiviewCells.Count);
    }

    private void ExitMultiview()
    {
        foreach (var cell in MultiviewCells)
        {
            cell.Session.Dispose();
        }

        MultiviewCells.Clear();
        IsMultiview = false;
        OnPropertyChanged(nameof(Slots));
    }

    /// <summary>把当前选中频道加入多画面(HLS-only、上限、去重由 MultiviewPolicy 把关)。</summary>
    [RelayCommand]
    private void AddSelectedToMultiview()
    {
        var channel = SelectedItem?.Channel;
        var error = MultiviewPolicy.Validate(channel, MultiviewCells.Count,
            MultiviewCells.Select(c => c.ChannelId));
        if (error is not null)
        {
            StatusLine = error;
            return;
        }

        AddCell(channel!);
        OnPropertyChanged(nameof(Slots));
        StatusLine = Tr.F(Lang.Vm.TvMultiviewAddedFormat, MultiviewCells.Count, MultiviewPolicy.MaxCells, channel!.Name);
    }

    private void AddCell(TVChannel channel)
    {
        if (MultiviewCells.Count >= MultiviewPolicy.MaxCells || _multiviewFactory is null)
        {
            return;
        }

        var session = new MediaControllerSession(PlaybackRouter.VlcBackend, useAppSubtitles: false);
        session.PlayWithHeaders(new Uri(channel.Url), channel.Headers);
        MultiviewCells.Add(new MultiviewCellViewModel(session, channel.Id, channel.Name, channel.Url, channel.Headers));
        OnPropertyChanged(nameof(Slots));
    }

    /// <summary>关掉一路:停播并释放该路会话。</summary>
    public void CloseMultiviewCell(MultiviewCellViewModel cell)
    {
        cell.Session.Dispose();
        MultiviewCells.Remove(cell);
        OnPropertyChanged(nameof(Slots));
        if (MultiviewCells.Count == 0)
        {
            IsMultiview = false;
        }
    }

    /// <summary>点格子:关掉多画面,该频道回全屏单路(带时移)。</summary>
    public void PromoteMultiviewCell(MultiviewCellViewModel cell)
    {
        var name = cell.ChannelName;
        var url = cell.Url;
        ExitMultiview();
        PendingHeaders = cell.Headers;
        PlayRequestedEvent?.Invoke(this, (name, new Uri(url)));
    }

    // —— 节目提醒 ——

    public ObservableCollection<TVReminder> Reminders { get; } = new();

    /// <summary>到点横幅文本;空 = 不显示。</summary>
    [ObservableProperty]
    public partial string ReminderBanner { get; set; } = string.Empty;

    /// <summary>横幅可见性:字符串非空才算(IsNotNull 对 "" 也返回 true,会常驻空横幅)。</summary>
    public bool HasReminderBanner => ReminderBanner.Length > 0;

    partial void OnReminderBannerChanged(string value) => OnPropertyChanged(nameof(HasReminderBanner));

    /// <summary>横幅对应的提醒(供「去播」按钮)。</summary>
    public TVReminder? ReminderDue { get; private set; }

    /// <summary>给当前选中频道的下一档设提醒(同频道同档幂等)。</summary>
    [RelayCommand]
    private void RemindNextProgram()
    {
        var item = SelectedItem;
        var program = NextProgram;
        if (item is null || program is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvNoNextProgram);
            return;
        }

        _db.AddReminder(item.Channel.Id, item.Name, program.Title, program.StartMs);
        RefreshReminders();
        StatusLine = Tr.F(Lang.Vm.TvReminderSetChannelFormat, HHmm(program.StartMs), program.Title, item.Name);
    }

    [RelayCommand]
    private void RemoveReminder(TVReminder reminder)
    {
        _db.CancelReminder(reminder.Id);
        RefreshReminders();
    }

    private void RefreshReminders()
    {
        Reminders.Clear();
        foreach (var reminder in _db.GetPendingReminders().Take(20))
        {
            Reminders.Add(reminder);
        }
    }

    /// <summary>每 30 秒查一次到点提醒(开播前 1 分钟内算到点);命中弹横幅 90 秒。</summary>
    private void StartReminderWatch()
    {
        _reminderTimer = AwUi.Schedule(TimeSpan.FromSeconds(30), CheckReminders);
    }

    private void CheckReminders()
    {
        var due = _db.FindDue(DateTimeOffset.Now.ToUnixTimeMilliseconds(), 60_000);
        if (due is null)
        {
            return;
        }

        _db.MarkFired(due.Id);
        RefreshReminders();
        ShowReminderBanner(due);
    }

    private void ShowReminderBanner(TVReminder reminder)
    {
        ReminderDue = reminder;
        OnPropertyChanged(nameof(ReminderDue));
        ReminderBanner = Tr.F(Lang.Vm.TvReminderDueFormat, HHmm(reminder.StartMs), reminder.ChannelName, reminder.Title);
        _bannerTimer?.Dispose();
        _bannerTimer = AwUi.Schedule(TimeSpan.FromSeconds(90), () =>
        {
            _bannerTimer?.Dispose();
            _bannerTimer = null;
            ReminderBanner = string.Empty;
        });
    }

    /// <summary>横幅「去播」:按频道 ID 全列表找频道起播(找不到提示已不在库里)。</summary>
    [RelayCommand]
    private void PlayReminder()
    {
        var reminder = ReminderDue;
        if (reminder is null)
        {
            return;
        }

        var channel = Playlists
            .SelectMany(p => _db.GetChannels(p.Id))
            .FirstOrDefault(c => c.Id == reminder.ChannelId);
        if (channel is null)
        {
            StatusLine = Tr.R(Lang.Vm.TvChannelGone);
            return;
        }

        ReminderBanner = string.Empty;
        PendingHeaders = channel.Headers;
        PlayRequested?.Invoke(this, channel);
        StatusLine = Tr.F(Lang.Vm.TvGoPlayFormat, channel.Name);
    }

    [RelayCommand]
    private void DismissReminderBanner() => ReminderBanner = string.Empty;
}

/// <summary>多画面一路:独立播放会话(libvlc 后端) + 频道信息(格子关闭/回全屏用)。</summary>
public sealed class MultiviewCellViewModel(
    MediaControllerSession playback, string channelId, string channelName, string url,
    IReadOnlyDictionary<string, string>? headers = null)
{
    /// <summary>本路会话;视图的 &lt;Video&gt; 绑它的 Controller/Backend。</summary>
    public MediaControllerSession Playback { get; } = playback;

    public MediaController Controller => Playback.Controller;

    public MediaBackend? Backend => Playback.ExplicitBackend;

    /// <summary>旧字段名兼容:会话门面(Stop/Dispose 经它走)。</summary>
    public IPlaybackSession Session => Playback;

    public string ChannelId { get; } = channelId;

    public string ChannelName { get; } = channelName;

    public string Url { get; } = url;

    public IReadOnlyDictionary<string, string>? Headers { get; } = headers;
}
