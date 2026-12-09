using System.Text.Json;
using CView.Shell.Product;

using Xunit;

namespace CVideo.App.Tests;

/// <summary>
/// 包场(CVideo)产品契约:brand/cvideo/product.json 是名字/端口/配色的唯一权威源;
/// Android/iOS 桌面名必须与它一致(sync-product-manifests 盖章正确性的守护)。
/// </summary>
public sealed class ProductContractTests
{
    [Fact]
    public void ProductJson_HoldsCanonicalContract()
    {
        var root = FindRepoRoot();
        var json = File.ReadAllText(Path.Combine(root, "brand", "cvideo", "product.json"));

        var product = ShellProductFileLoader.FromJson(json);

        Assert.Equal("cvideo", product.Id);
        Assert.Equal("CVideo", product.Brand);
        Assert.Equal("包场", product.ChineseName);
        Assert.Equal(17910, product.DefaultMcpPort);
        Assert.Equal("cinema", product.DefaultModule);
        Assert.Matches("^#[0-9A-Fa-f]{6}$", product.AccentHex);
        Assert.Contains("cinema", product.AlwaysModules);
    }

    [Fact]
    public void MobilePlatformSurface_IsRemovedWithAwauiMigration()
    {
        // AwAUI 迁移移除了移动端支持面(net11.0-android/-ios TFM 与 Platforms 目录),桌面为唯一目标。
        var root = FindRepoRoot();
        var appDir = Path.Combine(root, "src", "CVideo.App");
        var csproj = File.ReadAllText(Path.Combine(appDir, "CVideo.App.csproj"));

        Assert.DoesNotContain("CVIEW_MOBILE", csproj);
        Assert.DoesNotContain("net11.0-android", csproj);
        Assert.DoesNotContain("net11.0-ios", csproj);
        Assert.False(Directory.Exists(Path.Combine(appDir, "Platforms")), "Platforms 目录应已随迁移删除");
    }

    internal static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CView.slnx")))
        {
            dir = dir.Parent!;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
