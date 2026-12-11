using System.Collections.ObjectModel;
using CVideo.Infrastructure.Downloads;
using CVideo.Shell.Ui;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels;

/// <summary>下载任务页的一行:进度/状态随服务事件刷新,操作直接落到 DownloadService。</summary>
public sealed partial class DownloadRowViewModel : ObservableObject
{
    public DownloadRowViewModel(DownloadItem item) => UpdateFrom(item);

    public string Id { get; private set; } = string.Empty;

    public string Title { get; private set; } = string.Empty;

    public string StateCode { get; private set; } = DownloadService.StateQueued;

    public long TotalBytes { get; private set; }

    public long ReceivedBytes { get; private set; }

    public string? Error { get; private set; }

    /// <summary>从服务快照同步(服务事件线程调用;UI 通知由 VmBinder 封送)。</summary>
    public void UpdateFrom(DownloadItem item)
    {
        Id = item.Id;
        Title = item.Title;
        StateCode = item.State;
        TotalBytes = item.TotalBytes;
        ReceivedBytes = item.ReceivedBytes;
        Error = item.Error;
        foreach (var name in new[]
                 {
                     nameof(StateLabel), nameof(ProgressPercent), nameof(SizeText),
                     nameof(CanPause), nameof(CanResume), nameof(CanRemove), nameof(IsRunning),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    public string StateLabel => StateCode switch
    {
        DownloadService.StateRunning => Tr.R(Lang.Downloads.StateRunning),
        DownloadService.StatePaused => Tr.R(Lang.Downloads.StatePaused),
        DownloadService.StateCompleted => Tr.R(Lang.Downloads.StateCompleted),
        DownloadService.StateFailed => Tr.R(Lang.Downloads.StateFailed),
        _ => Tr.R(Lang.Downloads.StateQueued),
    };

    /// <summary>0-100;总大小未知时 0(界面显示进行中省略号)。</summary>
    public int ProgressPercent => TotalBytes > 0 ? (int)Math.Clamp(ReceivedBytes * 100 / TotalBytes, 0, 100) : 0;

    public string SizeText
    {
        get
        {
            if (StateCode == DownloadService.StateCompleted)
            {
                return FormatBytes(ReceivedBytes);
            }

            return TotalBytes > 0
                ? $"{FormatBytes(ReceivedBytes)} / {FormatBytes(TotalBytes)}"
                : FormatBytes(ReceivedBytes);
        }
    }

    public bool IsRunning => StateCode == DownloadService.StateRunning;

    public bool CanPause => StateCode is DownloadService.StateQueued or DownloadService.StateRunning;

    public bool CanResume => StateCode == DownloadService.StatePaused;

    public bool CanRemove => StateCode is not DownloadService.StateRunning;

    public string ErrorText => Error ?? string.Empty;

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1 << 30 => $"{bytes / (double)(1 << 30):0.0} GB",
        >= 1 << 20 => $"{bytes / (double)(1 << 20):0.0} MB",
        >= 1 << 10 => $"{bytes / (double)(1 << 10):0} KB",
        _ => $"{bytes} B",
    };
}

/// <summary>
/// 下载任务页 VM:订阅服务的 ItemChanged 自动刷新(事件线程经 AwUi 封送回 UI);
/// 加任务 = 真实 URL 入串行队列;暂停/继续/移除直接落到 DownloadService。
/// </summary>
public sealed partial class DownloadsViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private DownloadService? _subscribed;

    public DownloadsViewModel(ShellViewModel shell) => _shell = shell;

    public ObservableCollection<DownloadRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public int ActiveCount => Rows.Count(r => r.StateCode is DownloadService.StateRunning or DownloadService.StateQueued);

    public int QueuedCount => Rows.Count(r => r.StateCode == DownloadService.StateQueued);

    public int CompletedCount => Rows.Count(r => r.StateCode == DownloadService.StateCompleted);

    /// <summary>占用空间:完成文件 + 半截文件(服务按收到字节算)。</summary>
    public string UsedText
    {
        get
        {
            var bytes = _shell.Downloads?.UsedBytes ?? 0;
            return bytes >= 1 << 30 ? $"{bytes / (double)(1 << 30):0.0} GB" : $"{bytes / (double)(1 << 20):0.0} MB";
        }
    }

    [ObservableProperty]
    public partial bool ShowNewForm { get; set; }

    [ObservableProperty]
    public partial string NewTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewUrl { get; set; } = string.Empty;

    /// <summary>重读列表并保证服务事件挂好(进页与库切换后调用)。</summary>
    [RelayCommand]
    public void Refresh()
    {
        HookService();
        Rows.Clear();
        foreach (var item in _shell.Downloads?.List() ?? [])
        {
            Rows.Add(new DownloadRowViewModel(item));
        }

        RefreshStats();
    }

    private void HookService()
    {
        var service = _shell.Downloads;
        if (ReferenceEquals(service, _subscribed))
        {
            return;
        }

        if (_subscribed is not null)
        {
            _subscribed.ItemChanged -= OnItemChanged;
        }

        _subscribed = service;
        if (service is not null)
        {
            service.ItemChanged += OnItemChanged;
        }
    }

    private void OnItemChanged(DownloadItem item)
    {
        // 下载循环在后台线程发事件:行集合的增改挪回 UI 线程做。
        AwUi.Post(() =>
        {
            var row = Rows.FirstOrDefault(r => r.Id == item.Id);
            if (row is null)
            {
                Rows.Insert(0, new DownloadRowViewModel(item));
            }
            else
            {
                row.UpdateFrom(item);
            }

            RefreshStats();
        });
    }

    [RelayCommand]
    private void ToggleNewForm() => ShowNewForm = !ShowNewForm;

    [RelayCommand]
    private void CancelNew()
    {
        ShowNewForm = false;
        NewTitle = string.Empty;
        NewUrl = string.Empty;
    }

    /// <summary>加任务:标题可空(取直链文件名),URL 必须完整;入队即真实下载。</summary>
    [RelayCommand]
    private void AddTask()
    {
        var url = NewUrl.Trim();
        if (url.Length == 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            _shell.StatusLine = Tr.R(Lang.Downloads.NeedValidUrl);
            return;
        }

        var title = NewTitle.Trim();
        if (title.Length == 0)
        {
            title = Path.GetFileName(uri.LocalPath);
            if (title.Length == 0)
            {
                title = uri.Host;
            }
        }

        _shell.Downloads?.Enqueue(title, url);
        _shell.StatusLine = Tr.F(Lang.Downloads.AddedFormat, title);
        CancelNew();
        Refresh();
    }

    [RelayCommand]
    private void Pause(DownloadRowViewModel row) => _shell.Downloads?.Pause(row.Id);

    [RelayCommand]
    private void Resume(DownloadRowViewModel row) => _shell.Downloads?.Resume(row.Id);

    /// <summary>移除:半截文件一并清掉,确认弹窗守门。</summary>
    [RelayCommand]
    private async Task RemoveAsync(DownloadRowViewModel row)
    {
        var confirmed = await CVideoDialogs.ConfirmAsync(
            Tr.R(Lang.Downloads.RemoveTitle),
            Tr.F(Lang.Downloads.RemoveMessage, row.Title),
            Tr.R(Lang.Confirm.Ok),
            Tr.R(Lang.Confirm.Cancel));
        if (!confirmed)
        {
            return;
        }

        _shell.Downloads?.Remove(row.Id);
        Refresh();
    }

    private void RefreshStats()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(QueuedCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(UsedText));
        OnPropertyChanged(nameof(Rows));
    }
}
