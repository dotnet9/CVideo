using CommunityToolkit.Mvvm.ComponentModel;

namespace CVideo.Shell.ViewModels;

/// <summary>歌词行:加载后定形,IsCurrent 随播放推进只翻动两行。</summary>
public sealed partial class LyricLineViewModel : ObservableObject
{
    public LyricLineViewModel(string text)
    {
        Text = text;
    }

    public string Text { get; }

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}
