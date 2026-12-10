using System.Collections.Specialized;
using System.ComponentModel;
using AwAUI.Platform;
using AwAUI.UI;
using CView.Modules.Video.ViewModels;
using CView.Shell;
using CView.Shell.Ui;

namespace CView.Modules.Video.Views;

/// <summary>CVideo 首页:使用本地媒体库与网络影院真实数据,快捷入口直达现有模块。</summary>
public partial class HomeView
{
    private VideoAppViewModel? _vm;
    private IDisposable? _vmBind;
    private IDisposable? _cinemaBind;
    private IDisposable? _networkBind;
    private IDisposable? _tvBind;

    public VideoAppViewModel? Vm
    {
        get => _vm;
        set
        {
            if (ReferenceEquals(_vm, value)) return;
            DetachVm();
            _vm = value;
            if (IsMounted) BindVm();
            Invalidate();
        }
    }

    private Task OpenCinema() => _vm?.NavigateToAsync("cinema") ?? Task.CompletedTask;
    private Task OpenNetworkCinema() => _vm?.NavigateToAsync("netcinema") ?? Task.CompletedTask;
    private Task OpenResources() => _vm?.NavigateToAsync("resources") ?? Task.CompletedTask;
    private Task OpenTv() => _vm?.NavigateToAsync("tv") ?? Task.CompletedTask;

    protected override void OnMount()
    {
        BindVm();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        DetachVm();
        base.OnUnmount();
    }

    private void DetachVm()
    {
        DetachModules();
        if (_vm is not null) _vm.PropertyChanged -= OnShellPropertyChanged;
        _vmBind?.Dispose();
        _vmBind = null;
    }

    private void BindVm()
    {
        if (_vm is null) return;
        _vmBind = VmBinder.Attach(_vm, OnShellChanged);
        _vm.PropertyChanged += OnShellPropertyChanged;
        BindModules();
    }

    private void OnShellChanged() => Invalidate();

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VideoAppViewModel.CinemaModule)
            or nameof(VideoAppViewModel.NetworkCinemaModule)
            or nameof(VideoAppViewModel.TvModule))
        {
            AwUi.Post(BindModules);
        }
        AwUi.Post(Invalidate);
    }

    private void BindModules()
    {
        DetachModules();
        if (_vm?.CinemaModule is { } cinema)
        {
            _cinemaBind = VmBinder.Attach(cinema, Invalidate);
            cinema.Cards.CollectionChanged += OnCollectionChanged;
            cinema.VisibleCards.CollectionChanged += OnCollectionChanged;
            cinema.ContinueWatching.CollectionChanged += OnCollectionChanged;
        }

        if (_vm?.NetworkCinemaModule is { } network)
        {
            _networkBind = VmBinder.Attach(network, Invalidate);
            network.Cards.CollectionChanged += OnCollectionChanged;
            network.VisibleCards.CollectionChanged += OnCollectionChanged;
        }

        if (_vm?.TvModule is { } tv)
        {
            _tvBind = VmBinder.Attach(tv, Invalidate);
            tv.Playlists.CollectionChanged += OnCollectionChanged;
        }

        Invalidate();
    }

    private void DetachModules()
    {
        if (_vm?.CinemaModule is { } cinema)
        {
            cinema.Cards.CollectionChanged -= OnCollectionChanged;
            cinema.VisibleCards.CollectionChanged -= OnCollectionChanged;
            cinema.ContinueWatching.CollectionChanged -= OnCollectionChanged;
        }

        if (_vm?.NetworkCinemaModule is { } network)
        {
            network.Cards.CollectionChanged -= OnCollectionChanged;
            network.VisibleCards.CollectionChanged -= OnCollectionChanged;
        }

        if (_vm?.TvModule is { } tv)
        {
            tv.Playlists.CollectionChanged -= OnCollectionChanged;
        }

        _cinemaBind?.Dispose();
        _networkBind?.Dispose();
        _tvBind?.Dispose();
        _cinemaBind = null;
        _networkBind = null;
        _tvBind = null;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Invalidate();
}
