using System.Collections.ObjectModel;
using CVideo.Shell.ViewModels.Ai.Cards;
using CommunityToolkit.Mvvm.ComponentModel;
using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels.Ai;

/// <summary>对话流里的一条展示项。</summary>
public partial class AiChatItemViewModel : ObservableObject
{
    /// <summary>user / assistant / toolcall / toolresult / approval / question / error。</summary>
    public AiChatItemViewModel(string kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    public string Kind { get; }

    /// <summary>问卡(ask_user)的候选选项;点选即回答。</summary>
    public ObservableCollection<string> Options { get; } = new();

    /// <summary>问卡:有正文 + 选项才渲染选项区。</summary>
    public bool IsQuestion => Kind == "question";

    public bool HasOptions => IsQuestion && Options.Count > 0;

    /// <summary>主体文本(回复内容 / 工具结果摘要 / 错误信息;流式增量由宿主 VM 回写)。</summary>
    [ObservableProperty]
    public partial string Text { get; internal set; }

    public string? ToolName { get; init; }

    public string? ArgsPreview { get; init; }

    /// <summary>模块解说员给的这次调用的说明句(「播放《Sunset Lover》」);审批卡与执行途中的工具行都拿它讲人话。</summary>
    public string? CallNote { get; init; }

    /// <summary>审批卡:发卡时的审批档(each / highrisk / auto),界面据此写小字。</summary>
    public string? ApprovalMode { get; init; }

    /// <summary>参数摘要(工具调用行与审批卡共用;超长截断)。</summary>
    internal static string PreviewArgs(string argumentsJson) =>
        argumentsJson.Length <= 160 ? argumentsJson : argumentsJson[..160] + "…";

    /// <summary>审批卡片:等待用户批准 / 已批准 / 已拒绝。</summary>
    [ObservableProperty]
    public partial string? ApprovalState { get; private set; }

    /// <summary>回复项:执行轨迹行(每次工具调用一条短摘要),随折叠卡展示。</summary>
    public IReadOnlyList<string> ToolLines { get; init; } = [];

    /// <summary>回复项:结果卡(模块把这一轮只读工具的返回讲成的结构化行),画在回复气泡里。</summary>
    public IReadOnlyList<AiResultCardViewModel> ResultCards { get; private set; } = [];

    public bool HasResultCards => ResultCards.Count > 0;

    /// <summary>回复项:工具调用步数。</summary>
    public int Steps { get; init; }

    /// <summary>回复项:本轮耗时(秒)。</summary>
    public double Seconds { get; init; }

    /// <summary>回复项:元信息行(耗时 + 步数;user/error 无)。</summary>
    public string MetaLine => Kind == "assistant" && Steps > 0
        ? Tr.F(Lang.Ai.MetaSteps, Seconds, Steps)
        : string.Empty;

    /// <summary>回复项:执行轨迹折叠卡标题(步数;user/error 无)。</summary>
    public string TraceHeader => HasTrajectory
        ? Tr.F(Lang.Ai.TraceHeader, Steps)
        : string.Empty;

    /// <summary>回复项:有执行轨迹才渲染折叠卡。</summary>
    public bool HasTrajectory => ToolLines.Count > 0;

    public bool IsApproval => Kind == "approval";

    public bool ShowArgs => ToolName is not null;

    /// <summary>正文非空才渲染文本块(工具调用行没有正文)。</summary>
    public bool HasText => Text.Length > 0;

    /// <summary>助手项:正文走 Markdown 渲染。</summary>
    public bool IsAssistant => Kind == "assistant";

    /// <summary>用户消息:右侧强调色气泡(与 CVideo 对齐)。</summary>
    public bool IsUser => Kind == "user";

    /// <summary>非用户项:左侧助手/动作/审批布局。</summary>
    public bool IsNotUser => Kind != "user";

    /// <summary>错误项(调用失败 / 轮数用尽等)。</summary>
    public bool IsError => Kind == "error";

    /// <summary>工具调用 / 结果行:执行途中的一瞬,回复出来就收进回复的轨迹。</summary>
    public bool IsTool => Kind is "toolcall" or "toolresult";

    /// <summary>工具行是「发起调用」(⌘)还是「拿到了结果」(✓)。</summary>
    public bool IsToolCall => Kind == "toolcall";

    public bool IsToolResult => Kind == "toolresult";

    /// <summary>审批卡 / 工具行带模块解说员给的调用说明(「播放《Sunset Lover》」);审批卡没有就走通用措辞。</summary>
    public bool HasCallNote => CallNote is not null;

    private bool _resolved;
    private bool _traceOpen;

    /// <summary>审批卡还在等用户拍板(批准 / 拒绝键才显示);定了就只剩结果。</summary>
    public bool IsAwaitingApproval => IsApproval && !_resolved;

    /// <summary>问卡还在等用户回答(选项键与提示才显示);答了就只剩「已回答」。</summary>
    public bool IsAwaitingAnswer => IsQuestion && !_resolved;

    /// <summary>回复脚下的执行轨迹是否展开。</summary>
    public bool IsTraceOpen
    {
        get => _traceOpen;
        set => SetProperty(ref _traceOpen, value);
    }

    /// <summary>非助手项的普通文本块可见性(助手正文由 Markdown 块渲染)。</summary>
    public bool HasPlainText => HasText && !IsAssistant;

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(HasText));

    /// <summary>审批卡挂起时先落一句「待批准」——这时还没被处理,批准 / 拒绝键照常显示(处理走 Resolve)。</summary>
    internal void MarkPending()
    {
        _resolved = false;
        ApprovalState = Tr.R(Lang.Ai.PendingState);
    }

    /// <summary>审批卡 / 问卡被用户处理(批准、拒绝或回答):记下结果,动作键收起。</summary>
    public void Resolve(string state, string? note = null)
    {
        _resolved = true;
        ApprovalState = state;
        if (note is not null)
        {
            Text = note;
        }

        OnPropertyChanged(nameof(IsApproval));
        OnPropertyChanged(nameof(IsAwaitingApproval));
        OnPropertyChanged(nameof(IsAwaitingAnswer));
    }

    public static AiChatItemViewModel User(string text) => new("user", text);

    /// <summary>流式活卡:正文随增量变化。</summary>
    public static AiChatItemViewModel Streaming() => new("assistant", string.Empty);

    /// <summary>助手回复项:正文 + 执行轨迹 + 耗时步数 + 结果卡(轨迹收起、卡留在气泡里)。</summary>
    public static AiChatItemViewModel Assistant(string text,
        IReadOnlyList<string>? toolLines = null, int steps = 0, double seconds = 0,
        IReadOnlyList<AiResultCardViewModel>? resultCards = null) => new("assistant", text)
    {
        ToolLines = toolLines ?? [],
        Steps = steps,
        Seconds = seconds,
        ResultCards = resultCards ?? [],
    };

    /// <summary>鼠标悬停:复制/编辑按钮只在悬停时显示。</summary>
    [ObservableProperty]
    public partial bool IsHovered { get; set; }

    /// <summary>最后一条助手回复:悬停时才显「重新生成」。</summary>
    [ObservableProperty]
    public partial bool IsLast { get; set; }
}
