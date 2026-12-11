using System.ComponentModel;

namespace CVideo.Shell.Ui;

/// <summary>
/// MVVM 绑定器:把 <see cref="INotifyPropertyChanged.PropertyChanged" /> 桥接到组件重渲染。
/// 视图(partial Component,props 胶水由生成器出)在 OnMount/OnUnmount 里 Attach/Detach;
/// VM 在后台线程发变更时经 AwUi 封送到 UI 线程再 Invalidate。
/// </summary>
public static class VmBinder
{
    /// <summary>挂载时调用;返回取消句柄(vm 为 null 返回 null,视图侧直接存丢弃)。</summary>
    public static IDisposable? Attach(INotifyPropertyChanged? vm, Action onChanged)
    {
        if (vm is null) return null;
        void Handler(object? s, PropertyChangedEventArgs e) => AwUi.Post(onChanged);
        vm.PropertyChanged += Handler;
        return new Subscription(vm, Handler);
    }

    private sealed class Subscription : IDisposable
    {
        private INotifyPropertyChanged? _vm;
        private PropertyChangedEventHandler? _handler;

        public Subscription(INotifyPropertyChanged vm, PropertyChangedEventHandler handler)
        {
            _vm = vm;
            _handler = handler;
        }

        public void Dispose()
        {
            if (_vm is not null && _handler is not null)
            {
                _vm.PropertyChanged -= _handler;
            }
            _vm = null;
            _handler = null;
        }
    }
}
