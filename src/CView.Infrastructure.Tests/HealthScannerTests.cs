using CVideo.Core.Media;
using CVideo.Infrastructure.Data;
using CVideo.Infrastructure.Scanning;
using SkiaSharp;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 体检扫描器:同字节复制进重复组、亮度微移进相似组、平缓渐变判模糊、
/// 假 PNG 判损坏、超阈值视频进超大组;新库指纹扫描时已带,体检不重复补算。
/// </summary>
public sealed class HealthScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cvideo-health-tests", Guid.NewGuid().ToString("N"));
    private readonly MetadataStore _store;

    public HealthScannerTests()
    {
        Directory.CreateDirectory(_root);
        _store = new MetadataStore(new GalleryDatabase(_root));
        _store.Initialize();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<HealthReport> ScanAsync()
    {
        await new LibraryScanner().ScanAsync(_root, _store);
        return await Task.Run(() => new HealthScanner(_store, _root).Run(new HealthOptions(BigVideoBytes: 100)));
    }

    private IReadOnlyList<string> IdsOf(HealthReport report, string kind) =>
        report.Groups.FirstOrDefault(g => g.Kind == kind)?.AssetIds ?? [];

    [Fact]
    public async Task DuplicateByteCopies_GroupTogether()
    {
        var bytes = NoisePng(64, 64, seed: 7);
        File.WriteAllBytes(Path.Combine(_root, "dupA.png"), bytes);
        File.WriteAllBytes(Path.Combine(_root, "dupB.png"), bytes);
        File.WriteAllBytes(Path.Combine(_root, "sharp.png"), NoisePng(120, 120, seed: 1));

        var report = await ScanAsync();
        var duplicates = IdsOf(report, "duplicate");
        Assert.Equal(2, duplicates.Count);
        Assert.Contains("dupA.png", duplicates);
        Assert.Contains("dupB.png", duplicates);
        Assert.Equal(0, report.FingerprintsAdded);
    }

    [Fact]
    public async Task BrightenedCopy_LandsInSimilarGroup()
    {
        File.WriteAllBytes(Path.Combine(_root, "sim1.png"), NoisePng(96, 96, seed: 3));
        File.WriteAllBytes(Path.Combine(_root, "sim2.png"), BrightenedPng(96, 96, seed: 3, delta: 2));
        File.WriteAllBytes(Path.Combine(_root, "sharp.png"), NoisePng(120, 120, seed: 1));

        var report = await ScanAsync();
        var similar = IdsOf(report, "similar");
        Assert.Contains("sim1.png", similar);
        Assert.Contains("sim2.png", similar);
    }

    [Fact]
    public async Task FlatGradient_IsBlurry_RealNoiseIsNot()
    {
        File.WriteAllBytes(Path.Combine(_root, "smooth.png"), GradientPng(120, 120));
        File.WriteAllBytes(Path.Combine(_root, "sharp.png"), NoisePng(120, 120, seed: 1));

        var report = await ScanAsync();
        var blurry = IdsOf(report, "blur");
        Assert.Equal(["smooth.png"], blurry);
    }

    [Fact]
    public async Task BrokenImage_AndOversizedVideo_AreFlagged()
    {
        File.WriteAllBytes(Path.Combine(_root, "broken.png"), "not a png at all"u8);
        File.WriteAllBytes(Path.Combine(_root, "big.mp4"), new byte[200]);

        var report = await ScanAsync();
        Assert.Equal(["broken.png"], IdsOf(report, "corrupt"));
        Assert.Equal(["big.mp4"], IdsOf(report, "bigvideo"));
    }

    // —— 夹具:种子噪声(高频,清晰)、线性渐变(低方差,模糊)、亮度微移(dHash 距离 0) ——

    private static byte[] NoisePng(int width, int height, int seed)
    {
        using var bitmap = new SKBitmap(width, height);
        var random = new Random(seed);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var v = (byte)random.Next(256);
                bitmap.SetPixel(x, y, new SKColor(v, v, v));
            }
        }

        return Encode(bitmap);
    }

    private static byte[] GradientPng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var v = (byte)(255 * x / Math.Max(1, width - 1));
                bitmap.SetPixel(x, y, new SKColor(v, v, v));
            }
        }

        return Encode(bitmap);
    }

    private static byte[] BrightenedPng(int width, int height, int seed, int delta)
    {
        using var bitmap = new SKBitmap(width, height);
        var random = new Random(seed);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var v = Math.Min(255, random.Next(256) + delta);
                bitmap.SetPixel(x, y, new SKColor((byte)v, (byte)v, (byte)v));
            }
        }

        return Encode(bitmap);
    }

    private static byte[] Encode(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
