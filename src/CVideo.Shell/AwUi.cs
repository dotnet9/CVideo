using AwAUI.Threading;

namespace CVideo.Shell;

/// <summary>
/// AwAUI UI 线程单点封装:VM 层不直接引用 AwAUI.Threading,
/// 宿主更换或无头测试化时只动这一个文件。
/// </summary>
public static class AwUi
{
    private static IDispatcher? _dispatcher;

    /// <summary>宿主启动时注入(App 组合根经 ConfigureHost 调用)。</summary>
    public static void SetDispatcher(IDispatcher? dispatcher) => _dispatcher = dispatcher;

    /// <summary>UI 线程派发(等价旧 Avalonia Dispatcher.UIThread.Post);未注入宿主时同步执行(测试/无头安全)。</summary>
    public static void Post(Action action)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        dispatcher.Post(action);
    }

    /// <summary>一次性后台定时后回 UI 线程(等价旧 DispatcherTimer 单拍,供 toast 自动消失这类场景)。</summary>
    public static IDisposable Schedule(TimeSpan delay, Action callback) =>
        new System.Threading.Timer(_ => Post(callback), null, delay, System.Threading.Timeout.InfiniteTimeSpan);

    /// <summary>UI 线程同步求值(等价旧 Dispatcher.UIThread.Invoke);未注入宿主时直接执行。</summary>
    public static T Invoke<T>(Func<T> func)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return func();
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(() =>
        {
            try { completion.SetResult(func()); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        return completion.Task.GetAwaiter().GetResult();
    }

    /// <summary>UI 线程异步求值(等价旧 Dispatcher.UIThread.InvokeAsync,承载模态弹窗这类 await 链)。</summary>
    public static async Task<T> InvokeAsync<T>(Func<Task<T>> func)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            return await func();
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.Post(async () =>
        {
            try { completion.SetResult(await func()); }
            catch (Exception ex) { completion.SetException(ex); }
        });
        return await completion.Task;
    }
}
