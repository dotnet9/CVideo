using System.Security.Cryptography;
using System.Text;

using CVideo.Infrastructure.Library;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 工厂按库键惰性迁移(经 PrepareLibraryDataRoot 验证,不建数据库会话):
/// 旧共享根里有这个库而产品根没有 → 整目录复制(缩略图缓存除外);
/// 产品根已有该库时绝不动旧根。
/// </summary>
public sealed class LibrarySessionFactoryLegacyTests : IDisposable
{
    private readonly string _baseDir;
    private readonly string _photoRoot;

    public LibrarySessionFactoryLegacyTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "cvideo-factory-tests", Guid.NewGuid().ToString("N"));
        _photoRoot = Path.Combine(_baseDir, "photos");
        Directory.CreateDirectory(_photoRoot);
    }

    private static string KeyOf(string photoRoot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(photoRoot))))[..12];

    [Fact]
    public void Prepare_CopiesLegacyLibraryKeyDir_SkippingThumbnailCache()
    {
        var legacyRoot = Path.Combine(_baseDir, "legacy");
        var legacyKey = Path.Combine(legacyRoot, "Libraries", KeyOf(_photoRoot));
        Directory.CreateDirectory(legacyKey);
        File.WriteAllText(Path.Combine(legacyKey, "Metadata.db"), "db");
        var thumbs = Path.Combine(legacyKey, "Thumbnails");
        Directory.CreateDirectory(thumbs);
        File.WriteAllText(Path.Combine(thumbs, "x.jpg"), "jpg");

        var productRoot = Path.Combine(_baseDir, "cvideo");
        var newKey = LibrarySessionFactory.PrepareLibraryDataRoot(_photoRoot, productRoot, legacyRoot);

        Assert.Equal(Path.Combine(productRoot, "Libraries", KeyOf(_photoRoot)), newKey);
        Assert.True(File.Exists(Path.Combine(newKey, "Metadata.db")));
        // 缩略图是可重建缓存:不复制,省首次迁移耗时与磁盘。
        Assert.False(Directory.Exists(Path.Combine(newKey, "Thumbnails")));
        // 旧根原样保留(其他产品各自迁移)。
        Assert.True(File.Exists(Path.Combine(legacyKey, "Metadata.db")));
    }

    [Fact]
    public void Prepare_KeepsExistingProductLibrary_Untouched()
    {
        var productRoot = Path.Combine(_baseDir, "cmusic");
        var legacyRoot = Path.Combine(_baseDir, "legacy");
        var key = KeyOf(_photoRoot);
        Directory.CreateDirectory(Path.Combine(productRoot, "Libraries", key));
        File.WriteAllText(Path.Combine(productRoot, "Libraries", key, "Music.db"), "new");
        var legacyKey = Path.Combine(legacyRoot, "Libraries", key);
        Directory.CreateDirectory(legacyKey);
        File.WriteAllText(Path.Combine(legacyKey, "Music.db"), "old");

        var newKey = LibrarySessionFactory.PrepareLibraryDataRoot(_photoRoot, productRoot, legacyRoot);

        Assert.Equal("new", File.ReadAllText(Path.Combine(newKey, "Music.db")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(legacyKey, "Music.db")));
    }

    [Fact]
    public void Prepare_WithoutLegacyRoot_ResolvesProductKeyDirOnly()
    {
        var productRoot = Path.Combine(_baseDir, "cmusic");

        var newKey = LibrarySessionFactory.PrepareLibraryDataRoot(_photoRoot, productRoot, null);

        Assert.Equal(Path.Combine(productRoot, "Libraries", KeyOf(_photoRoot)), newKey);
        Assert.False(Directory.Exists(newKey));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_baseDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
