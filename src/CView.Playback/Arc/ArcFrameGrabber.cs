using Avalonia;
using CView.Playback.Arc;
using SkiaSharp;
using TKCode.Arc;

namespace CView.Playback;

/// <summary>
/// Arc 直读会话的进度条缩略图帧抓取器:独立一路暂停态播放器(CPU 帧),
/// 装载媒体后按目标时间 Seek,等 FrameAvailable 再 TryAcquireFrame 拷贝成 SKBitmap。
/// 同一源只装载一次,连续悬停拖动只做 Seek——抓帧开销就是一次小尺寸解码拷贝。
/// </summary>
public sealed class ArcFrameGrabber : IDisposable
{
    private readonly IVideoPlayer _player;
    private Uri? _loadedSource;
    private TaskCompletionSource<bool>? _waiter;

    public ArcFrameGrabber()
    {
        _player = ArcVideo.Backend.CreatePlayer(new VideoPlayerOptions { PreferGpuFrames = false });
        _player.FrameAvailable += OnFrameReady;
        _player.Failed += OnFailed;
    }

    /// <summary>本机直读内核是否就绪(simulated 抓帧无意义)。</summary>
    public static bool Available => ArcVideo.Backend.IsReal;

    private void OnFrameReady(object? sender, EventArgs e) => _waiter?.TrySetResult(true);

    private void OnFailed(object? sender, VideoErrorEventArgs e) => _waiter?.TrySetResult(false);

    /// <summary>
    /// 抓取 <paramref name="positionMs"/> 处的一帧;超时(2.5 秒)或失败返回 null。
    /// 必须在 UI 线程调用(事件与 Seek 都落在创建线程的同步上下文)。
    /// </summary>
    public async Task<SKBitmap?> GrabAsync(Uri source, long positionMs, int width = 176, CancellationToken cancellationToken = default)
    {
        if (!Available || _player.State is VideoPlaybackState.Failed)
        {
            return null;
        }

        try
        {
            if (_loadedSource != source)
            {
                _waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await _player.LoadAsync(VideoSource.FromUri(source), cancellationToken);
                _loadedSource = source;
            }

            var height = width * 9 / 16;
            _waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _player.Seek(TimeSpan.FromMilliseconds(Math.Max(0, positionMs)), VideoSeekMode.Fast);
            var completed = await Task.WhenAny(_waiter.Task, Task.Delay(2500, cancellationToken));
            if (completed != _waiter.Task || !_waiter.Task.Result)
            {
                return null;
            }

            return CopyFrame(width, height);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>同步拷贝当前帧(ref struct 租约不能跨 await,单独一个同步块完成)。</summary>
    private SKBitmap? CopyFrame(int width, int height)
    {
        if (!_player.TryAcquireFrame(
                new VideoFrameRequest(TimeSpan.Zero, new PixelSize(width, height), VideoFrameKinds.CpuBgra),
                out var lease))
        {
            return null;
        }

        using (lease)
        {
            if (lease.Kind != VideoFrameKinds.CpuBgra || lease.Pixels.IsEmpty)
            {
                return null;
            }

            var bitmap = new SKBitmap(lease.Size.Width, lease.Size.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            var destination = bitmap.GetPixels();
            var source = lease.Pixels;
            var stride = lease.RowBytes;
            unsafe
            {
                fixed (byte* sourcePtr = source)
                {
                    for (var row = 0; row < lease.Size.Height; row++)
                    {
                        Buffer.MemoryCopy(
                            sourcePtr + (long)row * stride,
                            (byte*)destination + (long)row * lease.Size.Width * 4,
                            (long)lease.Size.Width * 4,
                            (long)lease.Size.Width * 4);
                    }
                }
            }

            return bitmap;
        }
    }

    public void Dispose()
    {
        _player.FrameAvailable -= OnFrameReady;
        _player.Failed -= OnFailed;
        _player.Dispose();
    }
}
