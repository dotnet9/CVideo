using CommunityToolkit.Mvvm.ComponentModel;

namespace CVideo.Shell.ViewModels.Ai;

/// <summary>欢迎页案例卡:中英双文案,按界面语言切换显示(英文缺省回落中文)。</summary>
public sealed class WelcomeCaseViewModel : ObservableObject
{
    private readonly string _title;
    private readonly string _detail;
    private readonly string _prompt;
    private readonly string? _titleEn;
    private readonly string? _detailEn;
    private readonly string? _promptEn;
    private bool _isChinese = true;

    public WelcomeCaseViewModel(string title, string detail, string prompt,
        string? titleEn = null, string? detailEn = null, string? promptEn = null)
    {
        _title = title;
        _detail = detail;
        _prompt = prompt;
        _titleEn = titleEn;
        _detailEn = detailEn;
        _promptEn = promptEn;
    }

    /// <summary>案例标题(当前语言)。</summary>
    public string Title => Pick(_title, _titleEn);

    /// <summary>案例说明(当前语言)。</summary>
    public string Detail => Pick(_detail, _detailEn);

    /// <summary>案例提示词(当前语言)。</summary>
    public string Prompt => Pick(_prompt, _promptEn);

    /// <summary>语言切换:英文界面用 En 文案,En 缺省回落中文。</summary>
    public void ApplyLanguage(bool isChinese)
    {
        if (_isChinese == isChinese)
        {
            return;
        }

        _isChinese = isChinese;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(Prompt));
    }

    private string Pick(string chinese, string? english) =>
        !_isChinese && !string.IsNullOrEmpty(english) ? english : chinese;
}
