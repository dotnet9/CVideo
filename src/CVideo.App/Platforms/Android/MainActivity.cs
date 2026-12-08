using Avalonia.Android;

namespace CVideo.App.Platforms.Android;

/// <summary>
/// Android 入口:非泛型壳(视图来自 Application 生命周期的 MainViewFactory;
/// AppBuilder 在同目录 Application.cs 的 AvaloniaAndroidApplication 上)。
/// </summary>
[Activity(MainLauncher = true, Label = "包场")]
public class MainActivity : AvaloniaMainActivity
{
}
