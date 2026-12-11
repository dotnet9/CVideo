using CodeWF.Toolkit.EventBus;

namespace CVideo.Infrastructure.Messaging;

/// <summary>
/// 进程内事件总线单例(CodeWF.Toolkit.EventBus,同作者库):共享层与宿主间的解耦广播通道。
/// 仅用委托订阅/发布(纯委托表,零反射),AOT/跨平台安全;处理器在发布线程同步执行,UI 事件注意调度。
/// </summary>
public static class InProcessEventBus
{
    public static IEventBus Instance { get; } = new EventBus();
}
