using CVideo.Core.Media;
using CVideo.Infrastructure.Data;
using SkiaSharp;

namespace CVideo.Infrastructure.Scanning;

/// <summary>扫描结果对账单。</summary>
public sealed record ScanReport(int Upserted, int Removed, int Total);

/// <summary>
/// 文件夹图库扫描:递归枚举媒体文件 → 读尺寸与拍摄时间 → 与元数据对账(新增/刷新/软删除)。
/// 尺寸只解码文件头(SKCodec),不整图解压;拍摄时间取 JPEG EXIF DateTimeOriginal,文件时间兜底。
/// </summary>
public sealed class LibraryScanner
{
    /// <summary>单批对账规模:批内一个事务,兼顾速度与中断粒度。</summary>
    private const int BatchSize = 512;

    public async Task<ScanReport> ScanAsync(
        string rootFolder,
        MetadataStore store,
        IProgress<ScanReport>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return await Task.Run(() => Scan(rootFolder, store, progress, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private static ScanReport Scan(
        string rootFolder,
        MetadataStore store,
        IProgress<ScanReport>? progress,
        CancellationToken cancellationToken)
    {
        var upserted = 0;
        var batch = new List<AssetRecord>(BatchSize);
        var knownIds = store.AllIds().ToHashSet();

        foreach (var file in EnumerateMediaFiles(rootFolder))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var record = ReadAssetRecord(rootFolder, file);
            if (record is null)
            {
                continue;
            }

            // 新入库文件才算指纹(导入查重用),存量老文件不在扫描里补算。
            if (!knownIds.Contains(record.Id))
            {
                record = record with { Sha256 = ComputeSha256(file) };
            }

            batch.Add(record);
            if (batch.Count >= BatchSize)
            {
                store.UpsertAssets(batch);
                upserted += batch.Count;
                batch.Clear();
                progress?.Report(new ScanReport(upserted, 0, upserted));
            }
        }

        store.UpsertAssets(batch);
        upserted += batch.Count;

        // 对账:库里还有、盘上已无 → 软删除进回收站。
        var removed = ReconcileMissing(rootFolder, store);

        return new ScanReport(upserted, removed, upserted);
    }

    /// <summary>SHA-256 指纹(小写十六进制);读不动的文件留空,不挡入库。</summary>
    public static string? ComputeSha256(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))
                .ToLowerInvariant();
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateMediaFiles(string rootFolder)
    {
        return Directory.EnumerateFiles(rootFolder, "*", SearchOption.AllDirectories)
            .Where(file => AssetKindExtensions.FromExtension(Path.GetExtension(file)) is not null);
    }

    private static AssetRecord? ReadAssetRecord(string rootFolder, string filePath)
    {
        var kind = AssetKindExtensions.FromExtension(Path.GetExtension(filePath));
        if (kind is null)
        {
            return null;
        }

        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            return null;
        }

        var (width, height) = kind == AssetKind.Image ? ReadImageSize(filePath) : (0, 0);
        var relativeId = Path.GetRelativePath(rootFolder, filePath).Replace('\\', '/');
        var captured = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeSeconds();

        // EXIF 摘要(时间/相机/镜头/曝光)只在图片上读;重扫顺带回填旧库行。
        CVideo.Core.Media.ExifSummary? summary = null;
        if (kind == AssetKind.Image)
        {
            summary = CVideo.Core.Media.ExifReader.ReadSummary(filePath);
            if (summary?.CapturedAt is { } time)
            {
                captured = time.ToUnixTimeSeconds();
            }
        }

        return new AssetRecord(
            relativeId,
            info.Name,
            captured,
            captured,
            width,
            height,
            info.Length,
            kind.Value,
            IsDeleted: false,
            Camera: summary?.Camera,
            Lens: summary?.Lens,
            Aperture: summary?.Aperture,
            ExposureSeconds: summary?.ExposureSeconds,
            Iso: summary?.Iso ?? 0,
            FocalLengthMm: summary?.FocalLengthMm,
            GeoLat: summary?.GeoLat,
            GeoLon: summary?.GeoLon);
    }

    private static (int Width, int Height) ReadImageSize(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            using var codec = SKCodec.Create(stream);
            return codec is null ? (0, 0) : (codec.Info.Width, codec.Info.Height);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return (0, 0);
        }
    }

    private static int ReconcileMissing(string rootFolder, MetadataStore store)
    {
        var missing = store.AllIds()
            .Where(id => !File.Exists(Path.Combine(rootFolder, id)))
            .ToList();
        store.MarkDeleted(missing);
        return missing.Count;
    }
}
