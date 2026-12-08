using CView.Infrastructure.Platform;
using CView.Shell.Theming;
using TKCode.Arc;
using Xunit;

namespace CView.Shell.Tests.Theming;

/// <summary>外观偏好:没存过用产品默认;存过的优先;切换即套用并落盘;主题在别处被改也跟随落盘;不动别的功能的设置。</summary>
public sealed class AppearancePreferenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"cview-appearance-{Guid.NewGuid():N}");
    private readonly SettingsStore _settings;
    private readonly List<ArcAppearance> _applied = [];

    public AppearancePreferenceTests()
    {
        Directory.CreateDirectory(_dir);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Initialize_WithoutSavedValue_UsesProductDefault()
    {
        var preference = Create();

        preference.Initialize();

        Assert.Equal(ShellAppearance.Dark, preference.Value);
        Assert.True(preference.IsDark);
        Assert.Equal(new[] { ArcAppearance.Dark }, _applied);
        Assert.Null(_settings.Load().Appearance); // 没选过就不落盘:产品默认以后改了跟着变
    }

    [Fact]
    public void Initialize_WithSavedValue_BeatProductDefault()
    {
        var preference = Create(saved: " Light ");

        preference.Initialize();

        Assert.Equal(ShellAppearance.Light, preference.Value);
        Assert.False(preference.IsDark);
        Assert.Equal(new[] { ArcAppearance.Light }, _applied);
    }

    [Fact]
    public void Initialize_WithUnrecognizedSavedValue_FallsBackToProductDefault()
    {
        var preference = Create(saved: "blue");

        preference.Initialize();

        Assert.Equal(ShellAppearance.Dark, preference.Value);
    }

    [Fact]
    public void Initialize_WithUnrecognizedProductDefault_FallsBackToLight()
    {
        var preference = Create(defaultAppearance: "system");

        preference.Initialize();

        Assert.Equal(ShellAppearance.Light, preference.Value);
    }

    [Fact]
    public void Initialize_Twice_AppliesOnce()
    {
        var preference = Create();
        preference.Initialize();

        preference.Initialize();

        Assert.Single(_applied);
    }

    [Fact]
    public void Set_AppliesPersistsAndNotifies()
    {
        var preference = Create();
        preference.Initialize();
        var changes = 0;
        preference.Changed += (_, _) => changes++;
        _applied.Clear();

        preference.Set("light");

        Assert.Equal(ShellAppearance.Light, preference.Value);
        Assert.Equal(new[] { ArcAppearance.Light }, _applied);
        Assert.Equal("light", _settings.Load().Appearance);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Set_SameOrUnrecognizedValue_DoesNothing()
    {
        var preference = Create();
        preference.Initialize();
        var changes = 0;
        preference.Changed += (_, _) => changes++;
        _applied.Clear();

        preference.Set("dark");
        preference.Set("blue");
        preference.Set(null);

        Assert.Equal(ShellAppearance.Dark, preference.Value);
        Assert.Empty(_applied);
        Assert.Equal(0, changes);
        Assert.Null(_settings.Load().Appearance);
    }

    [Fact]
    public void Follow_ThemeChangedElsewhere_PersistsWithoutReapplying()
    {
        var preference = Create();
        preference.Initialize();
        var changes = 0;
        preference.Changed += (_, _) => changes++;
        _applied.Clear();

        preference.Follow(isDark: false); // 设置页的 ThemeSwitcher 切到了浅色

        Assert.Equal(ShellAppearance.Light, preference.Value);
        Assert.Equal("light", _settings.Load().Appearance);
        Assert.Equal(1, changes);
        Assert.Empty(_applied); // 主题已经是浅色,不必再套一遍
    }

    [Fact]
    public void Follow_SameAppearance_DoesNothing()
    {
        var preference = Create();
        preference.Initialize();
        var changes = 0;
        preference.Changed += (_, _) => changes++;

        preference.Follow(isDark: true);

        Assert.Equal(0, changes);
        Assert.Null(_settings.Load().Appearance);
    }

    [Fact]
    public void Persist_KeepsOtherFeaturesSettings()
    {
        var preference = Create(saved: "light"); // 那笔设置里连带存了音量 0.35
        preference.Initialize();

        preference.Set("dark");

        var saved = _settings.Load();
        Assert.Equal("dark", saved.Appearance);
        Assert.Equal(0.35, saved.Volume);
    }

    [Fact]
    public void Toggle_SwitchesToTheOtherAppearance_AndNotifiesIsDark()
    {
        var preference = Create();
        preference.Initialize(); // 深色
        var isDarkChanges = 0;
        preference.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppearancePreference.IsDark))
            {
                isDarkChanges++;
            }
        };
        _applied.Clear();

        Assert.True(preference.ToggleCommand.CanExecute(null));
        preference.ToggleCommand.Execute(null);

        Assert.Equal(ShellAppearance.Light, preference.Value);
        Assert.Equal(new[] { ArcAppearance.Light }, _applied);
        Assert.Equal("light", _settings.Load().Appearance);
        Assert.Equal(1, isDarkChanges); // 标题栏据此换月亮 / 太阳图标
    }

    /// <summary>建偏好对象(套用动作记进列表);saved 非空时先在设置文件里存一笔外观,连带音量 0.35。</summary>
    private AppearancePreference Create(string? saved = null, string? defaultAppearance = ShellAppearance.Dark)
    {
        if (saved is not null)
        {
            _settings.Save(new AppSettings(LastLibraryPath: null) with { Appearance = saved, Volume = 0.35 });
        }

        return new AppearancePreference(_settings, defaultAppearance, _applied.Add);
    }
}
