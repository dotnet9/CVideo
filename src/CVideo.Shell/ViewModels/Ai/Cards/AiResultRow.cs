namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>结果卡的一行:标题 + 小字 + 图标位字符(没有就不占位)+ 可选动作。</summary>
public sealed record AiResultRow(string Title, string? Subline = null, string? Glyph = null, AiResultAction? Action = null);
