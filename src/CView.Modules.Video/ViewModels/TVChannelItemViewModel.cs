using AwAUI.Graphics;

using CVideo.Infrastructure.TV;
using CommunityToolkit.Mvvm.ComponentModel;

using Lang = CVideo.Modules.Video.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>频道墙卡片:一行频道数据 + 台标位图与节目单提示,由面板懒加载填充。</summary>
public partial class TVChannelItemViewModel : ObservableObject
{
    public TVChannelItemViewModel(TVChannel channel, int number, string nowText)
    {
        Channel = channel;
        Number = number;
        NowText = nowText;
    }

    public TVChannel Channel { get; }

    public string Id => Channel.Id;
    public string Name => Channel.Name;
    public string? GroupTitle => Channel.GroupTitle;
    public string? LogoUrl => Channel.LogoUrl;
    public bool IsHls => Channel.IsHls;
    public bool HasCatchup => !string.IsNullOrEmpty(Channel.CatchUpSource);
    public bool HasLogo => !string.IsNullOrEmpty(Channel.LogoUrl);

    /// <summary>频道号(播放列表内 1 起序),数字键切台目标。</summary>
    public int Number { get; }

    public bool Favorite => Channel.Favorite;

    [ObservableProperty]
    public partial Bitmap? Logo { get; set; }

    [ObservableProperty]
    public partial string NowText { get; set; }

    /// <summary>当前选中(频道墙高亮)。</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>角标文本:HLS/回看能力。</summary>
    public string BadgeText => HasCatchup ? Tr.R(Lang.Vm.TvCatchupBadge) : IsHls ? "HLS" : string.Empty;

    public void SetLogo(Bitmap? logo)
    {
        Logo = logo;
        OnPropertyChanged(nameof(Logo));
    }

    public void SetNow(string nowText) => NowText = nowText;

    /// <summary>语言切换:通知本地化角标与收藏按钮转换器刷新。</summary>
    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(Favorite));
    }
}
