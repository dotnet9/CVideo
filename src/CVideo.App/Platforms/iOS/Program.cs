using UIKit;

namespace CVideo.App.Platforms.iOS;

public static class Program
{
    /// <summary>iOS 入口:UIKit 主循环起 AppDelegate(AvaloniaAppDelegate 负责 AppBuilder 与运行)。</summary>
    public static void Main(string[] args) =>
        UIApplication.Main(args, null, nameof(AppDelegate));
}
