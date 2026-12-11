namespace CVideo.Playback.Ffmpeg;

/// <summary>ffmpeg / ffprobe 可执行文件定位结果;找不到时为 null,调用方决定降级。</summary>
public sealed record FfmpegPaths(string Ffmpeg, string Ffprobe)
{
    private static readonly bool IsWindows = OperatingSystem.IsWindows();
    private static readonly string ExeSuffix = IsWindows ? ".exe" : string.Empty;

    /// <summary>
    /// 依次找:显式目录 → 应用旁的 Vendor/ffmpeg(构建期脚本下载)→ PATH。
    /// 两件套都齐才返回,避免半套可用。
    /// </summary>
    public static FfmpegPaths? Resolve(string? bundledDirectory = null)
    {
        foreach (var directory in CandidateDirectories(bundledDirectory))
        {
            var ffmpeg = Path.Combine(directory, "ffmpeg" + ExeSuffix);
            var ffprobe = Path.Combine(directory, "ffprobe" + ExeSuffix);
            if (File.Exists(ffmpeg) && File.Exists(ffprobe))
            {
                return new FfmpegPaths(ffmpeg, ffprobe);
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories(string? bundledDirectory)
    {
        if (bundledDirectory is not null)
        {
            yield return bundledDirectory;
        }

        yield return Path.Combine(AppContext.BaseDirectory, "Vendor", "ffmpeg");

        // 开发期从仓库根运行(dotnet run)时,包在仓库的 Vendor 下。
        yield return Path.Combine(Environment.CurrentDirectory, "Vendor", "ffmpeg");

        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (pathVariable is null)
        {
            yield break;
        }

        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            yield return directory.Trim();
        }
    }
}
