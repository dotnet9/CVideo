using Avalonia;
using CView.Shell;

namespace CVideo.App;

public static class Program
{
#if !ANDROID && !IOS
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        ShellProgram.ConfigureApp(AppBuilder.Configure<App>(), App.Product.AccentHex, App.Product.Id)
            .UsePlatformDetect()
            .LogToTrace();
#endif
}
