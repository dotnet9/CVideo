using Avalonia.Controls;

namespace CView.Shell.Views.Settings;

/// <summary>设置页「外观」分区:深浅主题与界面语言都直接绑外壳 VM,没有自己的状态。</summary>
public partial class AppearanceSection : UserControl
{
    public AppearanceSection()
    {
        InitializeComponent();
    }
}
