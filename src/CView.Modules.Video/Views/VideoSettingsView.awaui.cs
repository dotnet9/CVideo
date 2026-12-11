using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell.Ui;

namespace CVideo.Modules.Video.Views;

/// <summary>CVideo 设置页:媒体库入口、模块开关、TMDB 刮削(共享设置核心嵌底部)。</summary>
public partial class VideoSettingsView
{
    private IDisposable? _vmBind;

    public VideoAppViewModel? Vm { get; set; }

    private VideoAppViewModel? _vm => Vm;

    /// <summary>设置里的 TMDB Key(读影院模块的即时值;未开库为空)。</summary>
    private string TmdbKey => Vm?.CinemaModule?.TmdbApiKey ?? string.Empty;

    private void SetTmdbKey(string value)
    {
        if (Vm?.CinemaModule is { } cinema)
        {
            cinema.TmdbApiKey = value;
        }
    }

    private void OpenWelcome() => Vm?.OpenWelcomeCommand.Execute(null);

    protected override void OnMount()
    {
        _vmBind = VmBinder.Attach(Vm, Invalidate);
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }
}
