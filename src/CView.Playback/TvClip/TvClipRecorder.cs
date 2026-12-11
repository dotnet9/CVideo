using CVideo.Playback.Ffmpeg;

namespace CVideo.Playback.TvClip;

/// <summary>录制结果:目标文件与实际字节数。</summary>
public sealed record TvClipResult(string TargetFile, long Bytes);

/// <summary>
/// 直播片段录制:对频道地址跑一次 ffmpeg 流拷贝(-c copy,不转码),
/// 适合回看与精彩片段快速入库;网络源失败由退出码反映,不抛网络异常。
/// </summary>
public static class TvClipRecorder
{
    public static async Task<TvClipResult> RecordAsync(
        FfmpegPaths paths, string source, string targetFile, int seconds,
        CancellationToken cancellationToken = default)
    {
        var arguments =
            $"-hide_banner -loglevel error -i \"{source}\" -t {seconds} -c copy -y \"{targetFile}\"";
        var result = await FfmpegRunner.RunAsync(paths.Ffmpeg, arguments, cancellationToken)
            .ConfigureAwait(false);
        var bytes = File.Exists(targetFile) ? new FileInfo(targetFile).Length : 0;
        return new TvClipResult(targetFile, bytes);
    }
}
