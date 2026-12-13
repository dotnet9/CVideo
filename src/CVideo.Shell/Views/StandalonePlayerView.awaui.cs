using AwAUI.UI;
using CVideo.Shell.Ui;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>
/// 独立播放窗内容(owned 窗的 Content):左视频舞台(PlayerWindowView 内嵌语义,窗即宿主) +
/// 右栏(选集/详情 tabs,可折叠)。挂载即起播,窗关/换集即卸载落进度、停会话。
/// Vm 变化(面板开合/tab 切换)经 VmBinder 驱动本视图重渲染。
/// </summary>
public sealed partial class StandalonePlayerView : Component
{
    /// <summary>播放会话门面。</summary>
    public PlayerViewModel? Vm { get; set; }

    /// <summary>选集格子标签:「第12集」→ 12;无数字回退原标题。</summary>
    public static string EpisodeNum(string title)
    {
        var digits = new string(title.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        return digits.Length > 0 ? digits : title;
    }

    private IDisposable? _vmBind;

    protected override void OnMount()
    {
        if (Vm is not null)
        {
            _vmBind = VmBinder.Attach(Vm, Invalidate);
        }

        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _vmBind?.Dispose();
        _vmBind = null;
        base.OnUnmount();
    }
}
