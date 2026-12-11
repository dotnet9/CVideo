using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Shadcn;

using Button = AwAUI.Shadcn.Button;
using Checkbox = AwAUI.Shadcn.Checkbox;
using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.Views;

/// <summary>
/// 欢迎窗工厂:打开图库或走建库向导(选模块与缩略图档位);图库就绪由宿主关闭。
/// Logo 由宿主可选注入(产品输出目录 Assets/logo.png)。
/// </summary>
public static class WelcomeWindow
{
    /// <summary>构造欢迎窗(未显示);宿主调 ShowCentered 弹出。</summary>
    public static Window Create(ShellViewModel? vm, string? logoPath = null) =>
        new(new WindowOptions
        {
            Title = vm?.WelcomeWindowTitle ?? string.Empty,
            Size = new Size(560, 640),
            Resizable = false,
            MinWidth = 560,
            MaxWidth = 560,
            MinHeight = 640,
            MaxHeight = 640,
        })
        {
            Content = new WelcomeContent(vm, logoPath),
        };

    /// <summary>宿主中心弹出(模态)。</summary>
    public static void ShowCentered(this Window window, Window owner)
    {
        window.Options.Owner = owner.Host?.Window;
        window.Options.IsModal = true;
        window.Options.StartupLocation = WindowStartupLocation.CenterOwner;
        window.Show();
    }

    /// <summary>欢迎内容:launcher(打开/新建)与 wizard(模块+档位)两块面板。</summary>
    private sealed partial class WelcomeContent : Component
    {
        private readonly State<int> _pane = new(0); // 0=launcher 1=wizard
        private readonly State<int> _profile = new(1);
        private IDisposable? _vmBind;
        private readonly ShellViewModel? _vm;
        private readonly string? _logoPath;

        public WelcomeContent(ShellViewModel? vm, string? logoPath)
        {
            _vm = vm;
            _logoPath = logoPath;
        }

        private ShellViewModel? Vm => _vm;

        private void CloseSelf() => Root?.Host?.TopLevel?.Close();

    /// <summary>忽略异步结果(按钮回调内的 fire-and-forget)。</summary>
    private static void Ignore(Task task) => _ = task;

        protected override void OnMount()
        {
            _vmBind = VmBinder.Attach(Vm, Invalidate);
            _profile.Value = Vm?.ThumbProfileIndex ?? 1;
            base.OnMount();
        }

        protected override void OnUnmount()
        {
            _vmBind?.Dispose();
            _vmBind = null;
            base.OnUnmount();
        }

        protected override Node Build()
        {
            var vm = Vm;
            if (vm is null)
            {
                return new Div();
            }

            var children = new NodeList();
            if (_logoPath is { } logo && File.Exists(logo))
            {
                try
                {
                    children.Add(new Image { Source = ImageSource.FromBitmap(ImageDecoder.Load(logo)), Class = "wc-logo", Alt = "logo" });
                }
                catch
                {
                    // 资源缺失不拦欢迎窗(快照工具等无资产场景)。
                }
            }

            children.Add(new Text(vm.WelcomeBrand) { Class = "wc-brand" });
            children.Add(new Text(vm.WelcomeTagline) { Class = "wc-tagline" });
            children.Add(new Separator { Class = "wc-sep" });

            if (_pane.Value == 0)
            {
                children.Add(new Div
                {
                    Class = "wc-launcher",
                    Children =
                    [
                        new Button { Class = "wc-bigbtn", OnClick = _ => { Ignore(OpenLibraryAsync()); }, Children = [new Text(vm.WelcomeOpenLabel)] },
                        new Button { Class = "wc-bigbtn", Variant = ButtonVariant.Secondary, OnClick = _ => _pane.Value = 1, Children = [new Text(vm.WelcomeCreateLabel)] },
                        new Text(vm.WelcomeHint) { Class = "wc-hint" },
                    ],
                });
            }
            else
            {
                var wizard = new NodeList();
                if (vm.HasWizardOptions)
                {
                    wizard.Add(new Text(vm.WizardHeadline) { Class = "wc-headline" });
                    wizard.Add(new Text(Tr.R(Lang.Welcome.WizardHint)) { Class = "wc-hint2" });
                    if (vm.HasGalleryModule)
                    {
                        wizard.Add(new Div { Class = "wc-check", Children = [new Checkbox { Checked = true, Disabled = true }, new Text(vm.GalleryRowLabel)] });
                    }

                    foreach (var option in vm.WizardOptions)
                    {
                        var opt = option;
                        wizard.Add(new Div
                        {
                            Key = opt,
                            Class = "wc-check",
                            Children =
                            [
                                new Checkbox { Checked = opt.IsChecked, CheckedChanged = v => opt.IsChecked = v },
                                new Text(opt.Label),
                            ],
                        });
                    }
                }

                var profiles = new Div { Class = "wc-profiles" };
                for (var i = 0; i < 3; i++)
                {
                    var index = i;
                    var label = i switch
                    {
                        0 => Tr.R(Lang.Welcome.ProfileSpace),
                        2 => Tr.R(Lang.Welcome.ProfileBig),
                        _ => Tr.R(Lang.Welcome.ProfileBalanced),
                    };
                    profiles.Children.Add(new Button
                    {
                        Variant = _profile.Value == index ? ButtonVariant.Default : ButtonVariant.Ghost,
                        Size = ButtonSize.Sm,
                        OnClick = _ => { _profile.Value = index; },
                        Children = [new Text(label)],
                    });
                }

                wizard.Add(new Text(Tr.R(Lang.Welcome.ThumbProfileTitle)) { Class = "wc-headline2" });
                wizard.Add(profiles);
                wizard.Add(new Div
                {
                    Class = "wc-wizactions",
                    Children =
                    [
                        new Button { Variant = ButtonVariant.Ghost, Class = "wc-back", OnClick = _ => _pane.Value = 0, Children = [new Text(Tr.R(Lang.Welcome.Back))] },
                        new Button { Class = "wc-create", OnClick = _ => { Ignore(CreateLibraryAsync()); }, Children = [new Text(Tr.R(Lang.Welcome.Create))] },
                    ],
                });

                children.Add(new Div { Class = "wc-wizard", Children = wizard });
            }

            children.Add(new Text(Tr.R(Lang.Welcome.Footer)) { Class = "wc-footer" });
            return new ScrollArea { Class = "wc-root", Children = [new Div { Class = "wc-stack", Children = children }] };
        }

        private async Task OpenLibraryAsync()
        {
            if (Root?.Host?.TopLevel is not { } window || Vm is not { } vm)
            {
                return;
            }

            var storage = window.StorageProvider;
            var folder = storage is null ? null : await storage.OpenFolderAsync(new FilePickerOptions
            {
                Title = Tr.R(Lang.Picker.PhotoFolderOpen),
            });
            if (folder is null)
            {
                return;
            }

            vm.SaveAppSettings();
            await vm.OpenLibraryAsync(folder.Path);
            CloseSelf();
        }

        private async Task CreateLibraryAsync()
        {
            if (Root?.Host?.TopLevel is not { } window || Vm is not { } vm)
            {
                return;
            }

            var storage = window.StorageProvider;
            var folder = storage is null ? null : await storage.OpenFolderAsync(new FilePickerOptions
            {
                Title = Tr.R(Lang.Picker.CreateLocation),
            });
            if (folder is null)
            {
                return;
            }

            var path = folder.Path;
            Directory.CreateDirectory(path);
            vm.ThumbProfileIndex = _profile.Value;
            vm.SaveAppSettings();
            await vm.OpenLibraryAsync(path);
            CloseSelf();
        }
    }
}
