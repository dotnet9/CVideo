namespace CVideo.Core.Data;

/// <summary>
/// 产品用户数据根(%LocalAppData%/&lt;Brand&gt;):三产品各一份,互不混写(卡带 CMusic/包场 CVideo/相纸 CVideoer)。
/// 旧版全产品共用 %LocalAppData%\CVideo;首启把自家文件迁走:
/// 产品专属文件(settings.&lt;id&gt;/product.&lt;id&gt;/审计/海报)移动,通用旧 settings.json 复制(旧根留给别家),
/// Libraries 按库键由 LibrarySessionFactory 惰性复制(缩略图缓存除外,可重建)。
/// 迁移全部幂等 best-effort:失败不阻塞启动,下次再试。
/// </summary>
public static class AppData
{
    /// <summary>旧版共享数据根目录名(迁移源;新写入一律走产品根)。</summary>
    public const string LegacyFolder = "CVideo";

    /// <summary>产品数据目录名(对齐工程名:cmusic → CMusic/cvideo → CVideo,首两位大写,与应用工程 CMusic.App 一致)。</summary>
    public static string FolderNameOf(string productId)
    {
        if (string.IsNullOrWhiteSpace(productId))
        {
            return LegacyFolder;
        }

        // 产品 id 均为 c 前缀(cmusic/cvideo/cvideoer):首两位大写得到 CMusic 等,与三产品 exe 工程名一致。
        return productId.Length >= 2
            ? string.Concat(char.ToUpperInvariant(productId[0]), char.ToUpperInvariant(productId[1]), productId[2..])
            : productId.ToUpperInvariant();
    }

    /// <summary>产品数据根(%LocalAppData%/&lt;Brand&gt;)。</summary>
    public static string Root(string productId, string? baseDir = null) =>
        Path.Combine(baseDir ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            FolderNameOf(productId));

    /// <summary>旧版共享数据根(迁移源)。</summary>
    public static string LegacyRoot(string? baseDir = null) =>
        Path.Combine(baseDir ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            LegacyFolder);

    /// <summary>确保产品根存在并完成旧根一次性迁移;返回产品根路径。</summary>
    public static string EnsureProductRoot(string productId, string? baseDir = null)
    {
        var root = Root(productId, baseDir);
        Directory.CreateDirectory(root);
        var legacy = LegacyRoot(baseDir);
        if (!string.Equals(Path.GetFullPath(root), Path.GetFullPath(legacy), StringComparison.OrdinalIgnoreCase))
        {
            MigrateProductFiles(productId, root, legacy);
        }

        return root;
    }

    /// <summary>旧根 → 产品根的一次性迁移(幂等,失败吞掉留待下次)。</summary>
    public static void MigrateProductFiles(string productId, string root, string legacy)
    {
        if (!Directory.Exists(legacy))
        {
            return;
        }

        MoveIfMissing(Path.Combine(legacy, $"settings.{productId}.json"), Path.Combine(root, $"settings.{productId}.json"));
        MoveIfMissing(Path.Combine(legacy, $"product.{productId}.json"), Path.Combine(root, $"product.{productId}.json"));
        MoveIfMissing(Path.Combine(legacy, "mcp-audit.jsonl"), Path.Combine(root, "mcp-audit.jsonl"));
        // 通用旧设置是各产品共用的回落文件:复制而非移动,旧根原样留给别家迁移。
        CopyIfMissing(Path.Combine(legacy, "settings.json"), Path.Combine(root, "settings.json"));
        if (string.Equals(productId, "cvideo", StringComparison.OrdinalIgnoreCase))
        {
            // 影院手动海报只有包场用:整目录搬走。
            MoveDirIfMissing(Path.Combine(legacy, "posters"), Path.Combine(root, "posters"));
        }
    }

    /// <summary>整目录复制(跳过指定缓存目录名);目标已存在返回 false 不动。</summary>
    public static bool CopyTree(string sourceDir, string targetDir, params string[] skipDirNames)
    {
        if (!Directory.Exists(sourceDir) || Directory.Exists(targetDir))
        {
            return false;
        }

        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            try
            {
                File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: false);
            }
            catch (IOException)
            {
                // 单文件失败不拖垮整体(目标被占等);缺文件下次迁移再补。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        var skip = skipDirNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            if (skip.Contains(Path.GetFileName(dir)))
            {
                continue;
            }

            CopyTree(dir, Path.Combine(targetDir, Path.GetFileName(dir)));
        }

        return true;
    }

    private static void MoveIfMissing(string source, string target)
    {
        if (!File.Exists(source) || File.Exists(target))
        {
            return;
        }

        try
        {
            File.Move(source, target);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void CopyIfMissing(string source, string target)
    {
        if (!File.Exists(source) || File.Exists(target))
        {
            return;
        }

        try
        {
            File.Copy(source, target, overwrite: false);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void MoveDirIfMissing(string source, string target)
    {
        if (!Directory.Exists(source) || Directory.Exists(target))
        {
            return;
        }

        try
        {
            Directory.Move(source, target);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
