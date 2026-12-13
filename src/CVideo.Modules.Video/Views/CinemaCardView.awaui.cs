using AwAUI.Graphics;
using AwAUI.UI;
using CVideo.Modules.Video.ViewModels;
using CVideo.Shell.Ui;

namespace CVideo.Modules.Video.Views;

/// <summary>
/// 位图海报组件:VM 解码出的 <see cref="Bitmap" /> → <see cref="AwAUI.UI.ImageSource" />。
/// 内置 img 标签的 src 只接受字符串地址,位图来源走这里;布局写在 Style(内联样式不受样式作用域限制)。
/// </summary>
public sealed partial class CvImage : Component
{
    /// <summary>位图来源;null 时元素无内容(露出占位)。</summary>
    public AwAUI.UI.ImageSource? Source { get; set; }

    /// <summary>类名(配合全局/内联样式)。</summary>
    public string? Class { get; set; }

    /// <summary>内联样式。</summary>
    public string? Style { get; set; }

    protected override Node Build() => new AwAUI.UI.Image { Source = Source, Class = Class, Style = Style };

    protected override bool PropsEqual(Component other) =>
        other is CvImage o && Source == o.Source && Class == o.Class && Style == o.Style;

    protected override void AdoptProps(Component other)
    {
        if (other is CvImage o)
        {
            Source = o.Source;
            Class = o.Class;
            Style = o.Style;
        }
    }
}

/// <summary>海报墙卡片:按 Mode 调整尺寸与文字层,自己负责海报懒加载与单击/双击。</summary>
public partial class CinemaCardView
{
    /// <summary>海报图铺满卡框的内联样式。</summary>
    public const string PosterImgStyle = "position:absolute;left:0;top:0;width:100%;height:100%;object-fit:cover;";

    private readonly State<Bitmap?> _poster = new((Bitmap?)null);
    private IDisposable? _cardBind;
    private CinemaCardViewModel? _bound;
    private string? _requestedPath;

    /// <summary>0 书架 1 海报墙 2 卡片 3 迷你(继续观看)。</summary>
    public int Mode { get; set; } = 1;

    /// <summary>卡 VM(标题、角标与海报 URL)。</summary>
    public CinemaCardViewModel? Card { get; set; }

    /// <summary>宿主(影院面板 VM),海报加载走它的内存缓存。</summary>
    public CinemaViewModel? Host { get; set; }

    /// <summary>海报位图源(未加载为 null,露出标题占位)。</summary>
    public AwAUI.UI.ImageSource? PosterSource =>
        _poster.Value is { } bitmap ? AwAUI.UI.ImageSource.FromBitmap(bitmap) : null;

    /// <summary>卡宽(按 Mode)。</summary>
    public string RootStyle => $"width:{ModeSize().Width}px;";

    /// <summary>海报区高(按 Mode)。</summary>
    public string FrameStyle => $"height:{ModeSize().Height}px;";

    /// <summary>无海报时的原型式渐变底(标题哈希取色;有海报时仅保留基础底色)。</summary>
    public string FrameArtStyle => Card is { } card && PosterSource is null
        ? $"height:{ModeSize().Height}px; background:linear-gradient(145deg,{card.ArtA},{card.ArtB}); box-shadow:inset 0 -85px 55px -40px #05071188;"
        : $"height:{ModeSize().Height}px;";

    (double Width, double Height) ModeSize() => Mode switch
    {
        0 => (150d, 225d),
        2 => (208d, 196d),
        3 => (128d, 192d),
        _ => (180d, 196d),
    };

    protected override void OnMount()
    {
        Bind();
        base.OnMount();
    }

    protected override void OnUnmount()
    {
        _cardBind?.Dispose();
        _cardBind = null;
        _bound = null;
        base.OnUnmount();
    }

    /// <summary>父组件重渲染时收下新 Props;卡换新(库重建)后重挂绑定并重查海报 URL。</summary>
    protected override void AdoptProps(Component other)
    {
        if (other is CinemaCardView prev)
        {
            Card = prev.Card;
            Host = prev.Host;
            Mode = prev.Mode;
        }

        if (!ReferenceEquals(_bound, Card))
        {
            Bind();
            return;
        }

        EnsurePoster();
    }

    void Bind()
    {
        _cardBind?.Dispose();
        _cardBind = null;
        _bound = Card;
        if (Card is not { } card)
        {
            return;
        }

        _cardBind = VmBinder.Attach(card, Invalidate);
        EnsurePoster();
    }

    /// <summary>海报懒加载:URL 变了(重建/手动海报)或首挂才拉,宿主内存缓存去重。</summary>
    void EnsurePoster()
    {
        var path = Card?.PosterPath;
        if (path is null || path == _requestedPath)
        {
            return;
        }

        _requestedPath = path;
        _poster.Value = null;
        Host?.LoadImageAsync(path, bitmap => _poster.Value = bitmap);
    }

    /// <summary>单击进详情。</summary>
    void OnTapped(PointerEvent e) => Card?.OpenDetailCommand.Execute(null);

    /// <summary>双击直接起播(续播集或第一集)。</summary>
    void OnDoubleTapped(DoubleTapEvent e) => Card?.PlayCommand.Execute(null);
}
