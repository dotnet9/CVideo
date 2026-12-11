using CVideo.Content.Ai;
using CVideo.Infrastructure.Intelligence;
using CVideo.Shell.ViewModels.Ai.Presenting;

namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>
/// 挂起的待审批批:模型(或用户从结果卡的动作键上)发起的写操作,批准后整批执行;对话流里对应一张审批卡
/// (措辞见 <see cref="AiApprovalCard" />)。
/// </summary>
public sealed class AiPendingApproval
{
    private AiPendingApproval(IReadOnlyList<AiToolCall> calls, AiChatItemViewModel card, AiResultAction? source)
    {
        Calls = calls;
        Card = card;
        Source = source;
    }

    /// <summary>批准后要执行的调用(按模型给出的顺序)。</summary>
    public IReadOnlyList<AiToolCall> Calls { get; }

    public AiChatItemViewModel Card { get; }

    /// <summary>用户从结果卡的动作键上点出来的那次请求(模型回合里发起的没有)。</summary>
    public AiResultAction? Source { get; }

    /// <summary>是不是用户点出来的(不是模型的回合):执行完不回喂模型、也不续跑对话循环。</summary>
    public bool FromResultCard => Source is not null;

    /// <summary>模型要做的写操作:建卡并记下这批调用。</summary>
    public static AiPendingApproval For(IReadOnlyList<(AiToolCall Call, AiToolRisk Risk)> pending,
        string approvalMode, AiToolPresenters presenters) =>
        new(pending.Select(p => p.Call).ToList(), AiApprovalCard.Create(pending, approvalMode, presenters), null);

    /// <summary>结果卡上的动作键:一条调用,审批卡上用模块讲好的说明句(「播放《…」」)。</summary>
    public static AiPendingApproval ForResultAction(AiToolCall call, AiResultAction action, AiToolRisk risk,
        string approvalMode, AiToolPresenters presenters) =>
        new([call], AiApprovalCard.Create([(call, risk)], approvalMode, presenters, action.Note), action);

    /// <summary>定案(批准或拒绝):卡上记下结果,动作键收起。</summary>
    public void Resolve(string state) => Card.Resolve(state);
}
