using System.Text;
using Avalonia.Controls;

namespace CView.Snaps;

/// <summary>一个场景跑快照时的上下文:被测窗口、报告与输出目录;场景里拍的照片累计到 <see cref="Clipped" />。</summary>
public sealed class SnapContext(Window window, StringBuilder report, string outDir)
{
    public Window Window { get; } = window;

    public StringBuilder Report { get; } = report;

    public string OutDir { get; } = outDir;

    /// <summary>本场景拍的照片里累计的越界条数(并入总账)。</summary>
    public int Clipped { get; private set; }

    /// <summary>拍一张 1360×860 的快照并做布局体检。</summary>
    public async Task SnapAsync(string name, int width = 1360, int height = 860) =>
        Clipped += await SnapTasks.SnapAsync(Window, name, OutDir, width, height, Report);
}
