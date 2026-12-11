using CVideo.Infrastructure.Messaging;
using CodeWF.Toolkit.EventBus;
using Xunit;

namespace CVideo.Infrastructure.Tests.Messaging;

/// <summary>进程内事件总线(CodeWF.Toolkit.EventBus):独立实例与共享单例的发布订阅回路。事件类型是测试本地的,共享层不依赖任何产品模块。</summary>
public sealed class EventBusTests
{
    private sealed class PingEvent(string text) : Command
    {
        public string Text { get; } = text;
    }

    [Fact]
    public void OwnInstance_RoundTrip()
    {
        // 独立总线实例,不污染共享单例的既有订阅。
        IEventBus bus = new EventBus();
        PingEvent? received = null;
        bus.Subscribe<PingEvent>(e => received = e);

        bus.Publish(new PingEvent("夜车"));

        Assert.Equal("夜车", received?.Text);
    }

    [Fact]
    public void SharedInstance_RoundTrip()
    {
        PingEvent? received = null;
        void Handler(PingEvent e) => received = e;
        InProcessEventBus.Instance.Subscribe<PingEvent>(Handler);
        try
        {
            InProcessEventBus.Instance.Publish(new PingEvent("海边的散步"));
            Assert.Equal("海边的散步", received?.Text);
        }
        finally
        {
            InProcessEventBus.Instance.Unsubscribe<PingEvent>(Handler);
        }
    }

    [Fact]
    public void TypedSubscription_Receives()
    {
        // 坑:IEventBus 另有 Subscribe(object recipient)(只认 [EventHandler] 方法);
        // 直接传方法组会被它接走而静默不生效——订阅一律带显式类型参数(或经 EventBusSubscriptions.Add<TEvent>)。
        IEventBus bus = new EventBus();
        var hits = 0;
        bus.Subscribe<PingEvent>(_ => hits++);

        bus.Publish(new PingEvent("x"));

        Assert.Equal(1, hits);
    }
}
