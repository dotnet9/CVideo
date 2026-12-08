using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace CVideo.App.Platforms.Android;

/// <summary>
/// Android Application 注册类(必须独立于 App:XA 以 android:name 指到本类,
/// AppBuilder 虚方法在 AvaloniaAndroidApplication 上;壳层视图走 MainViewFactory)。
/// </summary>
[Application]
public class Application : AvaloniaAndroidApplication<App>
{
    protected Application(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) =>
        CView.Shell.ShellProgram.ConfigureApp(builder).LogToTrace();
}
