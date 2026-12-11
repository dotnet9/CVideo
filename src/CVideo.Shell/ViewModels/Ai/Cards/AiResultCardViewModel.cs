namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>结果卡(展示态):若干行。</summary>
public sealed class AiResultCardViewModel
{
    public AiResultCardViewModel(IReadOnlyList<AiResultRowViewModel> rows) => Rows = rows;

    public IReadOnlyList<AiResultRowViewModel> Rows { get; }
}
