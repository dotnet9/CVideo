using System.Collections.ObjectModel;
using CVideo.Content.Cinema;
using CVideo.Infrastructure.Cinema;
using CVideo.Infrastructure.Playback;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>海报墙上的一张卡:电影=单片,剧集=整个系列聚合。</summary>
public partial class CinemaCardViewModel : ObservableObject
{
    private readonly Action<CinemaMovie> _play;
    private readonly Action<CinemaCardViewModel> _select;
    private readonly Action<CinemaCardViewModel> _toggleFavorite;

    public CinemaCardViewModel(CinemaMovie movie, PlaybackPosition? resume, Action<CinemaMovie> play,
        Action<CinemaCardViewModel> select, Action<CinemaCardViewModel> toggleFavorite)
        : this([movie], play, select, toggleFavorite)
    {
        Resume = resume;
    }

    public CinemaCardViewModel(IReadOnlyList<CinemaMovie> episodes, Action<CinemaMovie> play,
        Action<CinemaCardViewModel> select, Action<CinemaCardViewModel> toggleFavorite)
    {
        _play = play;
        _select = select;
        _toggleFavorite = toggleFavorite;
        var head = episodes[0];
        Head = head;
        Episodes = episodes.OrderBy(e => e.Season ?? 1).ThenBy(e => e.Episode ?? 0).ToList();
        Kind = head.IsSeries ? "series" : "movie";
        Title = head.IsSeries ? head.SeriesTitle ?? head.Title : head.Title;
        Year = head.Year;
        Rating = head.Rating;
        RuntimeMinutes = head.RuntimeMinutes;
        PosterPath = head.PosterPath;
        BackdropPath = head.BackdropPath;
        Overview = head.Overview;
        GenresText = head.Genres;
        Cast = head.Cast;
        Matched = head.TmdbId is not null;
        Favorite = head.Favorite;
        Want = head.Want;
        MyRating = head.MyRating;
        SeasonCount = Episodes.Select(e => e.Season ?? 1).Distinct().Count();
        InitSeason();
    }

    public CinemaMovie Head { get; }
    public string Kind { get; }
    public bool IsSeries => Kind == "series";

    /// <summary>网盘行:播放走云缓存管线,不导出 NFO。</summary>
    public bool IsCloud => Head.IsCloud;
    public string Title { get; }

    /// <summary>原型式渐变艺术:标题哈希决定色对,未刮削也有设计感。</summary>
    public string ArtA => Palette[Math.Abs(Title.GetHashCode()) % Palette.Length].A;
    public string ArtB => Palette[Math.Abs(Title.GetHashCode()) % Palette.Length].B;

    /// <summary>海报水印/标签用短标记(前两字,单字回退▶)。</summary>
    public string MarkInitial => Title.Length > 0 ? Title[..Math.Min(2, Title.Length)] : "▶";

    private static readonly (string A, string B)[] Palette =
    [
        ("#426d91", "#101b35"), ("#9a5369", "#28182e"), ("#6d4aa8", "#1d1430"),
        ("#2b7d76", "#0f2622"), ("#a8683c", "#26180e"), ("#4a72b8", "#131b33"),
        ("#8f3f46", "#230f14"), ("#3d8a54", "#0f2417"), ("#7555c9", "#1a1430"),
        ("#b04a6e", "#2a0f1c"),
    ];
    public int? Year { get; }
    public double? Rating { get; }
    public int? RuntimeMinutes { get; }
    public string? PosterPath { get; set; }
    public string? BackdropPath { get; }
    public string? Overview { get; }
    public string? GenresText { get; }
    public IReadOnlyList<TmdbCastMember> Cast { get; }
    public bool Matched { get; }
    public List<CinemaMovie> Episodes { get; }
    public int EpisodeCount => Episodes.Count;
    public int SeasonCount { get; }

    /// <summary>搜索/筛选匹配用全文:标题、类型、文件路径、演员。</summary>
    public string SearchText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool Favorite { get; private set; }

    /// <summary>想看(个人片单)。</summary>
    [ObservableProperty]
    public partial bool Want { get; private set; }

    /// <summary>个人星级 0-5(0 = 未评)。</summary>
    [ObservableProperty]
    public partial int MyRating { get; private set; }

    /// <summary>最后观看时间(Unix 毫秒;0 = 没看过),足迹排序用。</summary>
    public long LastWatchedAtMs { get; private set; }

    /// <summary>想看按钮文案。</summary>
    public string WantText => Tr.R(Want ? Lang.Vm.WantOn : Lang.Vm.WantOff);

    /// <summary>个人星级按钮文案。</summary>
    public string MyRatingText => MyRating > 0 ? Tr.F(Lang.Vm.MyRatingFormat, MyRating) : Tr.R(Lang.Vm.RateLabel);

    /// <summary>当前续播集(电影=本片;剧集=第一集未看完的分集)。</summary>
    public CinemaMovie? ResumeTarget { get; private set; }

    /// <summary>续播位置;看完/未开头为 null。</summary>
    public PlaybackPosition? Resume { get; private set; }

    /// <summary>续播目标集的观看比例 0~1。</summary>
    public double ProgressFraction { get; private set; }

    /// <summary>剧集:已看完的分集数。</summary>
    public int WatchedCount { get; private set; }

    public bool IsWatched => IsSeries ? WatchedCount >= EpisodeCount && EpisodeCount > 0 : Watched;
    public bool IsWatching => !IsWatched && Resume is not null;
    public bool HasCast => Cast.Count > 0;

    private bool Watched { get; set; }

    /// <summary>角标文本:评分星级旁的观看状态。</summary>
    public string StateText => IsWatched ? Tr.R(Lang.Vm.StateWatched) : IsWatching ? Tr.R(Lang.Vm.StateWatching) : Matched ? Tr.R(Lang.Vm.StateUnwatched) : Tr.R(Lang.Vm.StateUnrecognized);

    /// <summary>卡片下的进度条是否可见。</summary>
    public bool HasProgress => ProgressFraction > 0.01 && !IsWatched;

    /// <summary>一行摘要:电影「剩 32 分钟」;剧集「看到 S1E4 · 48%」。</summary>
    public string ProgressText
    {
        get
        {
            if (IsWatched)
            {
                return IsSeries ? Tr.F(Lang.Vm.EpisodesAllWatchedFormat, EpisodeCount) : Tr.R(Lang.Vm.WatchedDone);
            }

            if (Resume is not null)
            {
                var percent = (int)Math.Round(ProgressFraction * 100);
                return IsSeries && ResumeTarget is { } ep
                    ? Tr.F(Lang.Vm.SeeingEpisodeFormat, $"S{ep.Season ?? 1:E2}E{ep.Episode:00}", percent)
                    : Tr.F(Lang.Vm.RemainingMinutesFormat, Math.Max(1, (int)((Resume.DurationMs - Resume.PositionMs) / 60000)), percent);
            }

            return IsSeries ? Tr.F(Lang.Vm.EpisodesCountShortFormat, EpisodeCount) : Year is null ? "" : $"{Year}";
        }
    }

    /// <summary>由影院面板在重建卡片时填入观看状态。</summary>
    public void SetProgress(IReadOnlyDictionary<string, PlaybackPosition> progressMap)
    {
        _progressMap = progressMap;
        WatchedCount = 0;
        ResumeTarget = null;
        Resume = null;
        Watched = false;
        ProgressFraction = 0;
        LastWatchedAtMs = 0;

        if (IsSeries)
        {
            foreach (var episode in Episodes)
            {
                if (progressMap.TryGetValue(episode.FilePath, out var pos))
                {
                    if (pos.UpdatedAtMs > LastWatchedAtMs)
                    {
                        LastWatchedAtMs = pos.UpdatedAtMs;
                    }

                    if (IsFinished(pos))
                    {
                        WatchedCount++;
                    }
                    else if (pos.PositionMs >= 5_000 && ResumeTarget is null)
                    {
                        ResumeTarget = episode;
                        Resume = pos;
                    }
                    else if (ResumeTarget is null)
                    {
                        // 没有可续播集时按「下一集」定位:第一集没看完标记的。
                        ResumeTarget ??= episode;
                    }
                }
                else if (ResumeTarget is null)
                {
                    ResumeTarget = episode;
                }
            }

            if (ResumeTarget is not null && progressMap.TryGetValue(ResumeTarget.FilePath, out var target))
            {
                Resume = IsFinished(target) ? null : target;
                ProgressFraction = target.DurationMs > 0
                    ? Math.Clamp((double)target.PositionMs / target.DurationMs, 0, 1)
                    : 0;
            }
        }
        else
        {
            ResumeTarget = Head;
            if (progressMap.TryGetValue(Head.FilePath, out var pos))
            {
                LastWatchedAtMs = pos.UpdatedAtMs;
                if (IsFinished(pos))
                {
                    Watched = true;
                    ProgressFraction = 1;
                }
                else
                {
                    Resume = pos.PositionMs >= 5_000 ? pos : null;
                    ProgressFraction = pos.DurationMs > 0
                        ? Math.Clamp((double)pos.PositionMs / pos.DurationMs, 0, 1)
                        : 0;
                }
            }
        }

        SearchText = string.Join(' ', Title, GenresText, Head.FilePath,
            string.Join(' ', Cast.Select(c => c.Name))).ToLowerInvariant();
        OnPropertyChanged(nameof(ResumeTarget));
        OnPropertyChanged(nameof(Resume));
        OnPropertyChanged(nameof(ProgressFraction));
        OnPropertyChanged(nameof(ProgressPercent));
        OnPropertyChanged(nameof(WatchedCount));
        OnPropertyChanged(nameof(IsWatched));
        OnPropertyChanged(nameof(IsWatching));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(HasProgress));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(PlayButtonText));
        RebuildSeasonEpisodes();
    }

    public void SetFavorite(bool favorite)
    {
        Favorite = favorite;
        OnPropertyChanged(nameof(Favorite));
        OnPropertyChanged(nameof(FavoriteText));
    }

    /// <summary>想看/星级就位(库写回后由影院面板调用)。</summary>
    public void SetWant(bool want)
    {
        Want = want;
        OnPropertyChanged(nameof(Want));
        OnPropertyChanged(nameof(WantText));
    }

    public void SetMyRating(int rating)
    {
        MyRating = rating;
        OnPropertyChanged(nameof(MyRating));
        OnPropertyChanged(nameof(MyRatingText));
    }

    /// <summary>足迹时间就位(重建进度时回填;取该卡全部集的最后观看时间最大值)。</summary>
    public void SetLastWatched(long updatedAtMs)
    {
        LastWatchedAtMs = updatedAtMs;
        OnPropertyChanged(nameof(LastWatchedLine));
    }

    /// <summary>足迹页的一行时间(如「昨天 20:31」);没看过为空。</summary>
    public string LastWatchedLine => LastWatchedAtMs <= 0
        ? string.Empty
        : DateTimeOffset.FromUnixTimeMilliseconds(LastWatchedAtMs).ToLocalTime()
            .ToString("MM-dd HH:mm");

    // —— 详情页与卡片角标用的展示字段 ——

    public string RatingText => Rating is null or 0 ? string.Empty : $"★{Rating:0.0}";

    public string YearText => Year?.ToString() ?? string.Empty;

    /// <summary>一行元信息:年份 · 片长 · 类型。</summary>
    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (Year is { } year)
            {
                parts.Add(year.ToString());
            }

            if (!IsSeries && RuntimeMinutes is > 0)
            {
                parts.Add(Tr.F(Lang.Vm.RuntimeMinutesFormat, RuntimeMinutes));
            }

            if (IsSeries)
            {
                parts.Add(Tr.F(Lang.Vm.SeasonEpisodesFormat, SeasonCount, EpisodeCount));
            }

            if (!string.IsNullOrEmpty(GenresText))
            {
                parts.Add(GenresText);
            }

            return string.Join(" · ", parts);
        }
    }

    public double ProgressPercent => Math.Round(ProgressFraction * 100);

    public string PlayButtonText =>
        Resume is not null ? Tr.F(Lang.Vm.ResumePlayFormat, ProgressPercent) : Tr.R(Lang.Vm.PlayLabel);

    public string FavoriteText => Tr.R(Favorite ? Lang.Vm.FavoritedLabel : Lang.Vm.FavoriteLabel);

    /// <summary>语言切换:通知所有本地化计算属性刷新,剧集同步重建当前季分集文案。</summary>
    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(WantText));
        OnPropertyChanged(nameof(MyRatingText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(MetaLine));
        OnPropertyChanged(nameof(PlayButtonText));
        OnPropertyChanged(nameof(FavoriteText));
        if (IsSeries)
        {
            RebuildSeasonEpisodes();
        }
    }

    /// <summary>剧集:全部季号;电影为空。</summary>
    public IReadOnlyList<int> Seasons => IsSeries
        ? Episodes.Select(e => e.Season ?? 1).Distinct().OrderBy(s => s).ToList()
        : [];

    [ObservableProperty]
    public partial int SelectedSeason { get; set; }

    /// <summary>当前季的分集行(详情页)。</summary>
    public ObservableCollection<CinemaEpisodeItem> SeasonEpisodes { get; } = new();

    /// <summary>剧集卡在构造时定到第一集所在季。</summary>
    public void InitSeason()
    {
        if (IsSeries)
        {
            SelectedSeason = Seasons.FirstOrDefault();
            RebuildSeasonEpisodes();
        }
    }

    [RelayCommand]
    private void SelectSeason(object? parameter)
    {
        if (parameter is int season || (parameter is string text && int.TryParse(text, out season)))
        {
            SelectedSeason = season;
            RebuildSeasonEpisodes();
        }
    }

    private void RebuildSeasonEpisodes()
    {
        SeasonEpisodes.Clear();
        if (!IsSeries)
        {
            return;
        }

        foreach (var episode in Episodes.Where(e => (e.Season ?? 1) == SelectedSeason)
                     .OrderBy(e => e.Episode ?? 0))
        {
            var watched = false;
            var fraction = 0d;
            if (_progressMap is not null && _progressMap.TryGetValue(episode.FilePath, out var pos))
            {
                watched = pos.DurationMs > 0 && pos.PositionMs > pos.DurationMs - 10_000;
                fraction = watched
                    ? 1
                    : pos.DurationMs > 0 ? Math.Clamp((double)pos.PositionMs / pos.DurationMs, 0, 1) : 0;
            }

            var percent = (int)Math.Round(fraction * 100);
            SeasonEpisodes.Add(new CinemaEpisodeItem(
                episode,
                Tr.F(Lang.Vm.EpisodeLabelFormat, episode.Episode ?? 0),
                watched ? Tr.R(Lang.Vm.StateWatched) : fraction > 0.01 ? $"{percent}%" : string.Empty,
                fraction,
                watched));
        }
    }

    /// <summary>重建卡片时由影院面板注入进度表,供分集行换季重算。</summary>
    public void AttachProgressMap(IReadOnlyDictionary<string, PlaybackPosition>? progressMap)
    {
        _progressMap = progressMap;
        RebuildSeasonEpisodes();
    }

    private IReadOnlyDictionary<string, PlaybackPosition>? _progressMap;

    [RelayCommand]
    private void OpenDetail() => _select(this);

    /// <summary>海报/列表项单击进入详情。</summary>
    [RelayCommand]
    private void Play(object? parameter)
    {
        var episode = parameter as CinemaMovie ?? ResumeTarget ?? Episodes[0];
        _play(episode);
    }

    [RelayCommand]
    private void ToggleFavorite() => _toggleFavorite(this);

    private static bool IsFinished(PlaybackPosition pos) =>
        pos.DurationMs > 0 && pos.PositionMs > pos.DurationMs - 10_000;
}

/// <summary>详情页里的分集行。</summary>
public sealed record CinemaEpisodeItem(
    CinemaMovie Source,
    string Label,
    string Badge,
    double Fraction,
    bool Watched)
{
    public bool HasFraction => Fraction > 0.01;

    public int Percent => (int)Math.Round(Fraction * 100);
}
