using System.Collections;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using TKCode.Arc;

namespace CView.Modules.Video.Views;

/// <summary>
/// [当前项, 选中项] → ButtonVariant:相等给 Secondary(强调填充),否则 Ghost。配合 MultiBinding 元素形式。
/// </summary>
public sealed class SelectedVariantConverter : IMultiValueConverter
{
    public static readonly SelectedVariantConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count >= 2 && values[0] is not null
            && (ReferenceEquals(values[0], values[1]) || Equals(values[0], values[1])))
        {
            return ButtonVariant.Secondary;
        }

        return ButtonVariant.Ghost;
    }
}

/// <summary>bool(正在播)→ 时间轴条目底色:现在播的强调胶囊,其余中性面。</summary>
public sealed class TimelineBackgroundConverter : IValueConverter
{
    public static readonly TimelineBackgroundConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true
            ? new SolidColorBrush(Color.Parse("#3D8F7A"))
            : new SolidColorBrush(Color.Parse("#14808080"));

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
