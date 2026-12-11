using System.Security.Cryptography;
using System.Text.Json;

namespace CVideo.Infrastructure.Backup;

/// <summary>清单一条:库内相对路径(正斜杠)+ SHA-256 + 体积。</summary>
public sealed record VaultEntry(string Id, string Sha256, long Size);

/// <summary>备份清单:上次备份完成时的全量快照(增量拷贝的依据)。</summary>
public sealed record VaultManifest(IReadOnlyList<VaultEntry> Entries, long CreatedAtMs);

/// <summary>校验报告:清单条数 / 丢失数 / 体积不符数。</summary>
public sealed record VaultVerifyReport(int Total, int Missing, int SizeMismatch);

/// <summary>
/// 保险库备份(上游同款口径):照片原件按 SHA-256 清单增量拷贝,不加密;
/// 旁挂数据(CloudCache/录制/台标/脸图/各 .db)不进保险库,只有原件和用户子目录。
/// 重跑自动跳过清单里已有同 SHA 的文件;校验只对存在性与体积(快,不重哈希)。
/// </summary>
public sealed class VaultBackup(string photoRoot)
{
    private static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "CloudCache", "Clips", "Logos", "Faces",
    };

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string ManifestPath(string backupRoot) =>
        Path.Combine(backupRoot, "Manifest.json");

    /// <summary>扫原件:相对路径 + SHA-256 + 体积,按路径排序(清单稳定可 diff)。</summary>
    public IReadOnlyList<VaultEntry> Scan()
    {
        var entries = new List<VaultEntry>();
        foreach (var file in Directory.EnumerateFiles(photoRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(photoRoot, file);
            if (IsExcluded(relative))
            {
                continue;
            }

            using (var stream = File.OpenRead(file))
            {
                var sha = Convert.ToHexString(SHA256.HashData(stream));
                entries.Add(new VaultEntry(Normalize(relative), sha, new FileInfo(file).Length));
            }
        }

        return entries.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>增量备份:清单里同路径同 SHA 的跳过,其余拷贝;完成后刷新清单。返回本次拷贝数。</summary>
    public int BackupTo(string backupRoot)
    {
        Directory.CreateDirectory(backupRoot);
        var known = Load(ManifestPath(backupRoot)).Entries
            .Select(entry => (entry.Id, entry.Sha256))
            .ToHashSet();
        var current = Scan();
        var copied = 0;
        foreach (var entry in current)
        {
            if (known.Contains((entry.Id, entry.Sha256)))
            {
                continue;
            }

            var target = Path.Combine(backupRoot, entry.Id.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(photoRoot, entry.Id.Replace('/', Path.DirectorySeparatorChar)),
                target, overwrite: true);
            copied++;
        }

        Save(ManifestPath(backupRoot), new VaultManifest(current, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        return copied;
    }

    /// <summary>校验备份目录:按清单查存在性与体积(不重哈希,秒级)。</summary>
    public VaultVerifyReport Verify(string backupRoot)
    {
        var manifest = Load(ManifestPath(backupRoot));
        var missing = 0;
        var mismatched = 0;
        foreach (var entry in manifest.Entries)
        {
            var file = Path.Combine(backupRoot, entry.Id.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file))
            {
                missing++;
            }
            else if (new FileInfo(file).Length != entry.Size)
            {
                mismatched++;
            }
        }

        return new VaultVerifyReport(manifest.Entries.Count, missing, mismatched);
    }

    private static bool IsExcluded(string relative)
    {
        var name = Path.GetFileName(relative);
        if (name.EndsWith(".db", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length > 1 && ExcludedDirs.Contains(parts[0]);
    }

    private static string Normalize(string relative) =>
        relative.Replace('\\', '/');

    public static VaultManifest Load(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath))
            {
                return new VaultManifest([], 0);
            }

            return JsonSerializer.Deserialize<VaultManifest>(File.ReadAllText(manifestPath))
                ?? new VaultManifest([], 0);
        }
        catch (JsonException)
        {
            return new VaultManifest([], 0);
        }
    }

    public static void Save(string manifestPath, VaultManifest manifest)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, Options));
    }
}
