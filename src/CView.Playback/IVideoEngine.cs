namespace CVideo.Playback;

/// <summary>媒体轨道画像:决定「直连播放」还是「ffmpeg 管道转封装 / 转码」。</summary>
public sealed record MediaTrackInfo(
    string Container,
    string VideoCodec,
    string AudioCodec,
    bool IsHdr,
    bool IsInterlaced);

/// <summary>
/// 视频引擎抽象:平台直连引擎与 ffmpeg 管道引擎两种实现;
/// 缓存目录、ffmpeg 路径、日志全部由 App 注入,本层不做环境假设。
/// </summary>
public interface IVideoEngine : IAsyncDisposable
{
    /// <summary>不转封装、不转码即可直接播放。</summary>
    bool CanPlayDirect(MediaTrackInfo info);

    /// <summary>打开播放目标;file / http / 管道等协议由实现自行解析。</summary>
    ValueTask OpenAsync(Uri source, CancellationToken cancellationToken = default);
}
