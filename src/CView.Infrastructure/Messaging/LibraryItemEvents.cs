using CodeWF.Toolkit.EventBus;

namespace CVideo.Infrastructure.Messaging;

/// <summary>
/// 跨层打开条目事件:壳级聚合页(收藏/追剧/历史/下载)点开一条时广播,
/// 对应模块可订阅它把条目落到自家界面上(选中/进详情);不订阅则只是普通模块导航。
/// Handler 在发布线程同步执行,动 UI 的订阅方自行封送(视图侧 VmBinder 已处理 VM 层通知)。
/// </summary>
public sealed class OpenLibraryItemEvent(string moduleKey, string payload, string title) : Command
{
    /// <summary>目标模块键(cinema / resources / tv / netcinema)。</summary>
    public string ModuleKey { get; } = moduleKey;

    /// <summary>模块侧定位键(语义随模块:文件路径 / 源|影片 / 频道名 / 归一化标题)。</summary>
    public string Payload { get; } = payload;

    /// <summary>条目标题(模块找不到时至少能提示)。</summary>
    public string Title { get; } = title;
}
