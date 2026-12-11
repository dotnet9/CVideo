using CVideo.Shell.ViewModels.Ai.Cards;

namespace CVideo.Shell.ViewModels.Ai.Presenting;

/// <summary>
/// 模块给对话界面的「结果讲解员」:把自家只读工具的返回 JSON 讲成一张结果卡(若干行,可带动作)。
/// Shell 只认这个口,不认任何模块的返回形状;没人认领(或失败 / 空结果)的工具不出卡。
/// </summary>
public interface IAiResultPresenter
{
    /// <summary>这次返回讲成的结果卡;不认领返回 null。</summary>
    AiResultCard? PresentResult(string toolName, string resultJson);
}
