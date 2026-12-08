using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;
using CView.Content.Resources;
using MenuEntryClickedEventArgs = TKCode.Arc.MenuEntryClickedEventArgs;

using Lang = CView.Modules.Video.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Modules.Video.Views;

/// <summary>网络资源面板:站点海报墙、详情分集与播放。</summary>
public partial class ResourceView : UserControl
{
    private ResourceViewModel? Vm => DataContext as ResourceViewModel;

    public ResourceView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (Vm is not null)
            {
                Vm.PlayRequested -= OnPlayRequested;
                Vm.PlayRequested += OnPlayRequested;
            }
        };
    }

    private void OnEpisodeClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Control { DataContext: ResourceEpisode episode })
        {
            return;
        }

        Vm.PlayEpisode(episode);
    }

    /// <summary>点选资源站点行。</summary>
    private void OnSourceClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is TKCode.Arc.Button { DataContext: CView.Infrastructure.Resources.ResourceSource source })
        {
            Vm.SelectedSource = source;
        }
    }

    /// <summary>站点右键菜单:先选中再删除(与底部删除按钮同一路径)。菜单面挂在站点行上,菜单行的 DataContext 就是那一行的站点。</summary>
    private void OnDeleteSourceMenuItemClicked(object? sender, MenuEntryClickedEventArgs e)
    {
        if (Vm is not null && e.Entry.DataContext is CView.Infrastructure.Resources.ResourceSource source)
        {
            Vm.SelectedSource = source;
            Vm.DeleteSourceCommand.Execute(null);
        }
    }

    /// <summary>演员芯片的 ☆/♥:切换该演员关注。</summary>
    private void OnActorFollowClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is Avalonia.Controls.Button { DataContext: ResourceActorViewModel actor })
        {
            Vm.ToggleActorFollow(actor.Name);
        }
    }

    private void OnCloseActorClicked(object? sender, RoutedEventArgs e) => Vm?.CloseActor();

    private async void OnSourcesImportClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || Vm is null)
        {
            return;
        }

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Tr.R(Lang.Resource.ImportPickerTitle),
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Tr.R(Lang.Resource.CatalogFileType)) { Patterns = ["*.json"] }],
        });

        if (files.Count > 0)
        {
            await Vm.ImportSourcesFileAsync(files[0].Path.LocalPath);
        }
    }

    private async void OnSourcesExportClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || Vm is null)
        {
            return;
        }

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Tr.R(Lang.Resource.ExportPickerTitle),
            SuggestedFileName = "cview-catalogResource.sources.json",
            FileTypeChoices = [new FilePickerFileType("资源清单") { Patterns = ["*.json"] }],
        });

        if (file?.Path.LocalPath is { } path)
        {
            await Vm.ExportSourcesFileAsync(path);
        }
    }

    /// <summary>
    /// 分集播放:走共享播放器链路;m3u8 与不可直读的直链由路由落 libvlc,
    /// mp4/mov 等直链在本机 Media Foundation 可解时走 Arc 直读。
    /// </summary>
    private void OnPlayRequested(object? sender, (string Title, Uri Url) request)
    {
        if (TopLevel.GetTopLevel(this) is not Window window || Vm is null)
        {
            return;
        }

        _ = OpenPlayerAsync(request.Title, request.Url, window);
    }

    private async Task OpenPlayerAsync(string title, Uri source, Window window)
    {
        var player = await PlayerViewModel.CreateAsync(Vm!.PlayerFactory, title, source);
        _ = AppDialogs.ShowModalAsync(window, new PlayerWindow(player));
    }
}
