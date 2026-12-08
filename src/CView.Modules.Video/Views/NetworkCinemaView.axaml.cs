using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;
using CView.Modules.Video.Views;

namespace CView.Modules.Video.Views;

/// <summary>网络影院面板:CMS 源聚合海报墙、选源播放、关注与更新日历。</summary>
public partial class NetworkCinemaView : UserControl
{
    private NetworkCinemaViewModel? _vm;
    private bool _wired;

    public NetworkCinemaView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Wire(DataContext as NetworkCinemaViewModel);
    }

    private NetworkCinemaViewModel? Vm => DataContext as NetworkCinemaViewModel;

    private void Wire(NetworkCinemaViewModel? vm)
    {
        _vm = vm;
        if (vm is null)
        {
            return;
        }

        vm.BuildCategories();
        vm.Reload();
        if (!_wired)
        {
            _wired = true;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NetworkCinemaViewModel.Selected))
                {
                    LoadDetailPoster();
                }
            };
            // 网页源播放:直链带防盗链头,固定 libvlc,不走 Arc 路由。
            vm.WebPlayRequested += (_, request) =>
            {
                if (TopLevel.GetTopLevel(this) is not Window window)
                {
                    return;
                }

                _ = OpenWebPlayerAsync(request.Title, request.Url, request.Headers, window);
            };
        }

        // 播放事件 → 播放窗口(进度键直传,播放器落盘续看)。
        vm.PlayRequested += (_, request) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window window)
            {
                return;
            }

            _ = OpenPlayerAsync(request.Title, request.Url, request.ProgressKey, window);
        };
    }

    /// <summary>挂下一集(M44):分集点击时算好相邻集,播放窗口创建后附上;自动连播设置直读 cvideo 配置。</summary>
    private (string Title, Func<Task> Play)? _pendingNext;

    private void OnEpisodeClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || sender is not Avalonia.Controls.Button { DataContext: NCEpisodeItem episode })
        {
            return;
        }

        var episodes = _vm.Episodes;
        var index = episodes.IndexOf(episode);
        _pendingNext = null;
        if (index >= 0 && index + 1 < episodes.Count)
        {
            var next = episodes[index + 1];
            _pendingNext = (next.Episode.Title, (Func<Task>)(() => { _vm.PlayEpisode(next); return Task.CompletedTask; }));
        }

        _vm.PlayEpisode(episode);
    }

    /// <summary>网页源播放窗口:带请求头起播(进度暂不落库,网页源键与 CMS 不同构)。</summary>
    private async Task OpenWebPlayerAsync(string title, Uri source,
        IReadOnlyDictionary<string, string> headers, Window window)
    {
        if (Vm is null)
        {
            return;
        }

        var player = await PlayerViewModel.CreateAsync(Vm.PlayerFactory, title, source,
            persist: null, forceVlc: true, headers: headers);
        _ = new PlayerWindow(player).ShowDialog(window);
    }

    /// <summary>卡片单击进详情(由 NCItemViewModel 回调)。</summary>
    public async Task OpenDetailAsync(NCItemViewModel card)
    {
        if (Vm is not null)
        {
            await Vm.OpenDetailAsync(card);
        }
    }

    /// <summary>详情海报:条目海报 URL 懒加载(用 VM 的加载管线)。</summary>
    private void LoadDetailPoster()
    {
        if (_vm?.Selected is null || _vm.Selected.Item.Poster is null)
        {
            DetailPoster.Source = null;
            return;
        }

        _vm.LoadDetailPosterAsync(_vm.Selected.Item.Poster,
            bitmap => DetailPoster.Source = bitmap);
    }

    private void OnCloseDetailClicked(object? sender, RoutedEventArgs e) => _vm!.Selected = null;

    /// <summary>搜索框回车。</summary>
    private void OnSearchSubmitted(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not TKCode.Arc.SearchField field)
        {
            return;
        }

        Vm.SearchText = field.Text ?? string.Empty;
        _ = Vm.ApplyFiltersCommand.ExecuteAsync(null);
    }

    /// <summary>网页源搜索回车。</summary>
    private void OnWebSearchSubmitted(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not TKCode.Arc.SearchField field)
        {
            return;
        }

        Vm.WebSearchText = field.Text ?? string.Empty;
        _ = Vm.WebSearchCommand.ExecuteAsync(null);
    }

    /// <summary>网页源卡片单击进详情。</summary>
    private void OnWebCardTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        if (Vm is not null && sender is Avalonia.Controls.Border { DataContext: WebItemViewModel card })
        {
            _ = Vm.OpenWebItemCommand.ExecuteAsync(card);
        }
    }

    /// <summary>网页源分集点击播放。</summary>
    private void OnWebEpisodeClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is Avalonia.Controls.Button { DataContext: WebEpisodeItem episode })
        {
            _ = Vm.PlayWebEpisodeCommand.ExecuteAsync(episode);
        }
    }

    private async Task OpenPlayerAsync(string title, Uri source, string progressKey, Window window)
    {
        if (Vm is null)
        {
            return;
        }

        var player = await PlayerViewModel.CreateAsync(Vm.PlayerFactory, title, source,
            persist: (position, duration) => Vm.SaveProgress(progressKey, position, duration),
            autoNext: Vm.Settings.Load().AutoNextEpisode);
        if (_pendingNext is { } next)
        {
            _pendingNext = null;
            player.AttachNext(next.Title, next.Play);
        }

        _ = new PlayerWindow(player).ShowDialog(window);
    }
}
