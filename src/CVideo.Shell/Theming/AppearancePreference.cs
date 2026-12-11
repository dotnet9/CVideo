using CVideo.Infrastructure.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CVideo.Shell.Theming;

/// <summary>
/// 深浅外观偏好:设置文件里存 light / dark,没存过用产品默认;启动时套到宿主主题,之后无论哪个入口
/// (标题栏月亮钮、设置页切换钮)改了外观,都同步回偏好并落盘——下次启动还是用户选的那套。
/// 只管"偏好 ⇄ 设置文件 ⇄ 主题"这一件事;套主题的动作可注入(单测不必起宿主,快照工具可换自己的根)。
/// </summary>
public sealed partial class AppearancePreference : ObservableObject, IDisposable
{
    private readonly SettingsStore _settings;
    private Action<bool>? _apply;
    private bool _initialized;

    /// <summary>当前外观(ShellAppearance.Light / Dark);启动套用之前是空串。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDark))]
    public partial string Value { get; private set; } = string.Empty;

    /// <param name="settings">应用级设置文件。</param>
    /// <param name="defaultAppearance">产品默认外观(ShellAppearance.Light / Dark;认不出按浅色)。</param>
    public AppearancePreference(SettingsStore settings, string? defaultAppearance)
    {
        _settings = settings;
        Default = ShellAppearance.Normalize(defaultAppearance) ?? ShellAppearance.Light;
    }

    /// <summary>产品默认外观(用户没选过时用它)。</summary>
    public string Default { get; }

    public bool IsDark => Value == ShellAppearance.Dark;

    /// <summary>外观变了:启动定下外观、用户切换、或主题在别处被改。</summary>
    public event EventHandler? Changed;

    /// <summary>宿主就绪后注入套主题的动作(ShadcnTheme.SetDark);注入时若已初始化,立刻按当前偏好套一次。</summary>
    public void BindApply(Action<bool> apply)
    {
        _apply = apply;
        if (_initialized)
        {
            apply(IsDark);
        }
    }

    /// <summary>切换深浅(标题栏月亮钮 / 设置页「主题」行):与当前相反的那套。</summary>
    [RelayCommand]
    private void Toggle() => Set(IsDark ? ShellAppearance.Light : ShellAppearance.Dark);

    /// <summary>启动:读设置 → 定外观 → 套主题。重复调用无事发生(各入口都可能在启动链路上调它)。</summary>
    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        Adopt(ShellAppearance.Normalize(_settings.Load().Appearance) ?? Default, persist: false, apply: true);
    }

    /// <summary>切换外观并落盘;与当前相同或认不出的取值无事发生。</summary>
    public void Set(string? appearance)
    {
        if (ShellAppearance.Normalize(appearance) is { } value && value != Value)
        {
            Adopt(value, persist: true, apply: true);
        }
    }

    /// <summary>主题在别处被改成这个深浅:跟随并落盘;主题已是该外观,不必再套。</summary>
    public void Follow(bool isDark)
    {
        var value = ShellAppearance.Name(isDark);
        if (value != Value)
        {
            Adopt(value, persist: true, apply: false);
        }
    }

    public void Dispose()
    {
    }

    private void Adopt(string value, bool persist, bool apply)
    {
        if (persist)
        {
            // 只落外观偏好,不把设置页里别的未保存草稿一起写盘。
            _settings.Save(_settings.Load() with { Appearance = value });
        }

        if (apply)
        {
            _apply?.Invoke(value == ShellAppearance.Dark);
        }

        Value = value; // 最后落值:订阅方(换月亮/太阳图标)看到的变化发生时主题已经切完
    }

    // PropertyChanged 由基类发出(界面据此换月亮/太阳图标);Changed 是给不绑界面的订阅方留的简便事件。
    partial void OnValueChanged(string value) => Changed?.Invoke(this, EventArgs.Empty);
}
