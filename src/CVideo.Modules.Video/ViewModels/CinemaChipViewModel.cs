using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CVideo.Modules.Video.ViewModels;

/// <summary>筛选芯片:影院分类/类型与电视分组共用,选中态由面板维护;Value 为筛选用的原始值。</summary>
public partial class CinemaChipViewModel : ObservableObject
{
    private readonly Action<CinemaChipViewModel> _onSelect;

    public CinemaChipViewModel(string name, bool selected, Action<CinemaChipViewModel> onSelect, string? value = null)
    {
        Name = name;
        Value = value ?? name;
        _onSelect = onSelect;
        IsSelected = selected;
    }

    public string Name { get; }

    /// <summary>筛选实际使用的值(显示名可带计数)。</summary>
    public string Value { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public void SetSelected(bool selected)
    {
        IsSelected = selected;
        OnPropertyChanged(nameof(IsSelected));
    }

    [RelayCommand]
    private void Select() => _onSelect(this);
}
