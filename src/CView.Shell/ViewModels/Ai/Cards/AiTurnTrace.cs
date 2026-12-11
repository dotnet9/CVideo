using System.Windows.Input;
using CVideo.Shell.ViewModels.Ai.Presenting;

namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>
/// 一轮对话攒下的东西(用户一发问到最终回复;中间的 ask_user 暂停、批准后续跑都算同一轮):
/// 轨迹行与步数(收进最终回复脚下的折叠卡——批准后执行的调用同样记在这里,不因为循环续跑而丢)、
/// 结果卡(工具每回一次结果就请模块的结果讲解员试着讲一张,留在回复气泡里)。
/// </summary>
internal sealed class AiTurnTrace(AiResultPresenters presenters)
{
    private readonly List<string> _lines = [];
    private readonly List<AiResultCard> _cards = [];
    private int _steps;

    /// <summary>新一轮开始:上一轮没交出去的全部作废。</summary>
    public void Reset()
    {
        _lines.Clear();
        _cards.Clear();
        _steps = 0;
    }

    /// <summary>一次工具执行完了:轨迹里记一行,步数加一。</summary>
    public void Record(string line)
    {
        _lines.Add(line);
        _steps++;
    }

    /// <summary>轨迹里只记一行、不算步(ask_user 的提问)。</summary>
    public void Note(string line) => _lines.Add(line);

    /// <summary>一次工具结果回来了:模块认领且讲出了行才攒下。</summary>
    public void Collect(string toolName, string resultJson)
    {
        if (presenters.PresentResult(toolName, resultJson) is { Rows.Count: > 0 } card)
        {
            _cards.Add(card);
        }
    }

    /// <summary>把这一轮攒下的东西交给最终回复:轨迹行、步数、结果卡(行上的动作键接到宿主的命令)。交出去就清空。</summary>
    public (IReadOnlyList<string> Lines, int Steps, IReadOnlyList<AiResultCardViewModel> Cards) HandOver(ICommand runAction)
    {
        var cards = _cards
            .Select(card => new AiResultCardViewModel(card.Rows
                .Select((row, index) => new AiResultRowViewModel(
                    row, runAction, index == 0, index == card.Rows.Count - 1))
                .ToList()))
            .ToList();
        var handed = (Lines: _lines.ToArray(), Steps: _steps, Cards: (IReadOnlyList<AiResultCardViewModel>)cards);
        Reset();
        return handed;
    }
}
