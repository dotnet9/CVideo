namespace CVideo.Infrastructure.Platform;

/// <summary>
/// 平台文件监听抽象:Windows FileSystemWatcher / Linux inotify / macOS FSEvents 各出一实现,
/// M1 的「影院扫描、导入监听」只面向此接口。
/// </summary>
public interface IFileWatcher : IDisposable
{
    /// <summary>路径内有变化时触发,参数为受影响路径(可为文件或目录)。</summary>
    event EventHandler<string>? Changed;

    /// <summary>开始监听;重复调用先停旧后起新。</summary>
    void Watch(string path, bool recursive = true);

    /// <summary>停止监听,保持实例可复用。</summary>
    void Unwatch();
}
