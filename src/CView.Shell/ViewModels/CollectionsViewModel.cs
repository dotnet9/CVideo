using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Lang = CVideo.Shell.Localization.Language;
using Tr = CVideo.Shell.Localization.Tr;

namespace CVideo.Shell.ViewModels;

/// <summary>收藏/追剧聚合页的一行:来自影院、网络资源、电视、网络影院四类真实库。</summary>
public sealed partial class CollectionItemViewModel(string kindLabel, string title, string subtitle, string moduleKey, string payload)
    : ObservableObject
{
    /// <summary>来源徽标字:影院 / 资源 / 电视 / 网络影院。</summary>
    public string KindLabel { get; } = kindLabel;

    public string Title { get; } = title;

    public string Subtitle { get; } = subtitle;

    /// <summary>点「打开」跳哪个模块(cinema/resources/tv/netcinema)。</summary>
    public string ModuleKey { get; } = moduleKey;

    /// <summary>来源侧的定位键(影院=文件路径/剧集组,资源=源|影片,电视=频道名,网络影院=归一化标题);
    /// 当前只做模块跳转,深链选中经事件总线广播给订阅的模块自行接。</summary>
    public string Payload { get; } = payload;
}

/// <summary>
/// 收藏/追剧聚合页 VM:只聚合各库里真实存在的标记(影院收藏、资源稍后看、电视收藏频道、
/// 网络影院关注、影院想看剧集),不造演示卡片。行点击跳对应模块(条目落位交给模块内搜索/列表)。
/// </summary>
public sealed partial class CollectionsViewModel : ObservableObject
{
    private readonly ShellViewModel _shell;
    private readonly bool _following;

    public CollectionsViewModel(ShellViewModel shell, bool following)
    {
        _shell = shell;
        _following = following;
    }

    public ObservableCollection<CollectionItemViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public string CountText => Tr.F(Lang.Collections.CountFormat, Rows.Count);

    /// <summary>进页重聚合;来源库直接读,无缓存层。</summary>
    [RelayCommand]
    public void Refresh()
    {
        Rows.Clear();
        var session = _shell.Session;
        if (session is null)
        {
            RefreshStats();
            return;
        }

        if (_following)
        {
            foreach (var follow in session.NetworkCinema.GetFollows())
            {
                Rows.Add(new CollectionItemViewModel(
                    Tr.R(Lang.Collections.KindNetCinema), follow.Title, string.Empty, "netcinema", follow.TitleNorm));
            }

            foreach (var movie in session.Cinema.GetAll().Where(m => m.IsSeries && m.Want))
            {
                Rows.Add(new CollectionItemViewModel(
                    Tr.R(Lang.Collections.KindCinema), movie.Title, movie.Year?.ToString() ?? string.Empty,
                    "cinema", movie.FilePath));
            }
        }
        else
        {
            foreach (var movie in session.Cinema.GetAll().Where(m => m.Favorite))
            {
                Rows.Add(new CollectionItemViewModel(
                    Tr.R(Lang.Collections.KindCinema), movie.Title, movie.Year?.ToString() ?? string.Empty,
                    "cinema", movie.FilePath));
            }

            foreach (var bookmark in session.Resources.GetBookmarks())
            {
                Rows.Add(new CollectionItemViewModel(
                    Tr.R(Lang.Collections.KindResource), bookmark.Name, bookmark.SourceName,
                    "resources", $"{bookmark.SourceId}|{bookmark.VodId}"));
            }

            foreach (var playlist in session.TV.GetPlaylists())
            {
                foreach (var channel in session.TV.GetFavorites(playlist.Id))
                {
                    Rows.Add(new CollectionItemViewModel(
                        Tr.R(Lang.Collections.KindTv), channel.Name, playlist.Name, "tv", channel.Name));
                }
            }
        }

        RefreshStats();
    }

    /// <summary>打开条目:跳来源模块;同时广播跨层打开事件(模块可订阅做条目落位,未订阅即普通导航)。</summary>
    [RelayCommand]
    private Task OpenAsync(CollectionItemViewModel row) => _shell.OpenCollectionItemAsync(row);

    /// <summary>空态「去发现内容」:收藏去影院,追剧去网络影院(原型 same-name 按钮的真实承接)。</summary>
    [RelayCommand]
    private Task DiscoverAsync() => _shell.NavigateToAsync(_following ? "netcinema" : "cinema");

    private void RefreshStats()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(Rows));
    }
}
