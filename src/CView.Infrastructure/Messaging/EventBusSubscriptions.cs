using CodeWF.Toolkit.EventBus;

namespace CVideo.Infrastructure.Messaging;

/// <summary>
/// 总线订阅夹:把同一对象的所有订阅集中登记,Dispose 一次解除全部。
/// 总线持委托强引用——只订阅不解除会让整棵旧对象图滞留(换库重建模块时尤其明显)。
/// </summary>
public sealed class EventBusSubscriptions : IDisposable
{
    private readonly List<Action> _unsubscribe = [];

    public EventBusSubscriptions(IEventBus bus)
    {
        Bus = bus;
    }

    /// <summary>所在的这条总线(持有订阅夹的对象要往下传同一条总线时用,免得各处再摸单例)。</summary>
    public IEventBus Bus { get; }

    /// <summary>订阅一个事件并登记解除动作(登记的是同一个委托实例,解除时按实例匹配)。</summary>
    public void Add<TEvent>(Action<TEvent> handler)
        where TEvent : Command
    {
        Bus.Subscribe(handler);
        _unsubscribe.Add(() => Bus.Unsubscribe(handler));
    }

    /// <summary>解除全部登记过的订阅(可重复调用)。</summary>
    public void Dispose()
    {
        foreach (var unsubscribe in _unsubscribe)
        {
            unsubscribe();
        }

        _unsubscribe.Clear();
    }
}
