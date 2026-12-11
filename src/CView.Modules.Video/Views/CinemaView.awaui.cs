using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell;
using CVideo.Shell.Ui;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.Views;

/// <summary>影院面板:海报墙浏览、详情侧栏与播放;详情静态文本声明式取自卡片,海报/背景图经懒加载管线回填。</summary>
public partial class CinemaView
{
    /// <summary>详情背景图(封面横图)内联样式。</summary>
    public const string BackdropImgStyle =
        "width:100%;height:150px;border-radius:8px;object-fit:cover;background-color:var(--muted);";

    /// <summary>详情海报图内联样式。</summary>
    public const string DetailPosterImgStyle =
        "width:120px;min-height:180px;border-radius:6px;object-fit:contain;background-color:var(--muted);flex-shrink:0;";

    /// <summary>个人星级按钮值(★1-★5)。</summary>
    public static readonly int[] StarValues = [1, 2, 3, 4, 5];

    private readonly State<Bitmap?> _detailPoster = new((Bitmap?)null);
    private readonly State<Bitmap?> _detailBackdrop = new((Bitmap?)null);
    private CinemaViewModel? _vm;
    private IDisposable? _vmBind;

    /// <summary>影院面板 VM(库切换重建模块时经 setter 重挂事件与绑定)。</summary>
    public CinemaViewModel? Vm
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

    /// <summary>详情海报位图源(未加载为 null)。</summary>
    public AwAUI.UI.ImageSource? DetailPosterSrc =>
        _detailPoster.Value is { } bitmap ? AwAUI.UI.ImageSource.FromBitmap(bitmap) : null;

    /// <summary>详情背景图位图源(未加载为 null)。</summary>
    public AwAUI.UI.ImageSource? DetailBackdropSrc =>
        _detailBackdrop.Value is { } bitmap ? AwAUI.UI.ImageSource.FromBitmap(bitmap) : null;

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

        // VM PropertyChanged → UI 线程重渲染;详情图另听 Selected 变化。
        _vmBind = VmBinder.Attach(_vm, Invalidate);
        _vm.PropertyChanged += OnVmPropertyChanged;
        RefreshDetailImages();
    }

    void DetachVm()
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }

        _vmBind?.Dispose();
        _vmBind = null;
    }

    void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CinemaViewModel.Selected))
        {
            AwUi.Post(RefreshDetailImages);
        }
    }

    /// <summary>详情海报/背景:条目 URL 走 VM 的懒加载管线(内存缓存 → 本地 → 网络)。</summary>
    void RefreshDetailImages()
    {
        _detailPoster.Value = null;
        _detailBackdrop.Value = null;
        if (_vm?.Selected is not { } card)
        {
            return;
        }

        _vm.LoadImageAsync(card.PosterPath, bitmap => _detailPoster.Value = bitmap);
        _vm.LoadImageAsync(card.BackdropPath, bitmap => _detailBackdrop.Value = bitmap);
    }

    // —— 详情文案:声明式取自选中卡 ——

    /// <summary>标题:剧集或无年份只显标题,否则带年份。</summary>
    public string DetailTitle(CinemaCardViewModel card) =>
        card.IsSeries || card.Year is null ? card.Title : $"{card.Title} ({card.Year})";

    /// <summary>元信息:未匹配时带提示后缀。</summary>
    public string DetailMeta(CinemaCardViewModel card) =>
        card.Matched ? card.MetaLine : Tr.F(Lang.Cinema.MetaUnmatchedFormat, card.MetaLine);

    /// <summary>简介:空回落占位文案。</summary>
    public string DetailOverview(CinemaCardViewModel card) =>
        string.IsNullOrEmpty(card.Overview) ? Tr.R(Lang.Cinema.NoOverview) : card.Overview;

    /// <summary>演员头像占位:名字首字。</summary>
    public string Initial(string? name) => name is { Length: > 0 } text ? text[..1] : "?";

    // —— 顶栏 ——

    /// <summary>扫描目录:选文件夹即入库。</summary>
    private async void ScanFolder()
    {
        if (_vm is null || Root?.Host?.TopLevel is not { } window)
        {
            return;
        }

        var folder = await window.StorageProvider?.OpenFolderAsync(new FilePickerOptions
        {
            Title = Tr.R(Lang.Cinema.PickerTitle),
        });
        if (folder is { } picked)
        {
            await _vm.ScanFolderAsync(picked.Path);
        }
    }

    /// <summary>TMDB Key 浮层输入。</summary>
    void SetTmdbKey(string value)
    {
        if (_vm is { } vm)
        {
            vm.TmdbApiKey = value;
        }
    }

    /// <summary>搜索框:回车提交即套筛选。</summary>
    void SetSearch(string value)
    {
        if (_vm is { } vm)
        {
            vm.SearchText = value;
        }
    }

    void SubmitSearch(string value)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        vm.SearchText = value;
        vm.ApplyFiltersCommand.Execute(null);
    }

    // —— 详情操作 ——

    void PlaySelected()
    {
        if (_vm?.Selected is { } card)
        {
            _vm.PlayEpisode(card.ResumeTarget ?? card.Episodes[0]);
        }
    }

    void ToggleFav()
    {
        if (_vm?.Selected is { } card)
        {
            _vm.ToggleFavorite(card);
            Invalidate();
        }
    }

    void ToggleWant()
    {
        if (_vm?.Selected is { } card)
        {
            _vm.ToggleWant(card);
            Invalidate();
        }
    }

    /// <summary>个人星级:整系列同分。</summary>
    void Rate(CinemaCardViewModel card, int rating) => _vm?.SetMyRating(card, rating);

    /// <summary>「我的 ★n」按钮 = 清除。</summary>
    void ClearRating()
    {
        if (_vm?.Selected is { } card && card.MyRating > 0)
        {
            _vm.SetMyRating(card, 0);
        }
    }

    void CloseDetail()
    {
        if (_vm is { } vm)
        {
            vm.Selected = null;
        }
    }

    /// <summary>手动换海报(M50):本地图片复制入库并锁定,TMDB 刮削不再覆写。</summary>
    private async void ChangePoster()
    {
        if (_vm?.Selected is not { } card || Root?.Host?.TopLevel is not { } window)
        {
            return;
        }

        var storage = window.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var images = new FilePickerFileType("图片");
        foreach (var pattern in new[] { "*.jpg", "*.jpeg", "*.png", "*.webp" })
        {
            images.Patterns.Add(pattern);
        }

        var options = new FilePickerOptions { Title = Tr.R(Lang.Cinema.ChangePosterHint) };
        options.FileTypes.Add(images);
        var file = await storage.OpenFileAsync(options);
        if (file is null)
        {
            return;
        }

        var overridePath = await _vm.CopyPosterAsync(file.Path);
        _vm.SetPosterOverride(card.Head.FilePath, overridePath);
        card.PosterPath = overridePath;
        _vm.LoadImageAsync(overridePath, bitmap => _detailPoster.Value = bitmap);
        Invalidate();
    }

    /// <summary>恢复默认海报:解锁并清掉手动副本,刷回 TMDB 海报。</summary>
    void ResetPoster()
    {
        if (_vm?.Selected is not { } card)
        {
            return;
        }

        _vm.SetPosterOverride(card.Head.FilePath, null);
        card.PosterPath = card.Head.PosterPath;
        _vm.LoadImageAsync(card.PosterPath, bitmap => _detailPoster.Value = bitmap);
        Invalidate();
    }

    // —— 列表视图 ——

    /// <summary>列表行双击:选中并起播续播集/第一集。</summary>
    void PlayListRow(CinemaCardViewModel card)
    {
        if (_vm is not { } vm)
        {
            return;
        }

        vm.Selected = card;
        vm.PlayEpisode(card.ResumeTarget ?? card.Episodes[0]);
    }
}
