using CVideo.Infrastructure.Messaging;
using CodeWF.Toolkit.EventBus;
using Xunit;

namespace CVideo.Infrastructure.Tests.Messaging;

/// <summary>总线订阅夹:登记、按委托实例解除、整包 Dispose(可重复)。</summary>
public sealed class EventBusSubscriptionsTests
{
    private sealed class TickEvent(int count) : Command
    {
        public int Count { get; } = count;
    }

    [Fact]
    public void Dispose_ReleasesEveryRegisteredHandler()
    {
        var bus = new EventBus();
        var first = 0;
        var second = 0;
        var subscriptions = new EventBusSubscriptions(bus);
        subscriptions.Add<TickEvent>(e => first += e.Count);
        subscriptions.Add<TickEvent>(e => second += e.Count);

        bus.Publish(new TickEvent(1));
        subscriptions.Dispose();
        subscriptions.Dispose(); // 可重复调用
        bus.Publish(new TickEvent(10));

        Assert.Equal(1, first);
        Assert.Equal(1, second);
    }

    [Fact]
    public void ExposesTheBusItWasBuiltOn()
    {
        IEventBus bus = new EventBus();

        Assert.Same(bus, new EventBusSubscriptions(bus).Bus);
    }
}
