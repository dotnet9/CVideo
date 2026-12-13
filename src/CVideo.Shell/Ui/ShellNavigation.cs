using AwAUI.Platform;
using AwAUI.UI;
using CVideo.Shell.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Ui;

/// <summary>
/// 侧栏行的点击路由(壳层通用侧栏与产品侧栏共用,行上只带一个键):
/// <c>action:</c> 开头的交产品钩子 <see cref="ShellViewModel.RunSidebarAction" />;库操作子项(welcome / rescan / addlibrary / addsource)各自路由;
/// 其余按键当模块键导航。
/// </summary>
public static class ShellNavigation
{
    /// <summary>激活一行。<paramref name="window" /> 是宿主窗口(弹目录选择器用其 StorageProvider)。</summary>
    public static async Task ActivateAsync(ShellViewModel vm, Window? window, string key)
    {
        if (key.StartsWith("action:", StringComparison.Ordinal))
        {
            vm.RunSidebarAction(key["action:".Length..]);
            return;
        }

        if (key.StartsWith("channel:", StringComparison.Ordinal))
        {
            // 顶部频道语义(电影/电视剧/动漫/综艺等,带预置筛选):落产品频道承接。
            await vm.NavigateToChannelAsync(key["channel:".Length..]);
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
                await ChooseLibraryAsync(vm, window);
                break;
            case "addsource":
                // 产品自定义「添加在线源」:Prompt 输入源地址 → 产品钩子建源拉取。
                var url = await CVideoDialogs.PromptAsync(
                    Tr.R(Lang.Sidebar.AddOnlineSource), string.Empty,
                    Tr.R(Lang.Sidebar.AddOnlineSource), Tr.R(Lang.Sidebar.Cancel));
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
    public static async Task ChooseLibraryAsync(ShellViewModel vm, Window? window)
    {
        var storage = window?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var folder = await storage.OpenFolderAsync(new FilePickerOptions
        {
            Title = Tr.R(Lang.Picker.PhotoFolder),
        });

        if (folder is not null)
        {
            await vm.OpenLibraryAsync(folder.Path);
        }
    }
}
