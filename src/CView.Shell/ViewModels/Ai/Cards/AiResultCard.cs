namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>一张结果卡(画在回复气泡里的结构化结果):若干行;没有行就不成卡。</summary>
public sealed record AiResultCard(IReadOnlyList<AiResultRow> Rows);
