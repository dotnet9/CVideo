using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using CView.Modules.Video.ViewModels;
using CView.Shell.ViewModels;
using CView.Shell.Views;

namespace CView.Modules.Video.Views;

/// <summary>海报墙卡片:按 Mode 调整尺寸与文字层,自己负责海报懒加载与单击/双击。</summary>
public partial class CinemaCardView : UserControl
{
    /// <summary>0 书架 1 海报墙 2 卡片 3 迷你(继续观看)。</summary>
    public static readonly StyledProperty<int> ModeProperty =
        AvaloniaProperty.Register<CinemaCardView, int>(nameof(Mode), 1);

    /// <summary>宿主(影院面板 VM),海报加载走它的内存缓存。</summary>
    public static readonly StyledProperty<object?> HostProperty =
        AvaloniaProperty.Register<CinemaCardView, object?>(nameof(Host));

    private bool _posterRequested;

    public CinemaCardView()
    {
        InitializeComponent();
        ApplyMode(Mode);
    }

    public int Mode
    {
        get => GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public object? Host
    {
        get => GetValue(HostProperty);
        set => SetValue(HostProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ModeProperty)
        {
            ApplyMode(change.GetNewValue<int>());
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_posterRequested || Host is not CinemaViewModel vm || DataContext is not CinemaCardViewModel card)
        {
            return;
        }

        _posterRequested = true;
        vm.LoadImageAsync(card.PosterPath, bitmap => Poster.Source = bitmap);
    }

    private void ApplyMode(int mode)
    {
        var (width, height) = mode switch
        {
            0 => (150d, 225d),
            1 => (180d, 270d),
            2 => (200d, 300d),
            3 => (128d, 192d),
            _ => (180d, 270d),
        };

        Root.Width = width;
        PosterFrame.Height = height;
        CardText.IsVisible = mode == 2;
        Shelf.IsVisible = mode == 0;
        OverlayTitle.IsVisible = mode == 3;

        // 迷你模式收掉角标,信息压进底部浮层。
        var compact = mode == 3;
        StateBadge.IsVisible = !compact;
        RatingBadge.IsVisible = !compact;
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is CinemaCardViewModel card)
        {
            card.OpenDetailCommand.Execute(null);
        }
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is CinemaCardViewModel card)
        {
            card.PlayCommand.Execute(null);
        }
    }
}
