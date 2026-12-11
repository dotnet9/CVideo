using System.Security.Cryptography;
using CVideo.Core.Layout;
using CVideo.Core.Media;
using CVideo.Infrastructure.Data;
using Microsoft.Data.Sqlite;

namespace CVideo.Infrastructure.Imaging;

/// <summary>
/// 缩略图服务:按档位渲染并落盘缓存,命中与失效由派生缓存库记账。
/// 缓存键 = (资产 ID, 档位),源文件修改时间变化即整体重渲染。
/// </summary>
public sealed class ThumbnailService
{
    private readonly string _photoRoot;
    private readonly string _cacheFolder;
    private readonly string _cacheDbPath;

    /// <param name="photoRoot">照片所在文件夹;资产 ID 相对它解析。</param>
    /// <param name="gallery">旁挂数据目录:缩略图文件与记账库都放这里,不污染照片目录。</param>
    public ThumbnailService(string photoRoot, GalleryDatabase gallery)
    {
        _photoRoot = photoRoot;
        _cacheFolder = Path.Combine(gallery.RootPath, "Thumbnails");
        _cacheDbPath = gallery.DerivedCachePath;
    }

    /// <summary>取缩略图文件路径;缓存失效或缺失时当场渲染。源文件不存在则抛异常。</summary>
    public string GetOrRender(AssetRecord asset, ThumbnailTier tier)
    {
        var sourcePath = Path.Combine(_photoRoot, asset.Id);
        var sourceMtime = new DateTimeOffset(File.GetLastWriteTimeUtc(sourcePath)).ToUnixTimeSeconds();

        if (TryGetCached(asset.Id, tier, sourceMtime, out var cachedPath))
        {
            return cachedPath;
        }

        var bytes = ThumbnailRenderer.Render(File.ReadAllBytes(sourcePath), (int)tier);
        var path = CachePath(asset.Id, tier);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        UpsertCacheRecord(asset.Id, tier, sourceMtime, path);
        return path;
    }

    /// <summary>删除某资产的全部缓存档位(资产移除时调用)。</summary>
    public void Evict(string assetId)
    {
        using var connection = OpenCache();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM thumbnails WHERE asset_id = $id";
        command.Parameters.AddWithValue("$id", assetId);
        var rows = command.ExecuteNonQuery();

        if (rows == 0)
        {
            return;
        }

        var prefix = $"{HashId(assetId)}-";
        foreach (var tierDir in Directory.EnumerateDirectories(_cacheFolder))
        {
            foreach (var file in Directory.EnumerateFiles(tierDir, $"{prefix}*.jpg"))
            {
                File.Delete(file);
            }
        }
    }

    private bool TryGetCached(string assetId, ThumbnailTier tier, long sourceMtime, out string path)
    {
        using var connection = OpenCache();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT file FROM thumbnails WHERE asset_id = $id AND tier = $tier AND source_mtime = $mtime";
        command.Parameters.AddWithValue("$id", assetId);
        command.Parameters.AddWithValue("$tier", (long)tier);
        command.Parameters.AddWithValue("$mtime", sourceMtime);
        var result = command.ExecuteScalar() as string;
        path = result ?? string.Empty;
        return result is not null && File.Exists(result);
    }

    private void UpsertCacheRecord(string assetId, ThumbnailTier tier, long sourceMtime, string path)
    {
        using var connection = OpenCache();
        EnsureSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO thumbnails (asset_id, tier, source_mtime, file)
            VALUES ($id, $tier, $mtime, $file)
            ON CONFLICT(asset_id, tier) DO UPDATE SET
                source_mtime = $mtime,
                file = $file
            """;
        command.Parameters.AddWithValue("$id", assetId);
        command.Parameters.AddWithValue("$tier", (long)tier);
        command.Parameters.AddWithValue("$mtime", sourceMtime);
        command.Parameters.AddWithValue("$file", path);
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenCache()
    {
        var connection = new SqliteConnection($"Data Source={_cacheDbPath}");
        connection.Open();
        return connection;
    }

    private static void EnsureSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE IF NOT EXISTS thumbnails (
                asset_id     TEXT NOT NULL,
                tier         INTEGER NOT NULL,
                source_mtime REAL NOT NULL,
                file         TEXT NOT NULL,
                PRIMARY KEY (asset_id, tier)
            );
            """;
        command.ExecuteNonQuery();
    }

    private string CachePath(string assetId, ThumbnailTier tier) =>
        Path.Combine(_cacheFolder, tier.ToString(), $"{HashId(assetId)}-{(int)tier}.jpg");

    /// <summary>相对路径含目录分隔符,不适合直接做文件名;哈希定长且免清洗。</summary>
    private static string HashId(string assetId)
    {
        var digest = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(assetId));
        return Convert.ToHexString(digest)[..16];
    }
}
