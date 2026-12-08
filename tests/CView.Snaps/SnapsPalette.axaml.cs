using Avalonia.Markup.Xaml;
using Avalonia.Controls;

namespace CView.Snaps;

/// <summary>快照宿主品牌字典(转接共享 CViewPalette;见 SnapsPalette.axaml)。</summary>
public partial class SnapsPalette : ResourceDictionary
{
    public SnapsPalette()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
