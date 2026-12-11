using CVideo.Core.Data;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// 产品数据根拆分迁移:产品专属文件移动、通用旧 settings.json 复制、海报目录只跟包场走;
/// 幂等(二次运行无感)。
/// </summary>
public sealed class AppDataTests : IDisposable
{
    private readonly string _baseDir;

    public AppDataTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "cvideo-appdata-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseDir);
    }

    [Theory]
    [InlineData("cvideo", "CVideo")]
    [InlineData("cphoto", "CPhoto")]
    public void FolderNameOf_PascalCasesProductId(string productId, string expected)
    {
        Assert.Equal(expected, AppData.FolderNameOf(productId));
    }

    [Fact]
    public void FolderNameOf_EmptyProductId_UsesLegacyRootName()
    {
        Assert.Equal(AppData.LegacyFolder, AppData.FolderNameOf(string.Empty));
    }

    [Fact]
    public void EnsureProductRoot_MovesProductOwnedFiles_AndCopiesSharedSettings()
    {
        var legacy = AppData.LegacyRoot(_baseDir);
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "settings.cphoto.json"), "{}");
        File.WriteAllText(Path.Combine(legacy, "product.cphoto.json"), "{}");
        File.WriteAllText(Path.Combine(legacy, "mcp-audit.jsonl"), "{}");
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");
        var poster = Path.Combine(legacy, "posters", "a.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(poster)!);
        File.WriteAllText(poster, "jpg");

        var root = AppData.EnsureProductRoot("cphoto", _baseDir);

        // 产品专属:移动(旧根不留)。
        Assert.True(File.Exists(Path.Combine(root, "settings.cphoto.json")));
        Assert.False(File.Exists(Path.Combine(legacy, "settings.cphoto.json")));
        Assert.True(File.Exists(Path.Combine(root, "product.cphoto.json")));
        Assert.True(File.Exists(Path.Combine(root, "mcp-audit.jsonl")));
        // 通用回落:复制(旧根原样留给别家)。
        Assert.True(File.Exists(Path.Combine(root, "settings.json")));
        Assert.True(File.Exists(Path.Combine(legacy, "settings.json")));
        // 海报只跟包场:卡带不搬。
        Assert.False(Directory.Exists(Path.Combine(root, "posters")));
        Assert.True(File.Exists(poster));
    }

    [Fact]
    public void EnsureProductRoot_CvideoTakesPostersDirectory()
    {
        var legacy = AppData.LegacyRoot(_baseDir);
        var legacyPosters = Path.Combine(legacy, "posters");
        Directory.CreateDirectory(legacyPosters);
        File.WriteAllText(Path.Combine(legacyPosters, "a.jpg"), "jpg");

        var root = AppData.EnsureProductRoot("cvideo", _baseDir);

        Assert.True(File.Exists(Path.Combine(root, "posters", "a.jpg")));
        Assert.False(Directory.Exists(legacyPosters));
    }

    [Fact]
    public void EnsureProductRoot_IsIdempotent_WhenLegacyMissing()
    {
        var first = AppData.EnsureProductRoot("cvideo", _baseDir);
        var second = AppData.EnsureProductRoot("cvideo", _baseDir);

        Assert.Equal(first, second);
        Assert.True(Directory.Exists(first));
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
