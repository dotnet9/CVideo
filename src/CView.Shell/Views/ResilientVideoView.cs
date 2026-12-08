using System.IO;
using Avalonia.Controls;
using Avalonia.Logging;
using LibVLCSharp.Avalonia;

namespace CView.Shell.Views;

/// <summary>
/// 带诊断的 VideoView:NativeControlHost 建宿主失败(WS 子窗口创建被拒)时不再炸掉整个进程,
/// 落盘真实错误与挂载上下文到 %TEMP%\cview-nativehost.log,画面区留空(视频不可播但应用存活)。
/// </summary>
public class ResilientVideoView : LibVLCSharp.Avalonia.VideoView
{
    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        try
        {
            base.OnAttachedToVisualTree(e);
        }
        catch (Exception ex)
        {
            Log(ex, e);
        }
    }

    private void Log(Exception ex, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        try
        {
            var top = TopLevel.GetTopLevel(this);
            var line =
                $"{DateTime.Now:HH:mm:ss.fff} attach FAILED{Environment.NewLine}" +
                $"  top-level: {top?.GetType().Name} \"{(top as Window)?.Title}\"{Environment.NewLine}" +
                $"  root: {e.PresentationSource?.GetType().FullName}{Environment.NewLine}" +
                $"  ex: {ex.GetType().FullName}: {ex.Message}{Environment.NewLine}" +
                $"  last-w32: {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}{Environment.NewLine}" +
                $"  stack: {ex.StackTrace}{Environment.NewLine}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "cview-nativehost.log"), line);
            Logger.TryGet(LogEventLevel.Error, LogArea.Control)?.Log(this, "VideoView host attach failed: {Message}", ex.Message);
        }
        catch
        {
            // 诊断落盘自身失败时保持静默,不能因日志再崩
        }
    }
}
