namespace CVideo.Content;

/// <summary>源能力位:界面据此决定一个源暴露哪些入口。</summary>
[Flags]
public enum SourceCapabilities
{
    None = 0,
    Browsable = 1 << 0,
    Searchable = 1 << 1,
    Playable = 1 << 2,
    Thumbnailable = 1 << 3,
}

/// <summary>
/// 内容源契约:图库、网盘、影院、电视聚合为同一种源抽象,
/// 查看器与播放内核只面向契约、不感知具体来源。
/// </summary>
public interface ISource
{
    /// <summary>全局唯一 ID,写入持久化引用后不可变更。</summary>
    string Id { get; }

    /// <summary>界面显示名,允许重命名。</summary>
    string DisplayName { get; }

    SourceCapabilities Capabilities { get; }
}
