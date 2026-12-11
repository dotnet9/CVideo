using CVideo.Shell.ViewModels.Ai.Cards;

namespace CVideo.Shell.ViewModels.Ai.Presenting;

/// <summary>登记在册的结果讲解员合成一个口:逐个问,第一个讲出卡的说了算。</summary>
public sealed class AiResultPresenters(IReadOnlyList<IAiResultPresenter> presenters)
{
    /// <summary>没有任何模块讲解员(通用产品):永远不出卡。</summary>
    public static readonly AiResultPresenters None = new([]);

    public AiResultCard? PresentResult(string toolName, string resultJson)
    {
        foreach (var presenter in presenters)
        {
            if (presenter.PresentResult(toolName, resultJson) is { } card)
            {
                return card;
            }
        }

        return null;
    }
}
