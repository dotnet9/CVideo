using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Platform;

namespace CVideo.Shell.ViewModels.Ai.Prompting;

/// <summary>
/// 系统提示词拼装:设置里的角色提示词(≤800,在前)+ 身份 + 能力边界 + 工具规则。
/// 模块交集可能为空(全部关掉):名称序列空时身份与边界两段都留空,不进聚合。
/// </summary>
internal static class AiPromptBuilder
{
    /// <summary>基础工具规则(角色提示词之后拼接)。</summary>
    private const string ToolRulesPrompt =
        "回答用中文,简洁。工具返回的 JSON 是唯一事实来源:只报告工具实际返回的结果,绝不虚构执行结果;" +
        "写操作的工具调用会按审批档先经过用户批准。路径用返回值里的 file/id 字段。" +
        "信息不足时用 ask_user 带选项追问,不要瞎猜。";

    /// <summary>模块中文名(提示词拼装与拒绝消息用)。</summary>
    private static readonly IReadOnlyDictionary<AiToolModule, string> ModuleNames =
        new Dictionary<AiToolModule, string>
        {
            [AiToolModule.Gallery] = "图库",
            [AiToolModule.Cinema] = "影院",
            [AiToolModule.Resource] = "网络资源",
            [AiToolModule.Tv] = "电视",
            [AiToolModule.NetCinema] = "网络影院",
            [AiToolModule.Music] = "音乐",
        };

    public static string ModuleName(AiToolModule module) =>
        ModuleNames.GetValueOrDefault(module, module.ToString());

    /// <summary>当前系统提示词:<paramref name="modules" /> 是有效模块集(null = 不收窄)。</summary>
    public static string Build(SettingsStore settings, IReadOnlySet<AiToolModule>? modules)
    {
        var app = settings.Load();
        var role = app.AiRolePrompt?.Trim();
        var names = modules is null || modules.Count == 0
            ? string.Empty
            : string.Join('/', modules.Select(ModuleName));
        var coverage = names.Length == 0 ? string.Empty : "你是" + names + "模块的助手。";
        var boundary = names.Length == 0
            ? string.Empty
            : $"工具只覆盖已开启模块:{names};未开启模块的工具调用会被拒绝,不要尝试。";
        return (string.IsNullOrEmpty(role) ? string.Empty : role + "\n")
            + coverage
            + boundary
            + ToolRulesPrompt;
    }
}
