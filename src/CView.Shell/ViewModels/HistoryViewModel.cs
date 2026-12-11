using System.Collections.ObjectModel;
using CVideo.Shell.Ui;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels;

/// <summary>观看历史页的一行:真实播放记录(本地文件/直播电视),可重播、单删、整页清空。</summary>
public sealed partial class HistoryItemViewModel : ObservableObject
{
    public HistoryItemViewModel(string title, string kind, string source, long positionMs, long durationMs, long lastPlayedAtMs)
    {
        Title = title;
        Kind = kind;
        Source = source;
        _positionMs = positionMs;
        _durationMs = durationMs;
        _lastPlayedAtMs = lastPlayedAtMs;
    }

    public string Title { get; }

    /// <summary>local = 本地文件,live = 直播电视。</summary>
    public string Kind { get; }

    /// <summary>来源键:文件路径或直播地址(重播与单删都用它)。</summary>
    public string Source { get; }

    private readonly long _positionMs;
    private readonly long _durationMs;
    private readonly long _lastPlayedAtMs;

    public string KindLabel => Kind == "live" ? Tr.R(Lang.History.KindLive) : Tr.R(Lang.History.KindLocal);

    /// <summary>相对时间:今天/昨天给时刻,更早给日期。</summary>
    public string LastPlayedText
    {
        get
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(_lastPlayedAtMs).ToLocalTime();
            var today = DateTime.Today;
            return time.Date switch
            {
                var d when d == today => Tr.F(Lang.History.TodayAt, time.ToString("HH:mm")),
                var d when d == today.AddDays(-1) => Tr.F(Lang.History.YesterdayAt, time.ToString("HH:mm")),
                _ => time.ToString("yyyy-MM-dd HH:mm"),
            };
        }
    }

    /// <summary>进度文本:有总时长才显示「已看 N%」,直播显示「直播」。</summary>
    public string PositionText
    {
        get
        {
            if (Kind == "live")
            {
                return Tr.R(Lang.History.LiveState);
            }

            return _durationMs > 0
                ? Tr.F(Lang.History.WatchedPercent, (int)Math.Clamp(_positionMs * 100 / _durationMs, 0, 100))
                : string.Empty;
        }
    }
}

/// <summary>
/// 观看历史页 VM:数据来自播放历史库(本地文件与直播电视的真实播放记录);
/// 重播走壳层统一播放管线(本地带续看,直播起时移播放器),删除与清空走确认弹窗。
/// </summary>
public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;

    public HistoryViewModel(ShellViewModel shell) => _shell = shell;

    public ObservableCollection<HistoryItemViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public string CountText => Tr.F(Lang.History.CountFormat, Rows.Count);

    /// <summary>从当前库的历史库重读(进页与增删后调用)。</summary>
    [RelayCommand]
    public void Refresh()
    {
        Rows.Clear();
        var entries = _shell.History?.List() ?? [];
        foreach (var entry in entries)
        {
            Rows.Add(new HistoryItemViewModel(entry.Title, entry.Kind, entry.Source,
                entry.PositionMs, entry.DurationMs, entry.LastPlayedAtMs));
        }

        RefreshStats();
    }

    /// <summary>重播:本地文件走续看管线,直播起时移播放器;文件已被移走则如实提示。</summary>
    [RelayCommand]
    private void Play(HistoryItemViewModel row) => _shell.ReplayHistoryItem(row.Kind, row.Source, row.Title);

    /// <summary>删除单条(免确认的轻操作,可再看重播补回)。</summary>
    [RelayCommand]
    private void Remove(HistoryItemViewModel row)
    {
        _shell.History?.Delete(row.Source);
        Rows.Remove(row);
        RefreshStats();
    }

    /// <summary>清空记录:确认弹窗守门;库没了(换库)就静默返回。</summary>
    [RelayCommand]
    private async Task ClearAsync()
    {
        var confirmed = await CVideoDialogs.ConfirmAsync(
            Tr.R(Lang.History.ClearTitle),
            Tr.R(Lang.History.ClearMessage),
            Tr.R(Lang.Confirm.Ok),
            Tr.R(Lang.Confirm.Cancel));
        if (!confirmed)
        {
            return;
        }

        _shell.History?.Clear();
        Refresh();
        _shell.StatusLine = Tr.R(Lang.History.ClearedStatus);
    }

    private void RefreshStats()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Rows));
    }
}
