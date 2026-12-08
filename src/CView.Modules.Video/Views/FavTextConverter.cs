using System.Globalization;
using Avalonia.Data.Converters;

using Lang = CView.Modules.Video.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Modules.Video.Views;

/// <summary>收藏布尔 → 按钮文本(电视频道收藏开关)。</summary>
public sealed class FavTextConverter : IValueConverter
{
    public static readonly FavTextConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Tr.R(Lang.Tv.FavOn) : Tr.R(Lang.Tv.FavOff);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
