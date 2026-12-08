using System.Globalization;
using Avalonia.Data.Converters;

namespace CView.Shell.Views.Converters;

/// <summary>左侧头像块的字形:助手 ✦ / 错误 ! / 其余 ⌘(动作卡)。</summary>
public sealed class AiAvatarConverter : IValueConverter
{
    public static readonly AiAvatarConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            "assistant" => "✦",
            "error" => "!",
            _ => "⌘",
        };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
