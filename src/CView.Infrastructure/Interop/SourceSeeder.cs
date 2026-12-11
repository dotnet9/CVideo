using System.Text.Json;

namespace CVideo.Infrastructure.Interop;

/// <summary>
/// 内置源清单的播种:随包清单(应用输出目录 Resources/Sources)在首次运行时复制到
/// 产品数据目录(&lt;产品根&gt;/Sources),之后以数据目录为准 ——
/// 程序更新只换安装目录,播种过的文件不会被覆盖或丢失。
/// </summary>
public static class SourceSeeder
{
    /// <summary>产品数据根下的源清单目录。</summary>
    public static string SeedDirectoryOf(string dataRoot) => Path.Combine(dataRoot, "Sources");

    /// <summary>
    /// 确保数据目录里有内置清单(缺哪个补哪个,永不覆盖已有);返回实际可用的两个路径。
    /// 随包副本按优先级探测:应用输出目录 → 开发期仓库根目录。
    /// </summary>
    public static (string CinemaPath, string TvPath) EnsureSeedFiles(string dataRoot)
    {
        var seedDir = SeedDirectoryOf(dataRoot);
        Directory.CreateDirectory(seedDir);
        var cinemaPath = Path.Combine(seedDir, "web-cinema.json");
        var tvPath = Path.Combine(seedDir, "web-tv.json");
        CopyIfMissing("web-cinema.json", cinemaPath);
        CopyIfMissing("web-tv.json", tvPath);
        return (cinemaPath, tvPath);
    }

    /// <summary>解析播种文件;坏文件回退 null(由调用方决定是否继续)。</summary>
    public static ExternalSourcesFile? ParseSeed(string path)
    {
        try
        {
            return File.Exists(path) ? SourcesFileCodec.Parse(File.ReadAllText(path)) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void CopyIfMissing(string fileName, string destination)
    {
        if (File.Exists(destination))
        {
            return;
        }

        foreach (var candidate in BundledCandidates(fileName))
        {
            try
            {
                if (File.Exists(candidate))
                {
                    File.Copy(candidate, destination, overwrite: false);
                    return;
                }
            }
            catch (IOException)
            {
                // 复制失败(占用/权限)留给下次启动重试。
            }
        }
    }

    private static IEnumerable<string> BundledCandidates(string fileName)
    {
        yield return Path.Combine(AppContext.BaseDirectory, "Resources", "Sources", fileName);
        // 开发期从源码树直接跑:回退仓库根目录。
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CVideo.slnx")))
            {
                yield return Path.Combine(dir.FullName, "Resources", "Sources", fileName);
                break;
            }
        }
    }
}
