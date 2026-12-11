namespace CVideo.Shell.ViewModels.Ai.Presenting;

/// <summary>登记在册的解说员合成一个口:逐个问,第一个认领的说了算。</summary>
public sealed class AiToolPresenters(IReadOnlyList<IAiToolPresenter> presenters)
{
    /// <summary>没有任何模块解说员(通用产品)。</summary>
    public static readonly AiToolPresenters None = new([]);

    public string? DescribeCall(string toolName, string argumentsJson)
    {
        foreach (var presenter in presenters)
        {
            if (presenter.DescribeCall(toolName, argumentsJson) is { } note)
            {
                return note;
            }
        }

        return null;
    }
}
