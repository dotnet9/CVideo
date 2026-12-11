using CVideo.Core.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// YuNet 检测 + SFace 嵌入的端侧人脸管线:整图 → 人脸框与五点 → 112×112 对齐图 → 128 维向量。
/// 输入预处理遵循 OpenCV 语义:BGR 原值 0-255 不归一化;检测图最长边 ≤640(模型定死输入时缩到该值)
/// 再右下零填充到 32 倍数;SFace 吃五点对齐后的 112×112(原值 BGR)。
/// </summary>
public sealed class FaceEngine : IDisposable
{
    /// <summary>聚类余弦阈值(OpenCV FaceRecognizerSF 推荐值)。</summary>
    public const double ClusterThreshold = 0.363;

    private const float DetThreshold = 0.6f;
    private const int DetMaxEdge = 640;

    private readonly InferenceSession _det;
    private readonly InferenceSession _rec;
    private readonly int[] _detFixedDims; // 模型定死输入时非空(如 2023mar 固定 320)。

    public FaceEngine(string detModelPath, string recModelPath)
    {
        _det = new InferenceSession(detModelPath);
        _rec = new InferenceSession(recModelPath);
        var input = _det.InputMetadata.First().Value.Dimensions;
        _detFixedDims = input is { Length: 4 } dims && dims[2] > 0 && dims[3] > 0
            ? [dims[2], dims[3]]
            : [];
    }

    public static FaceEngine? TryCreate(string detModelPath, string recModelPath)
    {
        try
        {
            if (!File.Exists(detModelPath) || !File.Exists(recModelPath))
            {
                return null;
            }

            return new FaceEngine(detModelPath, recModelPath);
        }
        catch (Exception ex) when (ex is IOException or OnnxRuntimeException or InvalidDataException
            or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>整图处理:检测出的人脸(框为原图坐标)。解码失败抛 InvalidDataException。</summary>
    public IReadOnlyList<FaceBox> Detect(byte[] imageBytes)
    {
        using var source = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidDataException("人脸检测无法解码图像。");
        return Detect(source);
    }

    public IReadOnlyList<FaceBox> Detect(SKBitmap source)
    {
        var (tensor, scale, paddedW, paddedH) = BuildDetTensor(source);
        var outputs = new Dictionary<string, float[]>();
        using (var results = _det.Run([NamedOnnxValue.CreateFromTensor(FindInput(_det), tensor)]))
        {
            foreach (var value in results)
            {
                var tensorOut = value.AsTensor<float>();
                outputs[value.Name] = tensorOut.ToArray();
            }
        }

        var faces = outputs.ContainsKey("bbox_8")
            ? FaceDecode.Decode(outputs, paddedW, paddedH, DetThreshold)
            : DecodeLegacy(outputs, paddedW, paddedH);
        return faces
            .Select(box => RescaleBox(box, scale))
            .Where(box => box.W >= 8 && box.H >= 8)
            .ToList();
    }

    /// <summary>五点对齐 → SFace 嵌入(128 维,顺序随模型)。点数不足或变换退化抛 InvalidOperationException。</summary>
    public float[] Embed(SKBitmap source, IReadOnlyList<(float X, float Y)> landmarks)
    {
        var transform = FaceAlign.TransformFor(landmarks)
            ?? throw new InvalidOperationException("五点不可对齐(点数不足或退化)。");
        using var aligned = new SKBitmap(FaceAlign.AlignedSize, FaceAlign.AlignedSize);
        using (var canvas = new SKCanvas(aligned))
        {
            canvas.Clear(SKColors.Black);
            canvas.SetMatrix(new SKMatrix(
                transform.A, -transform.B, transform.Tx,
                transform.B, transform.A, transform.Ty,
                0, 0, 1));
            canvas.DrawBitmap(source, 0, 0);
        }

        var tensor = BuildRecTensor(aligned);
        using var results = _rec.Run([NamedOnnxValue.CreateFromTensor(FindInput(_rec), tensor)]);
        return results[0].AsTensor<float>().ToArray();
    }

    /// <summary>一次处理:检测 + 逐脸对齐嵌入;cropDir 给出时对齐小图存 PNG(人物页缩略用)。</summary>
    public IReadOnlyList<DetectedFace> Process(SKBitmap source, string? cropDir = null)
    {
        var faces = Detect(source);
        var list = new List<DetectedFace>();
        foreach (var box in faces)
        {
            float[] embedding;
            string crop = string.Empty;
            try
            {
                var transform = FaceAlign.TransformFor(box.Landmarks);
                if (transform is null)
                {
                    continue;
                }

                embedding = Embed(source, box.Landmarks);
                if (cropDir is not null)
                {
                    Directory.CreateDirectory(cropDir);
                    crop = Path.Combine(cropDir, $"{Guid.NewGuid():N}.png");
                    using var aligned = RenderAligned(source, transform.Value);
                    using var data = aligned.Encode(SKEncodedImageFormat.Png, 90);
                    using var stream = File.OpenWrite(crop);
                    data.SaveTo(stream);
                }
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            list.Add(new DetectedFace(box.X, box.Y, box.W, box.H, box.Score, embedding, crop));
        }

        return list;
    }

    private SKBitmap RenderAligned(SKBitmap source, (float A, float B, float Tx, float Ty) transform)
    {
        var aligned = new SKBitmap(FaceAlign.AlignedSize, FaceAlign.AlignedSize);
        using var canvas = new SKCanvas(aligned);
        canvas.Clear(SKColors.Black);
        canvas.SetMatrix(new SKMatrix(
            transform.A, -transform.B, transform.Tx,
            transform.B, transform.A, transform.Ty,
            0, 0, 1));
        canvas.DrawBitmap(source, 0, 0);
        return aligned;
    }

    /// <summary>检测预处理:等比缩(最长边 ≤640;模型定死输入则用其尺寸),右下补零到 32 倍数。</summary>
    private (DenseTensor<float> Tensor, float Scale, int PaddedW, int PaddedH) BuildDetTensor(SKBitmap source)
    {
        int targetW, targetH;
        if (_detFixedDims is [var fw, var fh] && fw > 0 && fh > 0)
        {
            targetW = fw;
            targetH = fh;
        }
        else
        {
            var scaleTo = Math.Min(1f, (float)DetMaxEdge / Math.Max(source.Width, source.Height));
            targetW = Math.Max(32, RoundTo32((int)(source.Width * scaleTo)));
            targetH = Math.Max(32, RoundTo32((int)(source.Height * scaleTo)));
        }

        var scale = (float)targetW / source.Width;
        var drawW = Math.Max(1, (int)(source.Width * scale));
        var drawH = Math.Max(1, (int)(source.Height * scale));

        using var resized = new SKBitmap(targetW, targetH);
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(source, new SKRect(0, 0, drawW, drawH));
        }

        return (BuildChwTensor(resized), scale, targetW, targetH);
    }

    /// <summary>像素 → CHW 张量,BGR 原值(OpenCV blobFromImage 无归一化语义)。</summary>
    private static DenseTensor<float> BuildChwTensor(SKBitmap bitmap)
    {
        var width = bitmap.Width;
        var pixels = bitmap.Pixels;
        var tensor = new DenseTensor<float>([1, 3, bitmap.Height, width]);
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            var y = i / width;
            var x = i % width;
            tensor[0, 0, y, x] = pixel.Blue;
            tensor[0, 1, y, x] = pixel.Green;
            tensor[0, 2, y, x] = pixel.Red;
        }

        return tensor;
    }

    private static DenseTensor<float> BuildRecTensor(SKBitmap aligned)
    {
        // SFace 输入 112×112;若模型声明了别的固定尺寸则按其缩放。
        if (aligned.Width == FaceAlign.AlignedSize && aligned.Height == FaceAlign.AlignedSize)
        {
            return BuildChwTensor(aligned);
        }

        using var resized = Resize(aligned, FaceAlign.AlignedSize, FaceAlign.AlignedSize);
        return BuildChwTensor(resized);
    }

    private static SKBitmap Resize(SKBitmap source, int width, int height)
    {
        var resized = new SKBitmap(width, height);
        using var canvas = new SKCanvas(resized);
        canvas.DrawBitmap(source, new SKRect(0, 0, width, height));
        return resized;
    }

    private static FaceBox RescaleBox(FaceBox box, float scale) => scale switch
    {
        1f => box,
        _ => new FaceBox(
            box.X / scale, box.Y / scale, box.W / scale, box.H / scale, box.Score,
            box.Landmarks.Select(p => (p.X / scale, p.Y / scale)).ToList()),
    };

    /// <summary>旧式 3 输出兜底:loc/conf/iou 距离式解码(按模型实际输入尺寸)。</summary>
    private IReadOnlyList<FaceBox> DecodeLegacy(
        IReadOnlyDictionary<string, float[]> outputs, int paddedW, int paddedH)
    {
        float[]? loc = null, conf = null, kps = null;
        foreach (var (name, data) in outputs)
        {
            var lower = name.ToLowerInvariant();
            if (lower.Contains("loc"))
            {
                loc = data;
            }
            else if (lower.Contains("conf") || lower.Contains("scores"))
            {
                conf = data;
            }
            else if (lower.Contains("iou") || lower.Contains("kps") || lower.Contains("landmark"))
            {
                kps = data;
            }
        }

        if (loc is null || conf is null || kps is null)
        {
            return [];
        }

        return FaceDecode.DecodeLegacy(loc, conf, kps, paddedW, paddedH, DetThreshold);
    }

    private static int RoundTo32(int value) => Math.Max(32, (value + 31) / 32 * 32);

    private static string FindInput(InferenceSession session) =>
        session.InputMetadata.First().Key;

    public void Dispose()
    {
        _det.Dispose();
        _rec.Dispose();
    }
}
