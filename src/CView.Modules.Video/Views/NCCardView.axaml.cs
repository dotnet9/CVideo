using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;

namespace CView.Modules.Video.Views;

/// <summary>网络影院海报卡:挂树懒加载海报,单击进详情(宿主由卡片 VM 回调)。</summary>
public partial class NCCardView : UserControl
{
    private bool _posterRequested;

    public NCCardView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => _posterRequested = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_posterRequested || DataContext is not NCItemViewModel card)
        {
            return;
        }

        _posterRequested = true;
        card.RequestPoster();
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is NCItemViewModel card)
        {
            card.OpenDetail();
            e.Handled = true;
        }
    }
}
