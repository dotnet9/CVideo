namespace CVideo.Shell.ViewModels.Ai.Presenting;

/// <summary>
/// 模块给对话界面的「工具解说员」:把自家的工具调用讲成一句人话(审批卡上的「播放《…」)。
/// Shell 只认这个口,不认任何模块的调用参数形状;没人认领的工具走通用显示(工具名 + 参数摘要)。
/// </summary>
public interface IAiToolPresenter
{
    /// <summary>这次调用的一句话说明(如「播放《Sunset Lover》」);不认领返回 null。</summary>
    string? DescribeCall(string toolName, string argumentsJson);
}
