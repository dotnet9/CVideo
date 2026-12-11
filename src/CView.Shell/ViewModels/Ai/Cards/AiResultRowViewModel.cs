using System.Windows.Input;

namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>结果卡的一行(展示态):标题 / 小字 / 图标位 + 可选动作键;首尾标记给行间分隔线用。</summary>
public sealed class AiResultRowViewModel
{
    public AiResultRowViewModel(AiResultRow row, ICommand actionCommand, bool isFirst, bool isLast)
    {
        Title = row.Title;
        Subline = row.Subline;
        Glyph = row.Glyph;
        Action = row.Action;
        ActionCommand = actionCommand;
        IsFirst = isFirst;
        IsLast = isLast;
    }

    public string Title { get; }

    public string? Subline { get; }

    public bool HasSubline => Subline is not null;

    /// <summary>图标位字符(原型 .result-art 里的 ♫ / ♡)。</summary>
    public string? Glyph { get; }

    public bool HasGlyph => Glyph is not null;

    /// <summary>动作(也是动作键的 CommandParameter)。</summary>
    public AiResultAction? Action { get; }

    public string? ActionLabel => Action?.Label;

    public bool HasAction => Action is not null;

    /// <summary>宿主的「执行结果卡动作」命令。</summary>
    public ICommand ActionCommand { get; }

    /// <summary>是不是卡里的第一行(第一行上方不画分隔线)。</summary>
    public bool IsFirst { get; }

    /// <summary>是不是卡里的最后一行(最后一行下方不画分隔线)。</summary>
    public bool IsLast { get; }
}
