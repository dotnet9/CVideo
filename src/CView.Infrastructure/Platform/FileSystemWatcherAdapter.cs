using System.Collections.Concurrent;

namespace CVideo.Infrastructure.Platform;

/// <summary>
/// IFileWatcher 的 .NET 实现:包装 System.IO.FileSystemWatcher(inotify/FSEvents 各端原生),
/// 事件汇入队列 + 1.5 秒去抖,保存过程的连环事件只触发一次。
/// </summary>
public sealed class FileSystemWatcherAdapter : IFileWatcher
{
    /// <summary>去抖窗口:窗口内后续事件只重置计时器,不重复触发。</summary>
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(1500);

    private readonly ConcurrentQueue<string> _pending = new();
    private readonly System.Threading.Timer _debounceTimer;
    private FileSystemWatcher? _watcher;
    private string _root = string.Empty;
    private IReadOnlySet<string> _excluded = new HashSet<string>();

    /// <param name="excludedTopDirectories">不监听的根下一级目录名(网盘缓存这类会自己写文件的目录)。</param>
    public FileSystemWatcherAdapter(IEnumerable<string>? excludedTopDirectories = null)
    {
        if (excludedTopDirectories is not null)
        {
            _excluded = new HashSet<string>(excludedTopDirectories, StringComparer.OrdinalIgnoreCase);
        }

        _debounceTimer = new System.Threading.Timer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public event EventHandler<string>? Changed;

    public void Watch(string path, bool recursive = true)
    {
        Unwatch();
        _root = path;
        _watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = recursive,
            InternalBufferSize = 64 * 1024,
        };
        _watcher.Created += OnEvent;
        _watcher.Deleted += OnEvent;
        _watcher.Changed += OnEvent;
        _watcher.Renamed += OnRenamed;
        _watcher.EnableRaisingEvents = true;
    }

    public void Unwatch()
    {
        if (_watcher is not { } watcher)
        {
            return;
        }

        watcher.EnableRaisingEvents = false;
        watcher.Created -= OnEvent;
        watcher.Deleted -= OnEvent;
        watcher.Changed -= OnEvent;
        watcher.Renamed -= OnRenamed;
        watcher.Dispose();
        _watcher = null;
    }

    private void OnEvent(object sender, FileSystemEventArgs e) => Enqueue(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e) => Enqueue(e.FullPath);

    private void Enqueue(string path)
    {
        if (IsExcluded(path))
        {
            return;
        }

        _pending.Enqueue(path);
        // 每次事件都重置去抖窗口;静止 1.5 秒后才触发。
        _debounceTimer.Change(Debounce, Timeout.InfiniteTimeSpan);
    }

    /// <summary>根下一级在排除名单(如 CloudCache)、或其深层路径的事件全部丢弃。</summary>
    private bool IsExcluded(string path)
    {
        if (!path.StartsWith(_root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var relative = path[_root.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var top = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return _excluded.Contains(top);
    }

    private void Flush()
    {
        // 去抖窗口内事件合并成一次触发;窗口尾新到的事件已自行重置计时器,不会丢。
        var any = false;
        while (_pending.TryDequeue(out _))
        {
            any = true;
        }

        if (any)
        {
            Changed?.Invoke(this, _root);
        }
    }

    public void Dispose()
    {
        Unwatch();
        _debounceTimer.Dispose();
    }
}
