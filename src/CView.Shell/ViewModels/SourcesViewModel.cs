using System.Collections.ObjectModel;
using CVideo.Infrastructure.Sources;
using CVideo.Shell.Ui;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels;

/// <summary>内容源管理页的一行:聚合 CMS 接口 / 网页目录 / M3U 电视列表三类真实源。</summary>
public sealed partial class SourceRowViewModel : ObservableObject
{
    public SourceRowViewModel(string kindCode, string id, string name, string detail,
        string? userAgent = null, string? referer = null)
    {
        KindCode = kindCode;
        Id = id;
        Name = name;
        Detail = detail;
        _userAgent = userAgent;
        _referer = referer;
    }

    /// <summary>源类别码:cms / web / m3u(检测与移除按它路由回对应的库)。</summary>
    public string KindCode { get; }

    public string Id { get; }

    public string Name { get; }

    public string Detail { get; }

    private readonly string? _userAgent;

    private readonly string? _referer;

    /// <summary>类型徽标字(对齐原型的 CMS/WEB/M3U 方块标)。</summary>
    public string KindLabel => KindCode switch
    {
        "cms" => "CMS",
        "web" => "WEB",
        _ => "M3U",
    };

    [ObservableProperty]
    public partial bool IsProbing { get; set; }

    /// <summary>本次会话内是否检测过;未检测显示「尚未检测」,库里不落检测态。</summary>
    [ObservableProperty]
    public partial bool IsProbed { get; set; }

    [ObservableProperty]
    public partial bool IsOk { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    internal (string Url, string? UserAgent, string? Referer) ProbeTarget => (Detail, _userAgent, _referer);
}

/// <summary>
/// 内容源管理页 VM:聚合三类真实源(CMS/网页/M3U)+ 真实检测(DNS/HTTP/响应格式)+
/// 添加与移除。检测结论只存本次会话 —— 页面如实显示「尚未检测」,不拿旧状态充当在线。
/// </summary>
public sealed partial class SourcesViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly SourceProbeService _probe = new();

    public SourcesViewModel(ShellViewModel shell) => _shell = shell;

    public ObservableCollection<SourceRowViewModel> Rows { get; } = [];

    /// <summary>新增源的可选类别码(只列真实可入库的;适配器不支持的站点类型不提供)。</summary>
    public static readonly string[] NewKindCodes =
        ["cms", "web:fofo", "web:ikanpp", "web:iyf", "web:maccms", "m3u"];

    public string NewKindLabel(int index)
    {
        var code = NewKindCodes[Math.Clamp(index, 0, NewKindCodes.Length - 1)];
        return code switch
        {
            "cms" => Tr.R(Lang.Sources.KindCms),
            "web:fofo" => Tr.R(Lang.Sources.KindWebFofo),
            "web:ikanpp" => Tr.R(Lang.Sources.KindWebIkanpp),
            "web:iyf" => Tr.R(Lang.Sources.KindWebIyf),
            "web:maccms" => Tr.R(Lang.Sources.KindWebMaccms),
            _ => Tr.R(Lang.Sources.KindM3u),
        };
    }

    public int MediaSourceCount => Rows.Count(r => r.KindCode is "cms" or "web");

    public int TvListCount => Rows.Count(r => r.KindCode == "m3u");

    public int OkCount => Rows.Count(r => r.IsProbed && r.IsOk);

    public string LastProbeText => _lastProbe is { } time
        ? Tr.F(Lang.Sources.LastProbeAt, time.ToString("HH:mm"))
        : Tr.R(Lang.Sources.NotProbedYet);

    private DateTime? _lastProbe;

    public bool HasRows => Rows.Count > 0;

    [ObservableProperty]
    public partial bool IsProbingAll { get; set; }

    [ObservableProperty]
    public partial bool ShowNewForm { get; set; }

    [ObservableProperty]
    public partial int NewKindIndex { get; set; }

    [ObservableProperty]
    public partial string NewName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string NewUrl { get; set; } = string.Empty;

    /// <summary>从三个库重新聚合(进页/增删后调用);检测结论随行重建清零。网页源表建表挂在网络影院模块构造,
    /// 源管理页可先于它抵达,这里幂等补一次建表。</summary>
    [RelayCommand]
    public void Refresh()
    {
        var session = _shell.Session;
        Rows.Clear();
        session?.NetworkCinema.Initialize();
        if (session?.Resources is { } resources)
        {
            foreach (var source in resources.GetSources())
            {
                Rows.Add(new SourceRowViewModel("cms", source.Id, source.Name, source.ApiUrl));
            }
        }

        if (session?.NetworkCinema is { } networkCinema)
        {
            foreach (var source in networkCinema.GetWebSources())
            {
                Rows.Add(new SourceRowViewModel("web", source.Id, source.Name, source.BaseUrl,
                    source.UserAgent, source.Referer));
            }
        }

        if (session?.TV is { } tv)
        {
            foreach (var playlist in tv.GetPlaylists())
            {
                Rows.Add(new SourceRowViewModel("m3u", playlist.Id, playlist.Name, playlist.Source));
            }
        }

        RefreshStats();
    }

    [RelayCommand]
    private void ToggleNewForm() => ShowNewForm = !ShowNewForm;

    [RelayCommand]
    private void CancelNew()
    {
        ShowNewForm = false;
        NewName = string.Empty;
        NewUrl = string.Empty;
    }

    /// <summary>新增内容源:CMS 直接入库;网页目录按适配器 kind 入库;M3U 先拉取列表文本再导入。</summary>
    [RelayCommand]
    private async Task SaveNewAsync()
    {
        var name = NewName.Trim();
        var url = NewUrl.Trim();
        var code = NewKindCodes[Math.Clamp(NewKindIndex, 0, NewKindCodes.Length - 1)];
        if (name.Length == 0 || url.Length == 0)
        {
            _shell.StatusLine = Tr.R(Lang.Sources.NeedNameAndUrl);
            return;
        }

        var session = _shell.Session;
        if (session is null)
        {
            return;
        }

        try
        {
            switch (code)
            {
                case "cms":
                    session.Resources.AddSource(name, url);
                    break;
                case "m3u":
                {
                    using var http = new System.Net.Http.HttpClient();
                    var text = await http.GetStringAsync(url);
                    session.TV.ImportPlaylist(name, url, text);
                    break;
                }
                default:
                {
                    // web:fofo / web:ikanpp / web:iyf / web:maccms
                    var kind = code["web:".Length..];
                    var root = url.Trim().TrimEnd('/');
                    session.NetworkCinema.AddWebSource(kind, name, root,
                        CVideo.Content.WebCatalog.WebCatalogSupport.DefaultUserAgent, root + "/");
                    break;
                }
            }

            _shell.StatusLine = Tr.F(Lang.Sources.AddedFormat, name);
            CancelNew();
            Refresh();
        }
        catch (Exception ex)
        {
            _shell.StatusLine = Tr.F(Lang.Sources.AddFailedFormat, ex.Message);
        }
    }

    /// <summary>检测单源:DNS → HTTP → 格式三段真实探测,结论只写本行。</summary>
    [RelayCommand]
    private async Task ProbeRowAsync(SourceRowViewModel row)
    {
        if (row.IsProbing)
        {
            return;
        }

        row.IsProbing = true;
        row.IsProbed = false;
        row.StatusText = Tr.R(Lang.Sources.Probing);
        var (url, userAgent, referer) = row.ProbeTarget;
        var result = await _probe.ProbeAsync(row.KindCode, url, userAgent, referer);
        ApplyProbe(row, result);
    }

    /// <summary>全部检测:3 路并发逐源探测,完成时间记到「上次检测」。</summary>
    [RelayCommand]
    private async Task ProbeAllAsync()
    {
        if (IsProbingAll || Rows.Count == 0)
        {
            return;
        }

        IsProbingAll = true;
        var rows = Rows.ToList();
        using var gate = new SemaphoreSlim(3);
        await Task.WhenAll(rows.Select(async row =>
        {
            await gate.WaitAsync();
            try
            {
                row.IsProbing = true;
                row.IsProbed = false;
                row.StatusText = Tr.R(Lang.Sources.Probing);
                var (url, userAgent, referer) = row.ProbeTarget;
                ApplyProbe(row, await _probe.ProbeAsync(row.KindCode, url, userAgent, referer));
            }
            finally
            {
                gate.Release();
            }
        }));
        _lastProbe = DateTime.Now;
        IsProbingAll = false;
        RefreshStats();
    }

    private void ApplyProbe(SourceRowViewModel row, SourceProbeResult result)
    {
        row.IsProbing = false;
        row.IsProbed = true;
        row.IsOk = result.Ok;
        row.StatusText = result.Ok
            ? $"● {Tr.R(Lang.Sources.OkState)} · {result.Detail}"
            : $"● {Tr.R(Lang.Sources.FailState)} · {result.Detail}";
    }

    /// <summary>移除源(确认弹窗;M3U 移除会连带频道库,弹窗文案里说明)。</summary>
    [RelayCommand]
    private async Task RemoveRowAsync(SourceRowViewModel row)
    {
        var messageKey = row.KindCode == "m3u" ? Lang.Sources.RemovePlaylistMessage : Lang.Sources.RemoveMessage;
        var confirmed = await CVideoDialogs.ConfirmAsync(
            Tr.R(Lang.Sources.RemoveTitle),
            Tr.F(messageKey, row.Name),
            Tr.R(Lang.Confirm.Ok),
            Tr.R(Lang.Confirm.Cancel));
        if (!confirmed)
        {
            return;
        }

        var session = _shell.Session;
        switch (row.KindCode)
        {
            case "cms":
                session?.Resources.DeleteSource(row.Id);
                break;
            case "web":
                session?.NetworkCinema.DeleteWebSource(row.Id);
                break;
            default:
                session?.TV.DeletePlaylist(row.Id);
                break;
        }

        Rows.Remove(row);
        RefreshStats();
        _shell.StatusLine = Tr.F(Lang.Sources.RemovedFormat, row.Name);
    }

    private void RefreshStats()
    {
        OnPropertyChanged(nameof(MediaSourceCount));
        OnPropertyChanged(nameof(TvListCount));
        OnPropertyChanged(nameof(OkCount));
        OnPropertyChanged(nameof(LastProbeText));
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(Rows));
    }
}
