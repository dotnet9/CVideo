using CVideo.Infrastructure.Data;

namespace CVideo.Infrastructure.Music;

/// <summary>扫描报告(与图库/影院扫描同款语义)。</summary>
public sealed record MusicScanReport(int Upserted, int Pruned, int Skipped);

/// <summary>
/// 音乐库扫描:递归枚举音频扩展名,TagLibSharp 读标签/时长;
/// 标签缺失回退文件名(歌名)与「未知艺术家/专辑」。相对路径入库,与图库同约定。
/// </summary>
public static class MusicLibraryScanner
{
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".wma", ".ape", ".aiff",
    };

    /// <summary>扫描音乐根目录并入库;返回报告。progress 为已处理文件数回调(可空)。
    /// coverCacheDir 给定时把内嵌封面导出到旁挂缓存(路径哈希命名,改元数据不失效)。</summary>
    public static MusicScanReport Scan(
        string musicRoot,
        MusicDatabase database,
        Action<int>? progress = null,
        string? coverCacheDir = null)
    {
        Directory.CreateDirectory(musicRoot);
        if (coverCacheDir is not null)
        {
            Directory.CreateDirectory(coverCacheDir);
        }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var upserted = 0;
        var skipped = 0;
        var batch = new List<MusicTrack>(64);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var processed = 0;

        foreach (var file in EnumerateAudioFiles(musicRoot))
        {
            var relative = Path.GetRelativePath(musicRoot, file);
            seen.Add(relative);
            MusicTrack? track;
            try
            {
                track = ReadTrack(file, relative, now, coverCacheDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or TagLib.UnsupportedFormatException or TagLib.CorruptFileException)
            {
                skipped++;
                continue;
            }

            if (track is null)
            {
                skipped++;
                continue;
            }

            batch.Add(track);
            processed++;
            if (batch.Count >= 64)
            {
                upserted += database.UpsertTracks(batch);
                batch.Clear();
                progress?.Invoke(processed);
            }
        }

        upserted += database.UpsertTracks(batch);
        var pruned = database.PruneTracks(seen);
        return new MusicScanReport(upserted, pruned, skipped);
    }

    private static IEnumerable<string> EnumerateAudioFiles(string root)
    {
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (Directory.Exists(entry))
                {
                    queue.Enqueue(entry);
                }
                else if (AudioExtensions.Contains(Path.GetExtension(entry)))
                {
                    yield return entry;
                }
            }
        }
    }

    /// <summary>TagLib 读标签;标签缺失回退文件名。返回 null = 文件读不了。</summary>
    private static MusicTrack? ReadTrack(string fullPath, string relative, long addedAt,
        string? coverCacheDir)
    {
        using var file = TagLib.File.Create(fullPath);
        var tag = file.Tag;
        var fileName = Path.GetFileNameWithoutExtension(relative);
        var title = string.IsNullOrWhiteSpace(tag.Title) ? fileName : tag.Title.Trim();
        var artist = FirstNonEmpty(tag.FirstPerformer, tag.FirstAlbumArtist, "未知艺术家");
        var albumArtist = FirstNonEmpty(tag.FirstAlbumArtist, tag.FirstPerformer, artist);
        var album = string.IsNullOrWhiteSpace(tag.Album) ? "未知专辑" : tag.Album.Trim();
        var genre = tag.FirstGenre?.Trim() ?? string.Empty;
        var info = new FileInfo(fullPath);
        return new MusicTrack(
            relative,
            title,
            artist,
            album,
            albumArtist,
            genre,
            tag.Year > 0 ? (int)tag.Year : null,
            tag.Track > 0 ? (int)tag.Track : null,
            (long)file.Properties.Duration.TotalMilliseconds,
            info.Length,
            addedAt,
            CoverPath: ExtractCover(tag, fullPath, coverCacheDir));
    }

    /// <summary>内嵌封面首图导出到缓存(路径哈希命名);缓存已存在或无图返回空串。失败静默。</summary>
    private static string ExtractCover(TagLib.Tag tag, string fullPath, string? coverCacheDir)
    {
        if (coverCacheDir is null || tag.Pictures is not { Length: > 0 } pictures)
        {
            return string.Empty;
        }

        try
        {
            var picture = pictures.FirstOrDefault(p => p.Data is { Count: > 0 });
            if (picture is null)
            {
                return string.Empty;
            }

            var extension = picture.MimeType?.Contains("png", StringComparison.OrdinalIgnoreCase) == true
                ? ".png"
                : ".jpg";
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(fullPath)))[..16];
            var cachePath = Path.Combine(coverCacheDir, key + extension);
            if (!File.Exists(cachePath))
            {
                File.WriteAllBytes(cachePath, picture.Data.Data);
            }

            return cachePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 封面是增强:缓存写不进去就空着,不影响曲库。
            return string.Empty;
        }
    }

    private static string FirstNonEmpty(string? first, string? second, string fallback) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim()
        : !string.IsNullOrWhiteSpace(second) ? second.Trim()
        : fallback;
}
