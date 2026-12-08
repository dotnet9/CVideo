using Avalonia.Threading;
using CView.Infrastructure.Intelligence;
using CView.Infrastructure.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lang = CView.Shell.Localization.Language;
using Tr = CView.Shell.Localization.Tr;

namespace CView.Shell.ViewModels;

/// <summary>
/// 设置页「本地语言模型」卡片的状态:包装 <see cref="LocalLlmRuntime" />,
/// 把后台阶段事件编组到 UI 线程,并负责开关记忆与档位记忆的持久化。
/// 点开关自动装好(Ollama 运行时 + Qwen 模型),「接入助手」把 AI 配置指向本机服务。
/// </summary>
public partial class LocalLlmViewModel : ObservableObject
{
    private readonly ShellViewModel _main;
    private readonly LocalLlmRuntime _runtime;
    private readonly LocalLlmHardware _hardware;
    private bool _deleteArmed;

    public LocalLlmViewModel(LocalLlmRuntime runtime, ShellViewModel main)
    {
        _runtime = runtime;
        _main = main;
        _hardware = LocalLlmHardwareProbe.Probe();
        _runtime.Changed += () => Dispatcher.UIThread.Post(RefreshFromRuntime);
    }

    /// <summary>底层运行时(退出时停服务、持久化开关记忆都要用它)。</summary>
    public LocalLlmRuntime Runtime => _runtime;

    /// <summary>应用退出时停本机服务;模型文件保留,下次启动再拉起。</summary>
    public void Shutdown() => _runtime.Shutdown();

    /// <summary>本机硬件一行文(内存/显卡/显存,实时探测)。</summary>
    public string HardwareLine => Tr.F(Lang.Llm.HardwarePrefix, _hardware.SummaryText);

    /// <summary>档位列表(标题追加硬件适配徽标与产品推荐星标)。</summary>
    public IReadOnlyList<LocalLlmOption> Options => DecorateOptions(_runtime.Catalog.Options);

    private IReadOnlyList<LocalLlmOption> DecorateOptions(IEnumerable<LocalLlmOption> options)
    {
        var recommended = _main.Product.RecommendedModelId;
        return options.Select(option =>
        {
            var kind = LocalLlmAdvisor.Fit(option, _hardware);
            var badge = LocalLlmAdvisor.Badge(kind);
            var star = option.Id == recommended && kind != LocalLlmFitKind.Insufficient
                ? Tr.R(Lang.Llm.RecommendBadge)
                : string.Empty;
            var suffix = kind == LocalLlmFitKind.Insufficient
                ? " · " + badge
                : " · " + badge + star;
            return option with { Title = option.Title + suffix };
        }).ToList();
    }

    [ObservableProperty]
    public partial string StageText { get; set; } = Tr.R(Lang.Llm.StageIdle);

    [ObservableProperty]
    public partial string StatusDetail { get; set; } = string.Empty;

    /// <summary>进度条百分比(0-100);非下载阶段隐藏。</summary>
    [ObservableProperty]
    public partial double ProgressPercent { get; set; }

    [ObservableProperty]
    public partial bool ShowProgress { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>开关绑定值(读取运行时记忆;点击走 ToggleCommand)。</summary>
    [ObservableProperty]
    public partial bool Enabled { get; set; }

    /// <summary>当前选中档位的 id(档位 chips 高亮)。</summary>
    [ObservableProperty]
    public partial string SelectedTierId { get; set; } = string.Empty;

    /// <summary>选中档位的说明行(适用场景 · 速度 · 内存)。</summary>
    [ObservableProperty]
    public partial string TierDetail { get; set; } = string.Empty;

    /// <summary>删除按钮的两段式确认状态。</summary>
    [ObservableProperty]
    public partial string DeleteLabel { get; set; } = Tr.R(Lang.Llm.DeleteData);

    /// <summary>运行时版本与已装模型一览(状态行下方的小字)。</summary>
    [ObservableProperty]
    public partial string EnvironmentLine { get; set; } = string.Empty;

    /// <summary>接入助手等操作的回执,短暂显示在卡片内。</summary>
    [ObservableProperty]
    public partial string Hint { get; set; } = string.Empty;

    /// <summary>启动时恢复持久化的开关与档位记忆(不触发下载);从未选过档时按产品推荐预选。</summary>
    public void LoadFromSettings(AppSettings app)
    {
        var preferred = app.LocalLlmModel;
        if (string.IsNullOrWhiteSpace(preferred) && !string.IsNullOrWhiteSpace(_main.Product.RecommendedModelId))
        {
            // 首次使用:按产品需求预选推荐档(相纸 4B-VL / 包场 3B-VL / 卡带 1.5B)。
            preferred = _main.Product.RecommendedModelId;
        }

        _runtime.RestoreSelectedOption(preferred ?? string.Empty);
        _runtime.SetEnabled(app.LocalLlmEnabled);
        RefreshFromRuntime();
    }

    /// <summary>把运行时的开关与档位记忆写进设置文件(增量更新,不动其它字段)。</summary>
    public void SaveToSettings()
    {
        var app = _main.Settings.Load();
        _main.Settings.Save(app with
        {
            LocalLlmEnabled = _runtime.IsEnabled,
            LocalLlmModel = _runtime.SelectedOptionId,
        });
    }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (_runtime.IsBusy)
        {
            return;
        }

        Hint = string.Empty;
        if (_runtime.IsEnabled)
        {
            await _runtime.DisableAsync().ConfigureAwait(true);
        }
        else
        {
            await _runtime.EnableAsync().ConfigureAwait(true);
        }

        SaveToSettings();
        RefreshFromRuntime();
    }

    /// <summary>换档位(设置页档位 chips 的 Tag);未装时运行时会自动补装。</summary>
    public async Task SelectTierAsync(string id)
    {
        Hint = string.Empty;
        await _runtime.SetSelectedOptionAsync(id).ConfigureAwait(true);
        SaveToSettings();
        RefreshFromRuntime();
    }

    [RelayCommand]
    private async Task StartServerAsync()
    {
        Hint = string.Empty;
        await _runtime.StartServerIfNeededAsync().ConfigureAwait(true);
        RefreshFromRuntime();
    }

    /// <summary>把 AI 助手配置指向本机服务并保存(用户随时可改回云端)。</summary>
    [RelayCommand]
    private void LinkAssistant()
    {
        _main.AiBaseUrl = LocalLlmRuntime.LocalBaseUrl;
        _main.AiApiKey = string.Empty;
        _main.AiModel = _runtime.SelectedOptionId;
        _main.SaveAppSettings();
        Hint = Tr.F(Lang.Llm.Linked, _runtime.SelectedOptionId);
        SaveToSettings();
    }

    /// <summary>删除运行时与模型;第一次点击只进入确认态,再点一次才真删。</summary>
    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!_deleteArmed)
        {
            _deleteArmed = true;
            DeleteLabel = Tr.R(Lang.Llm.DeleteConfirm);
            return;
        }

        _deleteArmed = false;
        DeleteLabel = Tr.R(Lang.Llm.DeleteData);
        await _runtime.UninstallAsync().ConfigureAwait(true);
        SaveToSettings();
        RefreshFromRuntime();
    }

    /// <summary>设置页挂载 / 手动刷新:探测环境并按需自愈(拉起服务、重建参数)。</summary>
    public async Task RefreshAsync()
    {
        await _runtime.RefreshStateAsync().ConfigureAwait(true);
        RefreshFromRuntime();
    }

    /// <summary>从运行时拉平全部可见状态(Changed 事件与操作后都会走这里)。</summary>
    private void RefreshFromRuntime()
    {
        Enabled = _runtime.IsEnabled;
        IsBusy = _runtime.IsBusy;
        ShowProgress = _runtime.IsBusy && _runtime.Progress is > 0 and < 1;
        ProgressPercent = Math.Round(_runtime.Progress * 100, 0);
        SelectedTierId = _runtime.SelectedOptionId;

        var option = _runtime.SelectedOption;
        TierDetail = string.Join(" · ",
            new[] { option.WhenToUse, option.Speed, option.Memory }.Where(s => !string.IsNullOrWhiteSpace(s)));

        StageText = ComposeStageText();
        StatusDetail = _runtime.Detail;

        var bits = new List<string>();
        if (_runtime.RuntimeVersion is { } version)
        {
            bits.Add($"Ollama {version}");
        }

        if (_runtime.IsServerRunning)
        {
            bits.Add(Tr.F(Lang.Llm.EnvServer, LocalLlmRuntime.LocalBaseUrl));
        }

        if (_runtime.InstalledModels.Count > 0)
        {
            bits.Add(Tr.F(Lang.Llm.EnvInstalled, string.Join("、", _runtime.InstalledModels)));
        }

        EnvironmentLine = string.Join(" · ", bits);
        OnPropertyChanged(nameof(Options));
    }

    private string ComposeStageText()
    {
        var percentText = $"{ProgressPercent:0}%";
        return _runtime.Stage switch
        {
            LocalLlmStage.Checking => Tr.R(Lang.Llm.StageChecking),
            LocalLlmStage.DownloadingRuntime => Tr.F(Lang.Llm.StageDownloadRuntime, percentText),
            LocalLlmStage.ExtractingRuntime => Tr.R(Lang.Llm.StageExtractRuntime),
            LocalLlmStage.StartingServer => Tr.R(Lang.Llm.StageStartingServer),
            LocalLlmStage.DownloadingModel => Tr.F(Lang.Llm.StageDownloadModel, percentText),
            LocalLlmStage.CreatingModel => Tr.F(Lang.Llm.StageCreatingModel, _runtime.Detail),
            LocalLlmStage.Ready => Tr.R(Lang.Llm.StageReady),
            LocalLlmStage.Failed => Tr.F(Lang.Llm.StageFailed, _runtime.Detail),
            _ => _runtime.IsRuntimeInstalled
                ? _runtime.InstalledModels.Contains(_runtime.SelectedOptionId)
                    ? _runtime.IsServerRunning ? Tr.R(Lang.Llm.StageReady) : Tr.R(Lang.Llm.StageStopped)
                    : Tr.R(Lang.Llm.StageModelMissing)
                : Tr.R(Lang.Llm.StageIdle),
        };
    }
}
