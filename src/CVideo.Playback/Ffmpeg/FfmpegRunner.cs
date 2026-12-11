using System.Diagnostics;

namespace CVideo.Playback.Ffmpeg;

/// <summary>ffmpeg / ffprobe 进程一次运行的产出。</summary>
public sealed record FfmpegResult(int ExitCode, string StdOut, string StdError)
{
    public bool Success => ExitCode == 0;
}

/// <summary>
/// ffmpeg 家族工具的进程封装:异步运行、收集 stdout/stderr、可取消。
/// 转封装/抽帧等长驻管道在专门引擎里管理,这里只做一次性命令。
/// </summary>
public static class FfmpegRunner
{
    public static async Task<FfmpegResult> RunAsync(
        FfmpegPaths paths, string arguments, CancellationToken cancellationToken = default) =>
        await RunAsync(paths.Ffmpeg, arguments, cancellationToken).ConfigureAwait(false);

    public static async Task<FfmpegResult> RunAsync(
        string executable, string arguments, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"无法启动进程:{executable}");

        var stdOut = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stdError = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        return new FfmpegResult(
            process.ExitCode,
            await stdOut.ConfigureAwait(false),
            await stdError.ConfigureAwait(false));
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or SystemException)
        {
            // 进程已自行退出,无需处理。
        }
    }
}
