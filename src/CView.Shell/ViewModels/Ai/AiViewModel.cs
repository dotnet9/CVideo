using System.Collections.ObjectModel;
using System.Text.Json;
using CVideo.Content.Ai;
using CVideo.Infrastructure.Cinema;
using CVideo.Infrastructure.Intelligence;
using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Platform;
using CVideo.Infrastructure.TV;
using CVideo.Shell.ViewModels.Ai.Cards;
using CVideo.Shell.ViewModels.Ai.Input;
using CVideo.Shell.ViewModels.Ai.Presenting;
using CVideo.Shell.ViewModels.Ai.Prompting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels.Ai;

/// <summary>
/// AI 助手面板:OpenAI 兼容协议(DeepSeek/Kimi/GLM/Ollama 一套),工具调用代理循环,
/// 73 件工具按三档模式(快速 24/标准 40/深度 73)发给模型,写操作按审批档
/// (逐项/仅高危/自动)决定是否先问用户;执行轨迹(每次调用与结果)全量落在对话流里,结果即事实。
/// </summary>
public partial class AiViewModel : ObservableObject
{
    private readonly AiTools _tools;
    private readonly SettingsStore _settings;
    private readonly IReadOnlySet<AiToolModule>? _modules;

    /// <summary>运行时能力边界:设置页模块开关的即时交集(空 = 不再收窄)。</summary>
    private IReadOnlySet<AiToolModule>? _runtimeModules;

    /// <summary>控制工具:任何模块集下都保留(过滤豁免)。</summary>
    public const string AskUserTool = "ask_user";

    /// <summary>ask_user 挂起:等用户点选项或自由输入,TCS 结果即工具回执。</summary>
    private TaskCompletionSource<string>? _pendingAsk;
    private AiChatItemViewModel? _pendingAskCard;
    private AiToolCall? _pendingAskCall;

    /// <summary>输入历史(↑↓ 翻查;翻到哪一句由它定,写进输入框在这里)。</summary>
    private readonly AiInputHistory _inputHistory = new();

    /// <summary>生成循环的取消源(停止生成)。</summary>
    private CancellationTokenSource? _loopCts;

    private readonly LlmClient _client;

    /// <summary>产品默认审批档:设置里没填档时用它(与 ShellViewModel 的取法一致)。</summary>
    private readonly string _defaultApprovalMode;
    private readonly AiToolPresenters _presenters;
    private readonly Func<string> _welcomeText;
    private readonly List<AiMessage> _history;

    /// <summary>挂起的待审批批(模型的写操作,或用户从结果卡的动作键上点出来的);对话流里对应一张审批卡。</summary>
    private AiPendingApproval? _pending;

    /// <summary>这一轮攒下的轨迹与结果卡:工具每回一次结果就记一笔,交给这一轮的最终回复。</summary>
    private readonly AiTurnTrace _turn;

    /// <summary>结果卡上的动作被拍板后的产品反馈(拒绝播放弹 toast 之类);没给就没有。</summary>
    private readonly Action<AiResultAction, bool>? _resultActionResolved;

    /// <summary>开场白那一条(切语言时重写正文;用户一发问它就只是普通的历史项)。</summary>
    private readonly AiChatItemViewModel _welcomeCard;

    public AiViewModel(AiTools tools, SettingsStore settings,
        IReadOnlySet<AiToolModule>? modules = null,
        IReadOnlyList<WelcomeCaseViewModel>? welcomeCases = null,
        AiAssistantOptions? options = null,
        string defaultApprovalMode = "each")
    {
        _tools = tools;
        _settings = settings;
        _modules = modules;
        _welcomeCases = welcomeCases;
        _defaultApprovalMode = defaultApprovalMode;
        _client = options?.Client ?? new LlmClient();
        _presenters = options?.Presenters is { Count: > 0 } presenters
            ? new AiToolPresenters(presenters)
            : AiToolPresenters.None;
        _turn = new AiTurnTrace(options?.ResultPresenters is { Count: > 0 } resultPresenters
            ? new AiResultPresenters(resultPresenters)
            : AiResultPresenters.None);
        _resultActionResolved = options?.ResultActionResolved;
        _welcomeText = options?.WelcomeText ?? (() => Tr.F(Lang.Ai.Welcome, tools.Specs.Count));
        _history = [AiMessage.System(CurrentSystemPrompt())];
        _welcomeCard = new AiChatItemViewModel("assistant", _welcomeText());
        Messages.Add(_welcomeCard);
        // 欢迎页显隐与编辑可用性跟随消息集合变化(种子/清空/重生成都走这里)。
        Messages.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ShowWelcome));
            OnPropertyChanged(nameof(CanEdit));
        };
    }

    public ObservableCollection<AiChatItemViewModel> Messages { get; } = new();

    /// <summary>回复正文追加(流式)时触发,视图据此滚到底。</summary>
    public event EventHandler? ChatAppended;

    /// <summary>跟进建议 chips(每轮回复后刷新;点按即发送)。</summary>
    public ObservableCollection<string> Suggestions { get; } = new();

    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>欢迎页:对话还没有真实往来(只有开场白)时展示案例卡。</summary>
    public bool ShowWelcome => Messages.Count <= 1;

    /// <summary>有没有可编辑的最后一条用户消息。</summary>
    public bool CanEdit => Messages.Any(m => m.Kind == "user");

    [ObservableProperty]
    public partial string Input { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusLine { get; set; } = Tr.R(Lang.Ai.Ready);

    /// <summary>
    /// 浮窗头部小字(原型 .ai-head small):当前模型来源——配置了模型显模型名,只有地址显主机名,
    /// 什么都没有保持说明文案。每轮对话开头与浮窗附树时刷新(设置即改即反映)。
    /// </summary>
    public string SourceHeadline
    {
        get
        {
            var app = _settings.Load();
            var model = app.AiModel?.Trim();
            if (!string.IsNullOrEmpty(model))
            {
                return Tr.F(Lang.Ai.SourceHeadlineFormat, model);
            }

            var baseUrl = app.AiBaseUrl?.Trim();
            if (!string.IsNullOrEmpty(baseUrl))
            {
                try
                {
                    return Tr.F(Lang.Ai.SourceHeadlineFormat, new Uri(baseUrl).Host);
                }
                catch (UriFormatException)
                {
                    // 地址不成形:按未配置处理
                }
            }

            return Tr.F(Lang.Ai.SourceHeadlineFallback);
        }
    }

    /// <summary>设置变了(或浮窗重新附树)让头部小字重算。</summary>
    public void RefreshSourceHeadline() => OnPropertyChanged(nameof(SourceHeadline));

    /// <summary>状态行有没有值得显示的内容(就绪时藏起,紧凑界面不留空行)。</summary>
    public bool ShowStatus => StatusLine != Tr.R(Lang.Ai.Ready);

    partial void OnStatusLineChanged(string value) => OnPropertyChanged(nameof(ShowStatus));

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [RelayCommand]
    private async Task SendAsync() => await SendTextAsync(Input);

    /// <summary>建议 chips 点按:直接以该文案发送。</summary>
    [RelayCommand]
    private async Task SendSuggestionAsync(string? text) => await SendTextAsync(text ?? string.Empty);

    private async Task SendTextAsync(string raw)
    {
        var text = raw.Trim();
        if (text.Length == 0)
        {
            return;
        }

        // ask_user 挂起:自由输入即回答(不需要暂停等待别的动作)。
        if (_pendingAsk is not null)
        {
            Input = string.Empty;
            await AnswerAskAsync(text);
            return;
        }

        if (IsBusy || _pending is not null)
        {
            StatusLine = IsBusy ? Tr.R(Lang.Ai.BusyCanStop) : Tr.R(Lang.Ai.WaitingApproval);
            return;
        }

        _inputHistory.Record(text);
        Input = string.Empty;
        Suggestions.Clear();
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(ShowWelcome));
        Messages.Add(AiChatItemViewModel.User(text));
        _history.Add(AiMessage.User(text));
        _turn.Reset(); // 新一轮:上一轮没交出去的轨迹与结果卡作废
        await RunLoopAsync();
    }

    /// <summary>案例卡点按:把场景提示词填进输入框(用户可改后再发)。</summary>
    [RelayCommand]
    private void UseCase(string prompt) => Input = prompt;

    /// <summary>输入历史翻查:↑ 逐条向更早,↓ 回向更新;首次 ↑ 暂存当前草稿,手动改字退出翻查。</summary>
    public void BrowseInputHistory(int direction)
    {
        if (_inputHistory.Browse(direction, Input) is { } text)
        {
            Input = text;
        }
    }

    private readonly IReadOnlyList<WelcomeCaseViewModel>? _welcomeCases;

    /// <summary>欢迎页案例卡:产品配置优先(product.json 的 welcomeCases),缺省用内置通用集。</summary>
    public IReadOnlyList<WelcomeCaseViewModel> WelcomeCases => _welcomeCases ?? DefaultWelcomeCases;

    private static IReadOnlyList<WelcomeCaseViewModel> DefaultWelcomeCases { get; } =
    [
        new(Tr.R(Lang.Ai.CaseNewTitle), Tr.R(Lang.Ai.CaseNewDetail), Tr.R(Lang.Ai.CaseNewPrompt)),
        new(Tr.R(Lang.Ai.CaseCheckupTitle), Tr.R(Lang.Ai.CaseCheckupDetail), Tr.R(Lang.Ai.CaseCheckupPrompt)),
        new(Tr.R(Lang.Ai.CaseOrganizeTitle), Tr.R(Lang.Ai.CaseOrganizeDetail), Tr.R(Lang.Ai.CaseOrganizePrompt)),
        new(Tr.R(Lang.Ai.CaseTonightTitle), Tr.R(Lang.Ai.CaseTonightDetail), Tr.R(Lang.Ai.CaseTonightPrompt)),
        new(Tr.R(Lang.Ai.CaseSearchTitle), Tr.R(Lang.Ai.CaseSearchDetail), Tr.R(Lang.Ai.CaseSearchPrompt)),
        new(Tr.R(Lang.Ai.CaseCleanupTitle), Tr.R(Lang.Ai.CaseCleanupDetail), Tr.R(Lang.Ai.CaseCleanupPrompt)),
    ];

    /// <summary>语言切换:开场白与欢迎案例卡切到对应语言文案。</summary>
    public void WelcomeCasesApplyLanguage(bool isChinese)
    {
        foreach (var welcomeCase in WelcomeCases)
        {
            welcomeCase.ApplyLanguage(isChinese);
        }

        // 开场白还在流的首位(没被编辑/回滚动过)就重写成新语言。
        if (Messages.Count > 0 && ReferenceEquals(Messages[0], _welcomeCard))
        {
            _welcomeCard.Text = _welcomeText();
        }
    }

    /// <summary>编辑最后一条用户消息:截断该轮(历史与对话流同步),文本回填输入框。</summary>
    [RelayCommand]
    private void EditLastUser()
    {
        if (IsBusy || _pending is not null)
        {
            return;
        }

        var cut = _history.FindLastIndex(m => m.Role == "user");
        if (cut < 0)
        {
            return;
        }

        var text = _history[cut].Content ?? string.Empty;
        _history.RemoveRange(cut, _history.Count - cut);
        var lastUserCard = -1;
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (Messages[i].Kind == "user")
            {
                lastUserCard = i;
                break;
            }
        }

        if (lastUserCard >= 0)
        {
            for (var i = Messages.Count - 1; i >= lastUserCard; i--)
            {
                Messages.RemoveAt(i);
            }
        }

        Input = text;
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(CanEdit));
        StatusLine = Tr.R(Lang.Ai.EditedReloaded);
    }

    /// <summary>最新一条助手项标记 IsLast(悬停显示「重新生成」)。</summary>
    private void MarkLastAssistant()
    {
        var marked = false;
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (Messages[i].Kind != "assistant")
            {
                continue;
            }

            Messages[i].IsLast = !marked;
            if (marked)
            {
                Messages[i].IsLast = false;
            }
            else
            {
                marked = true;
            }
        }
    }

    /// <summary>重新生成:回滚到最后一条用户消息(历史与对话流同步截断)后重跑。</summary>
    [RelayCommand]
    private async Task RegenerateAsync()
    {
        if (IsBusy || _pending is not null)
        {
            return;
        }

        var cut = _history.FindLastIndex(m => m.Role == "user");
        if (cut < 0)
        {
            return;
        }

        _history.RemoveRange(cut + 1, _history.Count - cut - 1);
        var lastUserCard = -1;
        for (var i = Messages.Count - 1; i >= 0; i--)
        {
            if (Messages[i].Kind == "user")
            {
                lastUserCard = i;
                break;
            }
        }

        if (lastUserCard >= 0)
        {
            for (var i = Messages.Count - 1; i > lastUserCard; i--)
            {
                Messages.RemoveAt(i);
            }
        }

        Suggestions.Clear();
        OnPropertyChanged(nameof(HasSuggestions));
        _turn.Reset(); // 重来一遍:上一遍的轨迹与结果卡不跟着走
        await RunLoopAsync();
    }

    /// <summary>有效模块集 = 产品静态集 ∩ 运行时开关集(ask_user 恒可用,不走模块)。</summary>
    private IReadOnlySet<AiToolModule>? EffectiveModules()
    {
        if (_modules is null)
        {
            return _runtimeModules;
        }

        if (_runtimeModules is null)
        {
            return _modules;
        }

        var both = new HashSet<AiToolModule>(_modules);
        both.IntersectWith(_runtimeModules);
        return both;
    }

    /// <summary>当前系统提示词(检查与诊断可读):角色提示词在前,身份 + 能力边界 + 工具规则在后。</summary>
    public string CurrentSystemPrompt() => AiPromptBuilder.Build(_settings, EffectiveModules());

    /// <summary>Shell 推送运行时模块开关交集(设置页开关变化即生效)。</summary>
    public void ApplyRuntimeModules(IReadOnlySet<AiToolModule>? runtime)
    {
        _runtimeModules = runtime;
        _history[0] = AiMessage.System(CurrentSystemPrompt());
    }

    /// <summary>候选工具(能力边界 + 档位过滤;ask_user 恒在;检查台直接断言这条链)。</summary>
    public IReadOnlyList<AiToolSpec> CandidateSpecs(string toolMode, IReadOnlySet<AiToolModule>? effective)
    {
        var set = effective ?? EffectiveModules();
        return _tools.Specs
            .Where(s => s.Def.Name == AskUserTool
                || set is null || set.Contains(s.Module))
            .Where(s => AiPolicy.InCandidates(s, toolMode))
            .ToList();
    }

    /// <summary>代理循环:调模型 → 有工具调用就执行并回喂,直到给出文本回复或轮数用尽。</summary>
    private async Task RunLoopAsync()
    {
        _loopCts?.Dispose();
        _loopCts = new CancellationTokenSource();
        IsBusy = true;
        OnPropertyChanged(nameof(CanStop));
        try
        {
            var app = _settings.Load();
            RefreshSourceHeadline(); // 每轮开头重读设置:来源小字即改即反映
            var baseUrl = app.AiBaseUrl?.Trim();
            var apiKey = app.AiApiKey?.Trim() ?? string.Empty;
            var model = app.AiModel?.Trim();
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(model))
            {
                AddAssistant(Tr.R(Lang.Ai.NotConfigured));
                return;
            }

            var toolMode = AiPolicy.NormalizeToolMode(app.AiToolMode);
            var approvalMode = AiPolicy.NormalizeApprovalMode(app.AiApprovalMode, app.AiAutoApprove, _defaultApprovalMode);
            var maxRounds = AiPolicy.MaxRounds(toolMode);
            var effective = EffectiveModules();
            _history[0] = AiMessage.System(CurrentSystemPrompt());
            var specs = CandidateSpecs(toolMode, effective).ToList();
            var toolDefs = specs.Select(s => s.Def).ToList();
            var turnStart = Messages.Count;
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            for (var round = 0; round < maxRounds; round++)
            {
                StatusLine = Tr.F(Lang.Ai.ThinkingRounds, round + 1, maxRounds);
                // 流式:内容增量实时打进一张活卡;有工具调用时活卡撤掉走原路径。
                var liveCard = (AiChatItemViewModel?)null;
                var result = await _client.ChatStreamAsync(baseUrl, apiKey, model, _history, toolDefs,
                    cancellationToken: _loopCts!.Token,
                    onDelta: accumulated =>
                    {
                        if (liveCard is null)
                        {
                            liveCard = AiChatItemViewModel.Streaming();
                            Messages.Insert(turnStart, liveCard);
                        }

                        liveCard.Text = accumulated;
                        ChatAppended?.Invoke(this, EventArgs.Empty);
                    });

                if (!result.HasToolCalls)
                {
                    CollapseTurn(turnStart);
                    var reply = string.IsNullOrWhiteSpace(result.Content) ? Tr.R(Lang.Ai.NoModelContent) : result.Content;
                    var turn = _turn.HandOver(RunResultActionCommand);
                    var finalCard = AiChatItemViewModel.Assistant(
                        reply, turn.Lines, turn.Steps, stopwatch.Elapsed.TotalSeconds, turn.Cards);
                    // 流式活卡原地替换成最终卡(否则活卡残留,一次回答上屏两次)。
                    if (liveCard is not null && Messages.IndexOf(liveCard) is >= 0 and var liveIdx)
                    {
                        Messages[liveIdx] = finalCard;
                    }
                    else
                    {
                        Messages.Insert(turnStart, finalCard);
                    }
                    MarkLastAssistant();
                    ExtractActionChoices(reply);
                    RefreshSuggestions();
                    StatusLine = Tr.R(Lang.Ai.Ready);
                    return;
                }

                liveCard?.Text = string.Empty;
                if (liveCard is not null && Messages.IndexOf(liveCard) is >= 0 and var liveIndex)
                {
                    Messages.RemoveAt(liveIndex);
                }

                // 模型要调工具:先补助手消息,再逐个执行或挂审批。
                _history.Add(AiMessage.AssistantWithCalls(result.ToolCalls));
                var pending = new List<(AiToolCall Call, AiToolRisk Risk)>();
                foreach (var call in result.ToolCalls)
                {
                    var spec = specs.FirstOrDefault(s => s.Def.Name == call.Name)
                        ?? _tools.Specs.FirstOrDefault(s => s.Def.Name == call.Name);
                    AddToolCall(call);

                    // ask_user:暂停循环,等用户点选项或自由输入再回执续跑。
                    if (call.Name == AskUserTool)
                    {
                        await PauseForAskAsync(call);
                        return;
                    }

                    // 能力边界:模块被运行时关掉的工具直接拒绝并给开启路径。
                    if (spec is { } gated && effective is not null && !effective.Contains(gated.Module))
                    {
                        _history.Add(AiMessage.ToolResult(call.Id,
                            JsonSerializer.Serialize(new
                            {
                                ok = false,
                                error = $"该模块已在设置里放下,工具不可用;到设置页重新开启「{AiPromptBuilder.ModuleName(gated.Module)}」后重试。",
                            })));
                        Messages.Add(new AiChatItemViewModel("toolresult",
                            Tr.R(Lang.Ai.GatedResult)) { ToolName = call.Name });
                        _turn.Note(Tr.F(Lang.Ai.GatedTrace, call.Name));
                        continue;
                    }

                    if (spec is { } found
                        && AiPolicy.ShouldAsk(found.Kind, found.Risk, approvalMode))
                    {
                        pending.Add((call, found.Risk));
                    }
                    else
                    {
                        await ExecuteAndRecordAsync(call);
                    }
                }

                if (pending.Count > 0)
                {
                    // 有写操作等批准:挂起,循环交由批准 / 拒绝按钮续跑。
                    _pending = AiPendingApproval.For(pending, approvalMode, _presenters);
                    Messages.Add(_pending.Card);
                    StatusLine = Tr.R(Lang.Ai.WaitingApprovalShort);
                    return;
                }

                // 全部免审批执行完,继续下一轮。
            }

            AddAssistant(Tr.R(Lang.Ai.MaxRounds));
            StatusLine = Tr.R(Lang.Ai.Ready);
        }
        catch (OperationCanceledException)
        {
            // 停止生成:半截回答已留在对话流,原提问放回输入框;历史保留截断文本保持上下文连贯。
            var lastUser = _history.FindLast(m => m.Role == "user");
            if (lastUser is not null)
            {
                Input = lastUser.Content ?? string.Empty;
            }

            var partial = Messages.LastOrDefault(m => m.Kind == "assistant" && m.HasText);
            if (partial is not null && !string.IsNullOrWhiteSpace(partial.Text))
            {
                _history.Add(AiMessage.Assistant(partial.Text));
            }

            StatusLine = Tr.R(Lang.Ai.StoppedKept);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
            or System.Net.Sockets.SocketException or TaskCanceledException or JsonException)
        {
            AddError(Tr.F(Lang.Ai.CallFailed, ex.Message));
            StatusLine = Tr.R(Lang.Ai.Ready);
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanStop));
        }
    }

    /// <summary>正在生成时可点「停止」。</summary>
    public bool CanStop => IsBusy;

    /// <summary>停止生成:取消循环,保留已流出的半截回答。</summary>
    [RelayCommand]
    private void StopGeneration()
    {
        if (IsBusy)
        {
            _loopCts?.Cancel();
            StatusLine = Tr.R(Lang.Ai.Stopping);
        }
    }

    /// <summary>ask_user 暂停:问题卡 + 选项 chips;TCS 等用户点选或自由输入。</summary>
    private Task PauseForAskAsync(AiToolCall call)
    {
        string question = call.Name;
        var options = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(call.ArgumentsJson);
            if (doc.RootElement.TryGetProperty("question", out var q))
            {
                question = q.GetString() ?? question;
            }

            if (doc.RootElement.TryGetProperty("options", out var opts)
                && opts.ValueKind == JsonValueKind.Array)
            {
                options = opts.EnumerateArray()
                    .Select(o => o.GetString() ?? string.Empty)
                    .Where(o => o.Length > 0)
                    .Take(4)
                    .ToList();
            }
        }
        catch (JsonException)
        {
            // 坏参数也照常暂停:只问不给选项,用户可自由回答。
        }

        _pendingAskCall = call;
        _pendingAsk = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingAskCard = new AiChatItemViewModel("question", question);
        foreach (var option in options)
        {
            _pendingAskCard.Options.Add(option);
        }

        Messages.Add(_pendingAskCard);
        _turn.Note($"ask_user:{Clip(question, 30)}");
        StatusLine = Tr.R(Lang.Ai.AwaitingAnswer);
        return _pendingAsk.Task;
    }

    /// <summary>问卡选项点选(问卡 AnswerAskCommand)。</summary>
    [RelayCommand]
    private Task AnswerAsk(string? option) => AnswerAskAsync(option ?? string.Empty);

    /// <summary>点选项或自由输入回答 ask_user:回执进历史,续跑循环。</summary>
    public async Task AnswerAskAsync(string answer)
    {
        if (_pendingAsk is null || _pendingAskCall is null)
        {
            return;
        }

        var call = _pendingAskCall;
        _pendingAskCall = null;
        _pendingAskCard?.Resolve(Tr.F(Lang.Ai.AnsweredState, answer));
        _pendingAskCard = null;
        _pendingAsk.TrySetResult(answer);
        _pendingAsk = null;

        IsBusy = true;
        try
        {
            var json = JsonSerializer.Serialize(new { ok = true, answer });
            _history.Add(AiMessage.ToolResult(call.Id, json));
            await RunLoopAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>ask_user 是否挂起(问卡选项/自由输入都可回答)。</summary>
    public bool PendingAsk => _pendingAsk is not null;

    [RelayCommand]
    private async Task ApproveAsync()
    {
        if (_pending is not { } pending)
        {
            return;
        }

        _pending = null;
        pending.Resolve(Tr.R(Lang.Ai.ApprovedState));
        IsBusy = true;
        try
        {
            if (pending.FromResultCard)
            {
                // 用户从结果卡上点出来的:执行完就完,这不是模型的回合(不回喂、不续跑)。
                await ExecuteUserActionAsync(pending.Calls[0]);
                _resultActionResolved?.Invoke(pending.Source!, true);
                return;
            }

            foreach (var call in pending.Calls)
            {
                await ExecuteAndRecordAsync(call);
            }

            await RunLoopAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RejectAsync()
    {
        if (_pending is not { } pending)
        {
            return;
        }

        _pending = null;
        pending.Resolve(Tr.R(Lang.Ai.RejectedState));
        if (pending.FromResultCard)
        {
            _resultActionResolved?.Invoke(pending.Source!, false);
            return; // 没有模型的回合要续:卡上留一句「已拒绝」即可
        }

        IsBusy = true;
        try
        {
            foreach (var call in pending.Calls)
            {
                var message = AiMessage.ToolResult(call.Id,
                    JsonSerializer.Serialize(new { ok = false, error = "用户拒绝了该操作" }));
                _history.Add(message);
                Messages.Add(new AiChatItemViewModel("toolresult", Tr.R(Lang.Ai.RejectedResultCard)) { ToolName = call.Name });
            }

            await RunLoopAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 结果卡上的动作键(如「播放」):一次用户点出来的工具调用请求,走与模型发起的调用同一道审批闸门——
    /// 该问就出审批卡(原型 requestPlay),免审直接做。执行结果不回喂模型(这不是模型的回合)。
    /// </summary>
    [RelayCommand]
    private async Task RunResultActionAsync(AiResultAction? action)
    {
        if (action is null || IsBusy)
        {
            return;
        }

        if (_pending is not null)
        {
            StatusLine = Tr.R(Lang.Ai.WaitingApproval); // 已有一张卡在等拍板:先把它定了
            return;
        }

        var spec = _tools.Specs.FirstOrDefault(s => s.Def.Name == action.ToolName);
        if (spec is null)
        {
            AddError(Tr.F(Lang.Ai.UnknownTool, action.ToolName));
            return;
        }

        var app = _settings.Load();
        var approvalMode = AiPolicy.NormalizeApprovalMode(app.AiApprovalMode, app.AiAutoApprove, _defaultApprovalMode);
        var call = new AiToolCall("ui_" + Guid.NewGuid().ToString("N"), action.ToolName, action.ArgumentsJson);
        if (AiPolicy.ShouldAsk(spec.Kind, spec.Risk, approvalMode))
        {
            _pending = AiPendingApproval.ForResultAction(call, action, spec.Risk, approvalMode, _presenters);
            Messages.Add(_pending.Card);
            StatusLine = Tr.R(Lang.Ai.WaitingApprovalShort);
            return;
        }

        IsBusy = true;
        try
        {
            await ExecuteUserActionAsync(call);
        }
        finally
        {
            IsBusy = false;
        }

        _resultActionResolved?.Invoke(action, true); // 免审直接做了
    }

    /// <summary>执行用户点出来的工具调用:不回喂模型、不进轨迹;失败摆到对话流里(成功与否播放条 / 界面自己会说话)。</summary>
    private async Task ExecuteUserActionAsync(AiToolCall call)
    {
        try
        {
            var (ok, text) = AiToolOutcome.Parse(await _tools.DispatchAsync(call.Name, call.ArgumentsJson));
            if (!ok)
            {
                AddError(text);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException
            or HttpRequestException or TaskCanceledException or System.Net.Sockets.SocketException
            or System.IO.IOException or JsonException)
        {
            AddError(Tr.F(Lang.Ai.CallFailed, ex.Message));
        }
    }

    /// <summary>执行工具并把结果回喂历史与对话流(执行轨迹可见);这一轮的轨迹与结果卡各记一笔。</summary>
    private async Task ExecuteAndRecordAsync(AiToolCall call)
    {
        var json = await _tools.DispatchAsync(call.Name, call.ArgumentsJson);
        _history.Add(AiMessage.ToolResult(call.Id, json));
        var (_, text) = AiToolOutcome.Parse(json);
        Messages.Add(new AiChatItemViewModel("toolresult", text)
        {
            ToolName = call.Name,
            CallNote = _presenters.DescribeCall(call.Name, call.ArgumentsJson),
        });
        // 失败回执也原样进轨迹与模型上下文(模型据此自纠);结果卡只认成功的返回。
        _turn.Record($"{call.Name}:{Clip(text.Replace("\n", " ").Trim(), 46)}");
        _turn.Collect(call.Name, json);
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    /// <summary>把本轮的中间工具卡片从对话流移除(收进回复项的轨迹折叠卡)。</summary>
    private void CollapseTurn(int turnStart)
    {
        for (var i = Messages.Count - 1; i >= turnStart; i--)
        {
            if (Messages[i].Kind is "toolcall" or "toolresult")
            {
                Messages.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// 行动选择:回复里出现「选项A/B/…」或「A) B)」分叉时,把候选抽成可点 chips,
    /// 点按即以该选项文本继续对话。
    /// </summary>
    public ObservableCollection<string> ActionChoices { get; } = new();

    public bool HasActionChoices => ActionChoices.Count > 0;

    /// <summary>有行动候选时隐藏跟进建议(两排 chips 共用一行)。</summary>
    public bool NoActionChoices => !HasActionChoices;

    [RelayCommand]
    private async Task PickActionAsync(string? choice) => await SendTextAsync(choice ?? string.Empty);

    /// <summary>从回复正文抽候选选项(A./B./… 或 选项A:/选项B: 或 A) B)),刷成 chips。</summary>
    private void ExtractActionChoices(string reply)
    {
        ActionChoices.Clear();
        foreach (var choice in AiActionChoices.Extract(reply))
        {
            ActionChoices.Add(choice);
        }

        OnPropertyChanged(nameof(HasActionChoices));
        OnPropertyChanged(nameof(NoActionChoices));
    }

    /// <summary>跟进建议:固定三条高频动作(点按即发送)。</summary>
    private void RefreshSuggestions()
    {
        Suggestions.Clear();
        Suggestions.Add(Tr.R(Lang.Ai.SuggestSearch));
        Suggestions.Add(Tr.R(Lang.Ai.SuggestPlayFirst));
        Suggestions.Add(Tr.R(Lang.Ai.SuggestWatchLater));
        OnPropertyChanged(nameof(HasSuggestions));
    }

    private void AddAssistant(string text) =>
        Messages.Add(AiChatItemViewModel.Assistant(text));

    private void AddError(string text) =>
        Messages.Add(new AiChatItemViewModel("error", text));

    private void AddToolCall(AiToolCall call) =>
        Messages.Add(new AiChatItemViewModel("toolcall", string.Empty)
        {
            ToolName = call.Name,
            ArgsPreview = AiChatItemViewModel.PreviewArgs(call.ArgumentsJson),
            CallNote = _presenters.DescribeCall(call.Name, call.ArgumentsJson),
        });
}
