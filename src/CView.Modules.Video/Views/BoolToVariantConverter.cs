using System.Globalization;
using Avalonia.Data.Converters;
using TKCode.Arc;

namespace CView.Modules.Video.Views;

/// <summary>选中态 → 按钮样式(筛选芯片用):选中 Primary,未选中 Ghost。</summary>
public sealed class BoolToVariantConverter : IValueConverter
{
    public static readonly BoolToVariantConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? ButtonVariant.Primary : ButtonVariant.Ghost;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ButtonVariant.Primary;
}
