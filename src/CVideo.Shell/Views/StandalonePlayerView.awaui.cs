using AwAUI.UI;
using CVideo.Shell.ViewModels;

namespace CVideo.Shell.Views;

/// <summary>
/// 独立播放窗内容(owned 窗的 Content):左视频舞台(PlayerWindowView 内嵌语义,窗即宿主) +
/// 右栏(作品副标/选集列表)。挂载即起播,窗关/换集即卸载落进度、停会话。
/// </summary>
public sealed partial class StandalonePlayerView : Component
{
    /// <summary>播放会话门面。</summary>
    public PlayerViewModel? Vm { get; set; }
}
