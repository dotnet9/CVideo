using CVideo.Core.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// YOLOv8/v11n 端侧物体检测(用户自备单个 ONNX):letterbox 640 → RGB /255 CHW →
/// 推理 → YoloDecode 还原原图坐标。布局兼容 [1,C,N] 与 [1,N,C](转置在解码侧按维度判)。
/// </summary>
public sealed class YoloEngine : IDisposable
{
    private const int TargetEdge = 640;
    private const float ScoreThreshold = 0.35f;

    private readonly InferenceSession _session;

    public YoloEngine(string modelPath) => _session = new InferenceSession(modelPath);

    public static YoloEngine? TryCreate(string modelPath)
    {
        try
        {
            return File.Exists(modelPath) ? new YoloEngine(modelPath) : null;
        }
        catch (Exception ex) when (ex is IOException or OnnxRuntimeException or InvalidDataException
            or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>整图检测;解不开图抛 InvalidDataException。</summary>
    public IReadOnlyList<YoloDetection> Detect(byte[] imageBytes)
    {
        using var source = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidDataException("物体检测无法解码图像。");
        return Detect(source);
    }

    public IReadOnlyList<YoloDetection> Detect(SKBitmap source)
    {
        var (scale, padX, padY, targetW, targetH) = YoloDecode.Letterbox(
            source.Width, source.Height, TargetEdge);
        using var canvas = new SKBitmap(targetW, targetH);
        using (var painter = new SKCanvas(canvas))
        {
            painter.Clear(SKColors.Black);
            var drawW = (int)(source.Width * scale);
            var drawH = (int)(source.Height * scale);
            painter.DrawBitmap(source, new SKRect(padX, padY, padX + drawW, padY + drawH));
        }

        var tensor = BuildTensor(canvas);
        using var results = _session.Run(
        [
            NamedOnnxValue.CreateFromTensor(_session.InputMetadata.First().Key, tensor),
        ]);
        var output = results[0].AsTensor<float>();
        var dims = output.Dimensions; // [1, C, N] 或 [1, N, C]
        float[] flat = output.ToArray();
        if (dims.Length == 3 && dims[1] > dims[2])
        {
            return YoloDecode.Decode(flat, dims[1], dims[2], scale, padX, padY, ScoreThreshold);
        }

        if (dims.Length == 3 && dims[2] > dims[1])
        {
            // [1, N, C]:转置成通道在前再走同一解码。
            var count = dims[1];
            var channels = dims[2];
            var transposed = new float[flat.Length];
            for (var anchor = 0; anchor < count; anchor++)
            {
                for (var channel = 0; channel < channels; channel++)
                {
                    transposed[channel * count + anchor] = flat[anchor * channels + channel];
                }
            }

            return YoloDecode.Decode(transposed, channels, count, scale, padX, padY, ScoreThreshold);
        }

        return [];
    }

    /// <summary>像素 → CHW RGB,/255(YOLO 官方预处理)。</summary>
    private static DenseTensor<float> BuildTensor(SKBitmap bitmap)
    {
        var width = bitmap.Width;
        var pixels = bitmap.Pixels;
        var tensor = new DenseTensor<float>([1, 3, bitmap.Height, width]);
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            var y = i / width;
            var x = i % width;
            tensor[0, 0, y, x] = pixel.Red / 255f;
            tensor[0, 1, y, x] = pixel.Green / 255f;
            tensor[0, 2, y, x] = pixel.Blue / 255f;
        }

        return tensor;
    }

    public void Dispose() => _session.Dispose();
}
