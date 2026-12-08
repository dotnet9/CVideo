using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;

namespace CView.Modules.Video.Views;

/// <summary>站点海报卡:挂到视觉树时懒加载海报,单击进详情。</summary>
public partial class ResourceCardView : UserControl
{
    private bool _posterRequested;

    public ResourceCardView()
    {
        InitializeComponent();
        DetachedFromVisualTree += (_, _) => _posterRequested = false;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_posterRequested || DataContext is not ResourceCardViewModel card)
        {
            return;
        }

        _posterRequested = true;
        card.RequestPoster();
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ResourceCardViewModel card)
        {
            card.OpenDetail(card);
        }
    }
}
