using System.Diagnostics;
using System.Text;

namespace CVideo.Content.Hongguo;

/// <summary>ohg CLI 的一次调用结果;Failed 时带 stderr 摘要。</summary>
public sealed record OhgResult(bool Ok, string Stdout, string Stderr)
{
    public static OhgResult Fail(string stderr) => new(false, string.Empty, stderr);
}

/// <summary>
/// ohg(openhongguo CLI)的进程包装:匿名 SDK,免登录免 Key。
/// 解密依赖 ffmpeg,子进程 PATH 里补上应用旁的 Vendor/ffmpeg。
/// 进程定位与应用旁 Vendor/ffmpeg 同款次序:显式路径 → 应用旁 → 仓库根 → PATH。
/// </summary>
public sealed class OhgCli
{
    private readonly string? _explicitExe;
    private readonly string? _explicitFfmpegDir;

    public OhgCli(string? explicitExe = null, string? explicitFfmpegDir = null)
    {
        _explicitExe = explicitExe;
        _explicitFfmpegDir = explicitFfmpegDir;
    }

    /// <summary>ohg.exe 绝对路径;找不到(null)时红果源不可用,界面按无此源处理。</summary>
    public string? ResolveExecutable()
    {
        foreach (var candidate in CandidatePaths())
        {
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>是否具备运行条件(exe 在,ffmpeg 目录能定位)。</summary>
    public bool IsAvailable() => ResolveExecutable() is not null && ResolveFfmpegDirectory() is not null;

    public async Task<OhgResult> RunAsync(string arguments, CancellationToken cancellationToken = default)
    {
        var exe = ResolveExecutable();
        if (exe is null)
        {
            return OhgResult.Fail("ohg 可执行文件不存在");
        }

        var start = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (ResolveFfmpegDirectory() is { } ffmpegDir)
        {
            var path = Environment.GetEnvironmentVariable("PATH");
            start.EnvironmentVariables["PATH"] = string.IsNullOrEmpty(path) ? ffmpegDir : $"{ffmpegDir}{Path.PathSeparator}{path}";
        }

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return OhgResult.Fail("进程启动失败");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return new OhgResult(process.ExitCode == 0, await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OhgResult.Fail(ex.Message);
        }
    }

    private IEnumerable<string> CandidatePaths()
    {
        var suffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        if (_explicitExe is not null)
        {
            yield return _explicitExe;
        }

        yield return Path.Combine(AppContext.BaseDirectory, "Vendor", "ohg", "ohg" + suffix);
        yield return Path.Combine(Environment.CurrentDirectory, "Vendor", "ohg", "ohg" + suffix);
        yield return "ohg" + suffix;
    }

    private string? ResolveFfmpegDirectory()
    {
        if (_explicitFfmpegDir is not null && Directory.Exists(_explicitFfmpegDir))
        {
            return _explicitFfmpegDir;
        }

        foreach (var directory in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "Vendor", "ffmpeg"),
                     Path.Combine(Environment.CurrentDirectory, "Vendor", "ffmpeg"),
                 })
        {
            if (File.Exists(Path.Combine(directory, "ffmpeg" + (OperatingSystem.IsWindows() ? ".exe" : string.Empty))))
            {
                return directory;
            }
        }

        return null;
    }
}
