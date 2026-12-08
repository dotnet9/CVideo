using System.Globalization;
using Avalonia.Data.Converters;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.Views.Converters;

/// <summary>角色行转换:用户/助手/工具调用/结果/审批/错误 → 本地化角色标签。</summary>
public sealed class AiRoleConverter : IMultiValueConverter
{
    public static readonly AiRoleConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        var kind = values.Count > 0 ? values[0] as string : null;
        var tool = values.Count > 1 ? values[1] as string : null;
        return kind switch
        {
            "assistant" => Tr.R(Lang.Ai.RoleAssistant),
            "user" => Tr.R(Lang.Ai.RoleUser),
            "approval" => Tr.R(Lang.Ai.RoleApproval),
            _ when tool is not null => Tr.F(Lang.Ai.RoleTool, tool),
            _ => kind ?? string.Empty,
        };
    }
}
