using AwAUI.Threading;
using CVideo.Shell;
using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>UI 线程封装:无宿主退化为同步执行;有宿主经 IDispatcher 派发。</summary>
public sealed class AwUiTests : IDisposable
{
    private sealed class FakeDispatcher : IDispatcher
    {
        public List<Action> Posted { get; } = [];
        public ManualResetEventSlim PostedSignal { get; } = new(false);
        public bool CheckedAccess { get; private set; }

        public bool CheckAccess()
        {
            CheckedAccess = true;
            return false; // 始终模拟"当前不在 UI 线程"
        }

        public void Post(Action action)
        {
            lock (Posted)
            {
                Posted.Add(action);
            }

            PostedSignal.Set();
        }
    }

    public void Dispose() => AwUi.SetDispatcher(null);

    [Fact]
    public void Post_WithoutHost_RunsSynchronously()
    {
        var ran = false;
        AwUi.Post(() => ran = true);

        Assert.True(ran);
    }

    [Fact]
    public void Invoke_WithoutHost_EvaluatesDirectly()
    {
        Assert.Equal(42, AwUi.Invoke(() => 42));
    }

    [Fact]
    public async Task InvokeAsync_WithoutHost_AwaitsDirectly()
    {
        Assert.Equal("ok", await AwUi.InvokeAsync(() => Task.FromResult("ok")));
    }

    [Fact]
    public void Post_WithHost_RoutesThroughDispatcher()
    {
        var dispatcher = new FakeDispatcher();
        AwUi.SetDispatcher(dispatcher);
        var ran = false;

        AwUi.Post(() => ran = true);

        Assert.False(ran);            // 未立即执行
        Assert.Single(dispatcher.Posted);
        dispatcher.Posted[0].Invoke();
        Assert.True(ran);
    }

    [Fact]
    public void Invoke_WithHost_BlocksUntilPosted()
    {
        var dispatcher = new FakeDispatcher();
        AwUi.SetDispatcher(dispatcher);
        var pending = Task.Run(() => AwUi.Invoke(() => "value"));
        Assert.True(dispatcher.PostedSignal.Wait(TimeSpan.FromSeconds(5)),
            "Invoke 未把求值投给派发器");
        foreach (var action in dispatcher.Posted.ToList())
        {
            action();
        }

        Assert.Equal("value", pending.Result);
    }

    [Fact]
    public async Task Schedule_FiresOnceOnUiThreadAfterDelay()
    {
        var dispatcher = new FakeDispatcher();
        AwUi.SetDispatcher(dispatcher);
        var fired = false;
        using var timer = AwUi.Schedule(TimeSpan.FromMilliseconds(30), () => fired = true);
        GC.KeepAlive(timer); // 句柄不被回收,定时器才保证触发

        Assert.True(dispatcher.PostedSignal.Wait(TimeSpan.FromSeconds(5)),
            "定时回调没有投递到 UI 派发器");
        // 语义:定时器到点把回调投给 UI 派发器;是否执行由 UI 泵决定。
        var queued = Assert.Single(dispatcher.Posted);
        Assert.False(fired);

        queued.Invoke(); // 模拟 UI 泵补跑
        Assert.True(fired);
    }

}
