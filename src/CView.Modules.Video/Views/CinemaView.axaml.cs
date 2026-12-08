using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;

using Lang = CView.Modules.Video.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Modules.Video.Views;

/// <summary>影院面板:海报墙浏览、详情侧栏与播放;详情静态文本与图片在此接线。</summary>
public partial class CinemaView : UserControl
{
    private CinemaViewModel? _vm;
    private bool _wired;

    public CinemaView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Wire(DataContext as CinemaViewModel);
    }

    private void Wire(CinemaViewModel? vm)
    {
        _vm = vm;
        if (vm is null)
        {
            return;
        }

        if (!_wired)
        {
            _wired = true;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CinemaViewModel.Selected))
                {
                    ShowDetail(vm.Selected);
                }
            };
            // 播放统一走外壳管线(GalleryAppViewModel.PlayFile):本地直放,网盘行走云缓存。
        }

        ShowDetail(vm.Selected);
    }

    private CinemaCardViewModel? _detailCard;

    private void ShowDetail(CinemaCardViewModel? card)
    {
        _detailCard = card;
        if (card is null || _vm is null)
        {
            return;
        }

        DetailTitle.Text = card.IsSeries || card.Year is null ? card.Title : $"{card.Title} ({card.Year})";
        DetailMeta.Text = card.Matched ? card.MetaLine : Tr.F(Lang.Cinema.MetaUnmatchedFormat, card.MetaLine);
        DetailGenres.Text = card.GenresText ?? string.Empty;
        DetailOverview.Text = string.IsNullOrEmpty(card.Overview)
            ? Tr.R(Lang.Cinema.NoOverview)
            : card.Overview;
        PlayButton.Content = card.PlayButtonText;
        FavButton.Content = card.FavoriteText;
        WantButton.Content = card.WantText;
        RateButton.Content = card.MyRatingText;

        DetailPoster.Source = null;
        DetailBackdrop.Source = null;
        _vm.LoadImageAsync(card.PosterPath, bitmap => DetailPoster.Source = bitmap);
        _vm.LoadImageAsync(card.BackdropPath, bitmap => DetailBackdrop.Source = bitmap);
    }

    private async void OnScanClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || _vm is null)
        {
            return;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Tr.R(Lang.Cinema.PickerTitle),
            AllowMultiple = false,
        });

        if (folders.Count > 0)
        {
            await _vm.ScanFolderAsync(folders[0].Path.LocalPath);
        }
    }

    private void OnPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Selected is { } card)
        {
            _vm.PlayEpisode(card.ResumeTarget ?? card.Episodes[0]);
        }
    }

    private void OnRematchClicked(object? sender, RoutedEventArgs e) => _vm?.OpenRematchCommand.Execute(null);

    private void OnExportNfoClicked(object? sender, RoutedEventArgs e) => _vm?.ExportNfoCommand.Execute(null);

    private void OnFavClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Selected is { } card)
        {
            _vm.ToggleFavorite(card);
            FavButton.Content = card.FavoriteText;
        }
    }

    private void OnWantClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Selected is { } card)
        {
            _vm.ToggleWant(card);
            WantButton.Content = card.WantText;
        }
    }

    /// <summary>个人星级:Tag 携带 1-5;「我的 ★n」按钮 = 清除。</summary>
    private void OnRateClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Selected is { } card && sender is Avalonia.Controls.Button { Tag: string text }
            && int.TryParse(text, out var rating))
        {
            _vm.SetMyRating(card, rating);
            RateButton.Content = card.MyRatingText;
        }
    }

    private void OnClearRatingClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm?.Selected is { } card && card.MyRating > 0)
        {
            _vm.SetMyRating(card, 0);
            RateButton.Content = card.MyRatingText;
        }
    }

    /// <summary>点演员头像:进 TA 的作品页。</summary>
    private void OnCastClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is not null && sender is Avalonia.Controls.Button { DataContext: CView.Content.Cinema.TmdbCastMember member })
        {
            _vm.OpenActor(member.Name);
        }
    }

    private void OnCloseActorClicked(object? sender, RoutedEventArgs e) => _vm?.CloseActor();

    /// <summary>手动换海报(M50):本地图片复制入库并锁定,TMDB 刮削不再覆写。</summary>
    private async void OnChangePosterClicked(object? sender, RoutedEventArgs e)
    {
        if (_detailCard is null || _vm is null || TopLevel.GetTopLevel(this) is not Window window)
        {
            return;
        }

        var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp"] }],
        });
        if (files.Count == 0)
        {
            return;
        }

        var overridePath = await _vm.CopyPosterAsync(files[0].Path.LocalPath);
        _vm.SetPosterOverride(_detailCard.Head.FilePath, overridePath);
        _detailCard.PosterPath = overridePath;
        _vm.LoadImageAsync(overridePath, bitmap => DetailPoster.Source = bitmap);
    }

    /// <summary>恢复默认海报:解锁并清掉手动副本,刷回 TMDB 海报。</summary>
    private void OnResetPosterClicked(object? sender, RoutedEventArgs e)
    {
        if (_detailCard is null || _vm is null)
        {
            return;
        }

        _vm.SetPosterOverride(_detailCard.Head.FilePath, null);
        _detailCard.PosterPath = _detailCard.Head.PosterPath;
        _vm.LoadImageAsync(_detailCard.PosterPath, bitmap => DetailPoster.Source = bitmap);
    }

    private void OnCloseDetailClicked(object? sender, RoutedEventArgs e) => _vm!.Selected = null;

    /// <summary>列表行按下:选中进详情。</summary>
    private void OnListRowClicked(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        if (_vm is not null && sender is Border { DataContext: CinemaCardViewModel card })
        {
            _vm.Selected = card;
        }
    }

    /// <summary>列表行双击:选中并起播第一集。</summary>
    private void OnListRowDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Border { DataContext: CinemaCardViewModel card })
        {
            return;
        }

        _vm.Selected = card;
        _vm.PlayEpisode(card.ResumeTarget ?? card.Episodes[0]);
        e.Handled = true;
    }

    /// <summary>搜索框回车。</summary>
    private void OnSearchSubmitted(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is TKCode.Arc.SearchField { Text: { } keyword })
        {
            if (sender is TKCode.Arc.SearchField field)
            {
                _vm!.SearchText = field.Text ?? string.Empty;
            }

            _vm?.ApplyFiltersCommand.Execute(null);
        }
    }
}
