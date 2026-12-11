using System.Security.Cryptography;
using System.Text;
using CVideo.Infrastructure.Cinema;
using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Imaging;
using CVideo.Infrastructure.Playback;
using CVideo.Infrastructure.Resources;
using CVideo.Infrastructure.Scanning;
using CVideo.Infrastructure.TV;

namespace CVideo.Infrastructure.Library;

/// <summary>一次打开的图库会话:照片根目录 + 旁挂数据(元数据/缩略图/扫描/电视/影院)。</summary>
public interface ILibrarySession
{
    /// <summary>照片所在根目录,资产 ID 相对它解析。</summary>
    string PhotoRoot { get; }

    MetadataStore Store { get; }

    ThumbnailService Thumbnails { get; }

    LibraryScanner Scanner { get; }

    TVDatabase TV { get; }

    CinemaDatabase Cinema { get; }

    PlaybackProgressStore Playback { get; }

    /// <summary>播放历史库(看过什么、最近什么时候看)。</summary>
    PlaybackHistoryStore History { get; }

    /// <summary>下载队列(离线下载任务,串行真实下载)。</summary>
    Downloads.DownloadService Downloads { get; }

    /// <summary>网络资源库(站点源与稍后看)。</summary>
    ResourceDatabase Resources { get; }

    /// <summary>网络影院库(CMS 影视源聚合条目与关注)。</summary>
    NetworkCinema.NetworkCinemaDatabase NetworkCinema { get; }

    /// <summary>音乐库(曲目/电台源;音乐产品主库)。</summary>
    Music.MusicDatabase Music { get; }

    /// <summary>OCR 文本库(派生缓存,可随时重建)。</summary>
    Intelligence.OcrTextStore OcrTexts { get; }

    /// <summary>人脸库(派生缓存,可随时重建)。</summary>
    Intelligence.FaceStore Faces { get; }

    /// <summary>码库:二维码/条码识别结果(派生缓存,可随时重建)。</summary>
    Intelligence.BarcodeStore Barcodes { get; }
}

public sealed class LibrarySession : ILibrarySession
{
    public LibrarySession(string photoRoot, string dataRoot)
    {
        PhotoRoot = photoRoot;
        var gallery = new GalleryDatabase(dataRoot);
        Store = new MetadataStore(gallery);
        Thumbnails = new ThumbnailService(photoRoot, gallery);
        Scanner = new LibraryScanner();
        TV = new TVDatabase(gallery.TelevisionPath);
        Cinema = new CinemaDatabase(gallery.CinemaPath);
        Playback = new PlaybackProgressStore(gallery.PlaybackPath);
        History = new PlaybackHistoryStore(gallery.PlaybackHistoryPath);
        Downloads = new Downloads.DownloadService(gallery.DownloadsPath, gallery.DownloadDir);
        Resources = new ResourceDatabase(gallery.ResourcesPath);
        NetworkCinema = new NetworkCinema.NetworkCinemaDatabase(gallery.NetworkCinemaPath);
        Music = new Music.MusicDatabase(gallery.MusicPath);
        OcrTexts = new Intelligence.OcrTextStore(gallery.DerivedCachePath);
        Faces = new Intelligence.FaceStore(gallery.DerivedCachePath);
        Barcodes = new Intelligence.BarcodeStore(gallery.DerivedCachePath);
        Store.Initialize();
    }

    public string PhotoRoot { get; }

    public MetadataStore Store { get; }

    public ThumbnailService Thumbnails { get; }

    public LibraryScanner Scanner { get; }

    public TVDatabase TV { get; }

    public CinemaDatabase Cinema { get; }

    public PlaybackProgressStore Playback { get; }

    public PlaybackHistoryStore History { get; }

    public Downloads.DownloadService Downloads { get; }

    public ResourceDatabase Resources { get; }

    public NetworkCinema.NetworkCinemaDatabase NetworkCinema { get; }

    public Music.MusicDatabase Music { get; }

    public Intelligence.OcrTextStore OcrTexts { get; }

    public Intelligence.FaceStore Faces { get; }

    public Intelligence.BarcodeStore Barcodes { get; }
}

/// <summary>
/// 会话工厂:同一照片目录在应用数据区得到稳定的旁挂数据目录。
/// 传旧共享根(legacyRoot)时做按库键惰性迁移:产品根缺这个库而旧根有 → 整目录复制
/// (缩略图缓存除外,可重建),三产品各自拿全量旁挂数据,互不混写。
/// </summary>
public interface ILibrarySessionFactory
{
    ILibrarySession Create(string photoRoot);
}

public sealed class LibrarySessionFactory(string baseDataRoot, string? legacyRoot = null) : ILibrarySessionFactory
{
    public ILibrarySession Create(string photoRoot) =>
        new LibrarySession(photoRoot, PrepareLibraryDataRoot(photoRoot, baseDataRoot, legacyRoot));

    /// <summary>
    /// 解析库键旁挂数据目录并完成惰性迁移(静态以便单独验证,不建数据库会话):
    /// 产品根缺这个库而旧共享根有 → 整目录复制(缩略图缓存除外,可重建)。
    /// </summary>
    public static string PrepareLibraryDataRoot(string photoRoot, string baseDataRoot, string? legacyRoot)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(photoRoot))))[..12];
        var dataRoot = Path.Combine(baseDataRoot, "Libraries", key);
        if (legacyRoot is null)
        {
            return dataRoot;
        }

        var legacyKey = Path.Combine(legacyRoot, "Libraries", key);
        if (!Directory.Exists(legacyKey) || Directory.Exists(dataRoot))
        {
            return dataRoot;
        }

        try
        {
            CVideo.Core.Data.AppData.CopyTree(legacyKey, dataRoot, "Thumbnails");
        }
        catch (IOException)
        {
            // 迁移失败不阻塞建库;产品根已有部分文件时下次创建会跳过(判据是目录存在)。
        }
        catch (UnauthorizedAccessException)
        {
        }

        return dataRoot;
    }
}
