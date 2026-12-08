using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CView.Shell.ViewModels;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views;

/// <summary>
/// 侧栏行的点击路由(壳层通用侧栏与产品自绘侧栏共用,行上只带一个键):
/// <c>action:</c> 开头的交产品钩子 <see cref="ShellViewModel.RunSidebarAction" />;库操作子项(welcome / rescan / addlibrary / addsource)各自路由;
/// 其余按键当模块键导航。
/// </summary>
public static class ShellNavigation
{
    /// <summary>激活一行。<paramref name="source" /> 是发起点击的控件(弹目录选择器时从它找 TopLevel)。</summary>
    public static async Task ActivateAsync(ShellViewModel vm, Visual source, string key)
    {
        if (key.StartsWith("action:", StringComparison.Ordinal))
        {
            vm.RunSidebarAction(key["action:".Length..]);
            return;
        }

        switch (key)
        {
            case "welcome":
                vm.OpenWelcomeCommand.Execute(null);
                break;
            case "rescan":
                await vm.RescanAsync();
                break;
            case "addlibrary":
                // 产品自定义「添加本地…」:选目录即开库(换库同路)。
                await ChooseLibraryAsync(vm, source);
                break;
            case "addsource":
                // 产品自定义「添加在线源」:Prompt 输入源地址 → 产品钩子建源拉取。
                var url = await PromptWindow.ShowAsync(
                    Tr.R(Lang.Sidebar.AddOnlineSource), string.Empty, source,
                    okText: Tr.R(Lang.Sidebar.AddOnlineSource), cancelText: Tr.R(Lang.Sidebar.Cancel));
                if (url is not null)
                {
                    vm.RunSidebarAction($"addsource:{url}");
                }

                break;
            default:
                await vm.NavigateToAsync(key);
                break;
        }
    }

    /// <summary>选目录并开库。</summary>
    public static async Task ChooseLibraryAsync(ShellViewModel vm, Visual source)
    {
        // UserControl 不带 StorageProvider,从宿主 TopLevel 取(移动端也是同一入口)。
        if (TopLevel.GetTopLevel(source) is not { } topLevel)
        {
            return;
        }

        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Tr.R(Lang.Picker.PhotoFolder),
            AllowMultiple = false,
        });

        if (folders.Count > 0)
        {
            await vm.OpenLibraryAsync(folders[0].Path.LocalPath);
        }
    }
}
