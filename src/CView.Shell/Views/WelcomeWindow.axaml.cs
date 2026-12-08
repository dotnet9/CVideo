using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CView.Shell.ViewModels;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views;

/// <summary>欢迎窗:打开图库或走建库向导(选模块与缩略图档位);图库就绪自动关闭。</summary>
public partial class WelcomeWindow : Window
{
    private ShellViewModel? Vm => DataContext as ShellViewModel;

    public WelcomeWindow()
    {
        InitializeComponent();
        HighlightProfile(1);
        if (Vm is not null)
        {
            HighlightProfile(Vm.ThumbProfileIndex);
            LoadProductAssets(Vm.Product);
        }
    }

    /// <summary>品牌图标/欢迎页 logo 在宿主装配里,按产品声明的装配名加载(缺省静默)。</summary>
    private void LoadProductAssets(ShellProduct product)
    {
        if (product.AssetAssembly is not { } asm)
        {
            return;
        }

        try
        {
            using var iconStream = Avalonia.Platform.AssetLoader.Open(
                new Uri($"avares://{asm}/Assets/logo.ico"));
            Icon = new WindowIcon(iconStream);
            using var logoStream = Avalonia.Platform.AssetLoader.Open(
                new Uri($"avares://{asm}/Assets/logo.png"));
            LogoImage.Source = new Avalonia.Media.Imaging.Bitmap(logoStream);
        }
        catch (Exception)
        {
            // 资源缺失不拦欢迎窗(快照工具等无资产场景)。
        }
    }

    private async void OnOpenClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || Vm is null)
        {
            return;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Tr.R(Lang.Picker.PhotoFolderOpen),
            AllowMultiple = false,
        });
        if (folders.Count == 0)
        {
            return;
        }

        Vm.SaveAppSettings();
        await Vm.OpenLibraryAsync(folders[0].Path.LocalPath);
        Close();
    }

    private void OnNewClicked(object? sender, RoutedEventArgs e)
    {
        LauncherPane.IsVisible = false;
        WizardPane.IsVisible = true;
    }

    private void OnWizardBackClicked(object? sender, RoutedEventArgs e)
    {
        WizardPane.IsVisible = false;
        LauncherPane.IsVisible = true;
    }

    private void OnProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Avalonia.Controls.Button button)
        {
            return;
        }

        Vm.ThumbProfileIndex = button.Name switch
        {
            nameof(ProfileSpace) => 0,
            nameof(ProfileBig) => 2,
            _ => 1,
        };
        HighlightProfile(Vm.ThumbProfileIndex);
    }

    private void HighlightProfile(int index)
    {
        ProfileSpace.Variant = index == 0 ? TKCode.Arc.ButtonVariant.Primary : TKCode.Arc.ButtonVariant.Ghost;
        ProfileBalanced.Variant = index == 1 ? TKCode.Arc.ButtonVariant.Primary : TKCode.Arc.ButtonVariant.Ghost;
        ProfileBig.Variant = index == 2 ? TKCode.Arc.ButtonVariant.Primary : TKCode.Arc.ButtonVariant.Ghost;
    }

    private async void OnCreateClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } topLevel || Vm is null)
        {
            return;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Tr.R(Lang.Picker.CreateLocation),
            AllowMultiple = false,
        });
        if (folders.Count == 0)
        {
            return;
        }

        var path = folders[0].Path.LocalPath;
        Directory.CreateDirectory(path);
        Vm.SaveAppSettings();
        await Vm.OpenLibraryAsync(path);
        Close();
    }
}
