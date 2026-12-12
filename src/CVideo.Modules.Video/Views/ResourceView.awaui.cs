using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;
using CVideo.Shell.Views;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.Views;

/// <summary>
/// 站点海报卡(旧 ResourceCardView 内联迁移):挂载即拉海报,按卡片 VM 自己的重渲染,单击进详情。
/// </summary>
public sealed partial class ResourceCard : Component
{
    /// <summary>卡 VM。</summary>
    public ResourceCardViewModel? Card { get; set; }

    private IDisposable? _bind;
    private ResourceCardViewModel? _bound;

    protected override void OnMount()
    {
        Bind();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _bind?.Dispose();
        _bind = null;
        _bound = null;
        base.OnUnmount();
    }

    protected override bool PropsEqual(Component other) =>
        other is ResourceCard o && ReferenceEquals(Card, o.Card);

    protected override void AdoptProps(Component other)
    {
        if (other is ResourceCard o)
        {
            Card = o.Card;
        }

        // 墙面重建后卡 VM 换新:重挂绑定并重查海报。
        if (!ReferenceEquals(_bound, Card))
        {
            Bind();
        }
    }

    void Bind()
    {
        _bind?.Dispose();
        _bind = null;
        _bound = Card;
        if (Card is not { } card)
        {
            return;
        }

        _bind = VmBinder.Attach(card, Invalidate);
        card.RequestPoster();
    }

    /// <summary>卡片节点:140×210 海报区(无海报露名称占位,右下备注角标)+ 名称与元信息。</summary>
    protected override Node Build()
    {
        var root = new Div
        {
            Class = "rv-card",
            OnClick = _ =>
            {
                if (Card is { } card)
                {
                    card.OpenDetail(card);
                }
            },
        };
        if (Card is not { } bound)
        {
            return root;
        }

        var cover = new Div { Class = "rv-cover" };
        cover.Children.Add(new AwAUI.UI.Text(bound.Name) { Class = "rv-covertitle" });
        if (bound.Poster is { } poster)
        {
            cover.Children.Add(new AwAUI.UI.Image
            {
                Source = AwAUI.UI.ImageSource.FromBitmap(poster),
                Style = "position:absolute;left:0;top:0;width:100%;height:100%;object-fit:cover;",
            });
        }

        if (bound.HasRemarks)
        {
            cover.Children.Add(new Div
            {
                Class = "rv-badge",
                Children = [new AwAUI.UI.Text(bound.Remarks) { Class = "rv-badgetext" }],
            });
        }

        root.Children.Add(cover);
        root.Children.Add(new Div
        {
            Class = "rv-cardbody",
            Children =
            [
                new AwAUI.UI.Text(bound.Name) { Class = "rv-cardtitle" },
                new AwAUI.UI.Text(bound.MetaLine) { Class = "rv-cardmeta" },
            ],
        });
        return root;
    }
}

/// <summary>网络资源面板:站点海报墙、详情分集与播放;播放事件在视图侧转成播放会话。</summary>
public partial class ResourceView
{
    private ResourceViewModel? _vm;
    private IDisposable? _vmBind;

    /// <summary>网络资源 VM(库切换重建模块时经 setter 重挂事件与绑定)。</summary>
    public ResourceViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value))
            {
                return;
            }

            DetachVm();
            _vm = value;
            if (IsMounted)
            {
                BindVm();
            }

            Invalidate();
        }
    }

    protected override void OnMount()
    {
        BindVm();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        DetachVm();
        base.OnUnmount();
    }

    void BindVm()
    {
        if (_vm is null)
        {
            return;
        }

        // VM PropertyChanged → UI 线程重渲染;播放事件 → 播放窗口。
        _vmBind = VmBinder.Attach(_vm, Invalidate);
        _vm.PlayRequested += OnPlayRequested;
    }

    void DetachVm()
    {
        if (_vm is not null)
        {
            _vm.PlayRequested -= OnPlayRequested;
        }

        _vmBind?.Dispose();
        _vmBind = null;
    }

    // —— 左栏:站点管理 ——

    /// <summary>点选资源站点行。</summary>
    void SelectSource(CVideo.Infrastructure.Resources.ResourceSource source)
    {
        if (_vm is { } vm)
        {
            vm.SelectedSource = source;
        }
    }

    /// <summary>站点行菜单删除:先选中再删(与底部删除按钮同一路径)。</summary>
    void DeleteSource(CVideo.Infrastructure.Resources.ResourceSource source)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        vm.SelectedSource = source;
        vm.DeleteSourceCommand.Execute(null);
    }

    void SetNewName(string value)
    {
        if (_vm is { } vm)
        {
            vm.NewName = value;
        }
    }

    void SetNewUrl(string value)
    {
        if (_vm is { } vm)
        {
            vm.NewUrl = value;
        }
    }

    /// <summary>站点清单导入:选 JSON 文件交 VM 规划入库。</summary>
    private async void ImportSources()
    {
        if (_vm is null || Root?.Host?.TopLevel is not { } window)
        {
            return;
        }

        var storage = window.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var json = new FilePickerFileType(Tr.R(Lang.Resource.CatalogFileType));
        json.Patterns.Add("*.json");
        var options = new FilePickerOptions { Title = Tr.R(Lang.Resource.ImportPickerTitle) };
        options.FileTypes.Add(json);
        var file = await storage.OpenFileAsync(options);
        if (file is { } picked)
        {
            await _vm.ImportSourcesFileAsync(picked.Path);
        }
    }

    /// <summary>站点清单导出:选保存位置交 VM 写 JSON。</summary>
    private async void ExportSources()
    {
        if (_vm is null || Root?.Host?.TopLevel is not { } window)
        {
            return;
        }

        var storage = window.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var json = new FilePickerFileType("资源清单");
        json.Patterns.Add("*.json");
        var file = await storage.SaveFileAsync(new FilePickerOptions
        {
            Title = Tr.R(Lang.Resource.ExportPickerTitle),
            SuggestedFileName = "cvideo-catalogResource.sources.json",
        });
        if (file?.Path is { Length: > 0 } path)
        {
            await _vm.ExportSourcesFileAsync(path);
        }
    }

    // —— 右栏:搜索 ——

    void SetSearch(string value)
    {
        if (_vm is { } vm)
        {
            vm.SearchText = value;
        }
    }

    // —— 详情播放 ——

    void OnPlayRequested(object? sender,
        (string Title, Uri Url, IReadOnlyList<ResourceEpisode> Playlist, ResourceEpisode Active) request) =>
        _ = OpenPlayerAsync(request);

    /// <summary>
    /// 分集播放:走共享播放器链路;m3u8 与不可直读的直链由路由落 libvlc,
    /// mp4/mov 等直链在本机 Media Foundation 可解时走直读。播放进独立播放窗(带选集右栏);
    /// 单窗平台由壳层回落内嵌层。右栏选集点按回调直接走 PlayEpisode(再进本链路换窗)。
    /// </summary>
    private async Task OpenPlayerAsync(
        (string Title, Uri Url, IReadOnlyList<ResourceEpisode> Playlist, ResourceEpisode Active) request)
    {
        var player = await PlayerViewModel.CreateAsync(request.Title, request.Url);
        var subtitle = _vm is { } vm && vm.SelectedCard is { } card
            ? $"{card.Name} · {vm.PlayGroups.FirstOrDefault(g => g.Episodes.Contains(request.Active))?.Name}"
            : string.Empty;
        var entries = request.Playlist
            .Select(e => (e.Title, (Func<Task>)(() =>
            {
                _vm?.PlayEpisode(e);
                return Task.CompletedTask;
            })))
            .ToList();
        var activeIndex = 0;
        for (var i = 0; i < request.Playlist.Count; i++)
        {
            if (request.Playlist[i] == request.Active)
            {
                activeIndex = i;
                break;
            }
        }

        player.AttachEpisodes(subtitle, entries, activeIndex);
        _vm?.OpenPlayer?.Invoke(player);
    }
}
