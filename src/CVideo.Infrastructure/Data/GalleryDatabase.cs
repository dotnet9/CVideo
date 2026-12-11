using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Data;

/// <summary>
/// 图库级数据库:一个图库 = 一个文件夹,主库与派生缓存分库,
/// 补充数据全部落在图库内、不碰任何外部系统。
/// </summary>
public sealed class GalleryDatabase
{
    public GalleryDatabase(string rootPath)
    {
        RootPath = rootPath;
        Directory.CreateDirectory(rootPath);
    }

    /// <summary>图库根目录。</summary>
    public string RootPath { get; }

    /// <summary>主元数据库:资产、相簿、关键词、评分与查询命中。</summary>
    public string MetadataPath => Path.Combine(RootPath, "Metadata.db");

    /// <summary>派生缓存库:缩略图记录、识别结果,可随时删除重建。</summary>
    public string DerivedCachePath => Path.Combine(RootPath, "DerivedCache.db");

    /// <summary>电视直播库:播放列表、频道与节目单;换图库自动换库。</summary>
    public string TelevisionPath => Path.Combine(RootPath, "Television.db");

    /// <summary>影院库:本地影片与 TMDB 刮削缓存;换图库自动换库。</summary>
    public string CinemaPath => Path.Combine(RootPath, "Cinema.db");

    /// <summary>音乐库(曲目/电台源)。</summary>
    public string MusicPath => Path.Combine(RootPath, "Music.db");

    /// <summary>播放进度库:续看位置;换图库自动换库。</summary>
    public string PlaybackPath => Path.Combine(RootPath, "Playback.db");

    /// <summary>播放历史库:看过什么、何时看的;换图库自动换库。</summary>
    public string PlaybackHistoryPath => Path.Combine(RootPath, "PlaybackHistory.db");

    /// <summary>下载队列库:离线下载任务与进度;换图库自动换库。</summary>
    public string DownloadsPath => Path.Combine(RootPath, "Downloads.db");

    /// <summary>下载落盘目录(库根旁挂 Downloads/,可整目录删掉腾空间)。</summary>
    public string DownloadDir => Path.Combine(RootPath, "Downloads");

    /// <summary>网络存储库:WebDAV 等网盘账号;换图库自动换库。</summary>

    /// <summary>网盘下载缓存目录(播放前落盘),可随时清空。</summary>

    /// <summary>网络资源库:CMS 站点源与稍后看;换图库自动换库。</summary>
    public string ResourcesPath => Path.Combine(RootPath, "Resources.db");

    /// <summary>网络影院库:CMS 影视源聚合条目、选源线路与关注;换图库自动换库。</summary>
    public string NetworkCinemaPath => Path.Combine(RootPath, "NetworkCinema.db");

    /// <summary>台标缓存目录(电视库同级 Logos/)。</summary>
    public string LogoDir => Path.Combine(RootPath, "Logos");

    /// <summary>打开主库连接并启用 WAL;生命周期归调用方。</summary>
    public SqliteConnection OpenMetadata()
    {
        var connection = new SqliteConnection($"Data Source={MetadataPath}");
        connection.Open();
        Execute(connection, "PRAGMA journal_mode=WAL;");
        return connection;
    }

    private static void Execute(SqliteConnection connection, string text)
    {
        using var command = connection.CreateCommand();
        command.CommandText = text;
        command.ExecuteNonQuery();
    }
}
