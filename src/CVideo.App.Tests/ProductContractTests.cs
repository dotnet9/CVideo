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
    public void PlatformManifests_AgreeWithChineseName()
    {
        var root = FindRepoRoot();
        var chineseName = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "brand", "cvideo", "product.json")))
            .RootElement.GetProperty("chineseName").GetString();

        var activity = File.ReadAllText(Path.Combine(root, "src", "CVideo.App", "Platforms", "Android", "MainActivity.cs"));
        var manifest = File.ReadAllText(Path.Combine(root, "src", "CVideo.App", "Platforms", "Android", "AndroidManifest.xml"));
        var plist = File.ReadAllText(Path.Combine(root, "src", "CVideo.App", "Platforms", "iOS", "Info.plist"));

        Assert.Contains($"Label = \"{chineseName}\"", activity);
        Assert.Contains($"android:label=\"{chineseName}\"", manifest);
        Assert.Contains($"<string>{chineseName}</string>", plist);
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
