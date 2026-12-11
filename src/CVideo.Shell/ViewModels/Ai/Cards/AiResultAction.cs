namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>
/// 结果行上的动作:其实是一次工具调用请求(工具名 + 参数),走与模型发起的调用同一道审批闸门——
/// 该问就出审批卡,免审直接做。<paramref name="note" /> 是模块讲好的说明句(审批卡上「播放《…」」),
/// 没给就由工具解说员按参数讲。
/// </summary>
public sealed record AiResultAction(string Label, string ToolName, string ArgumentsJson, string? Note = null);
