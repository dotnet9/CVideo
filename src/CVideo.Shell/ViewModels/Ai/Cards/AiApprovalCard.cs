using CVideo.Content.Ai;
using CVideo.Infrastructure.Intelligence;
using CVideo.Shell.ViewModels.Ai.Presenting;
using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels.Ai.Cards;

/// <summary>
/// 审批卡:待批准的写操作(一条或多条)讲成一张卡——主体文本走通用措辞,
/// 只有一条时附一句人话(模块讲好的 <paramref name="note" />,或由模块解说员按参数讲:「播放《Sunset Lover》」)与发卡时的审批档。
/// 建出来就是挂起态(「待批准」,批准 / 拒绝键在);定了走 <see cref="AiChatItemViewModel.Resolve" />。
/// </summary>
public static class AiApprovalCard
{
    public static AiChatItemViewModel Create(
        IReadOnlyList<(AiToolCall Call, AiToolRisk Risk)> pending, string approvalMode, AiToolPresenters presenters,
        string? note = null)
    {
        var risky = pending.Any(p => p.Risk == AiToolRisk.High);
        var last = pending[^1].Call;
        var single = pending.Count == 1;
        var card = new AiChatItemViewModel("approval",
            single
                ? Tr.F(Lang.Ai.ApproveOne, last.Name, risky ? Tr.R(Lang.Ai.RiskHigh) : string.Empty)
                : Tr.F(Lang.Ai.ApproveMany, pending.Count, last.Name, risky ? Tr.R(Lang.Ai.RiskHighSome) : string.Empty))
        {
            ToolName = last.Name,
            ArgsPreview = AiChatItemViewModel.PreviewArgs(last.ArgumentsJson),
            CallNote = single ? note ?? presenters.DescribeCall(last.Name, last.ArgumentsJson) : null,
            ApprovalMode = approvalMode,
        };
        card.MarkPending();
        return card;
    }
}
