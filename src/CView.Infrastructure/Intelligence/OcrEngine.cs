using CVideo.Core.Imaging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>PP-OCR 端侧 OCR:检测(DBNet)找文字行,识别(CRNN/CTC)出文本。</summary>
/// <param name="detModelPath">ch_PP-OCRv*_det_infer.onnx。</param>
/// <param name="recModelPath">ch_PP-OCRv*_rec_infer.onnx。</param>
/// <param name="dictChars">ppocr_keys_v1.txt 的字符表(行序即类别序)。</param>
public sealed class OcrEngine : IDisposable
{
    private const int DetMaxEdge = 960;   // 检测输入最长边(短边也归一到 32 倍数)。
    private const int RecHeight = 48;     // 识别输入固定高。
    private const int RecMaxWidth = 320;  // 识别单行最长边,超宽按比例压。

    private readonly InferenceSession _det;
    private readonly InferenceSession _rec;
    private readonly IReadOnlyList<char> _dict;

    public OcrEngine(string detModelPath, string recModelPath, IReadOnlyList<char> dictChars)
    {
        _det = new InferenceSession(detModelPath);
        _rec = new InferenceSession(recModelPath);
        _dict = dictChars;
    }

    public static OcrEngine? TryCreate(string detModelPath, string recModelPath, string dictPath)
    {
        try
        {
            if (!File.Exists(detModelPath) || !File.Exists(recModelPath) || !File.Exists(dictPath))
            {
                return null;
            }

            var dict = File.ReadAllLines(dictPath)
                .Select(line => line.Length > 0 ? line[0] : default)
                .Where(c => c != default)
                .ToList();
            return new OcrEngine(detModelPath, recModelPath, dict);
        }
        catch (Exception ex) when (ex is IOException or OnnxRuntimeException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>整图识别:返回检测到的文字行(按阅读顺序);解码失败抛 InvalidOperationException。</summary>
    public IReadOnlyList<OcrLine> Recognize(byte[] imageBytes)
    {
        using var source = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidDataException("OCR 无法解码图像。");
        var (detTensor, scale, padW, padH) = BuildDetTensor(source);
        var map = RunDet(detTensor, padW, padH);
        var boxes = OcrDecode.DbBoxes(map, padW, padH);
        var lines = new List<OcrLine>();
        foreach (var (x, y, w, h) in boxes)
        {
            // 概率图坐标 → 原图坐标(去归一缩放)。
            var cropRect = new SKRectI(
                (int)(x / scale),
                (int)((y - 0) / scale),
                Math.Min(source.Width, (int)((x + w) / scale)),
                Math.Min(source.Height, (int)((y + h) / scale)));
            if (cropRect.Width < 8 || cropRect.Height < 8)
            {
                continue;
            }

            using var crop = new SKBitmap(cropRect.Width, cropRect.Height);
            using (var canvas = new SKCanvas(crop))
            {
                canvas.DrawBitmap(source,
                    new SKRect(cropRect.Left, cropRect.Top, cropRect.Right, cropRect.Bottom),
                    new SKRect(0, 0, cropRect.Width, cropRect.Height));
            }

            var (tensor, steps) = BuildRecTensor(crop);
            var line = RunRec(tensor, steps);
            if (line.Text.Trim().Length > 0)
            {
                lines.Add(new OcrLine(line.Text, line.Confidence,
                    cropRect.Left, cropRect.Top, cropRect.Width, cropRect.Height));
            }
        }

        return lines;
    }

    /// <summary>检测预处理:等比缩到最长边 ≤ 960,宽高补齐到 32 倍数;返回张量与还原比例。</summary>
    private (DenseTensor<float> Tensor, float Scale, int PaddedW, int PaddedH) BuildDetTensor(SKBitmap source)
    {
        var scale = Math.Min(1f, (float)DetMaxEdge / Math.Max(source.Width, source.Height));
        var w = Math.Max(32, RoundTo32((int)(source.Width * scale)));
        var h = Math.Max(32, RoundTo32((int)(source.Height * scale)));
        scale = (float)w / source.Width; // 用实际目标尺寸反推,映射回原图更准。

        using var resized = new SKBitmap(w, h);
        using (var canvas = new SKCanvas(resized))
        {
            canvas.DrawBitmap(source, new SKRect(0, 0, w, h));
        }

        var tensor = new DenseTensor<float>([1, 3, h, w]);
        FillChw(tensor, resized);
        return (tensor, scale, w, h);
    }

    /// <summary>跑检测,输出 [1,1,H,W] 概率图。</summary>
    private float[] RunDet(DenseTensor<float> tensor, int width, int height)
    {
        using var results = _det.Run([NamedOnnxValue.CreateFromTensor(FindInput(_det), tensor)]);
        var output = results[0].AsTensor<float>();
        var map = new float[width * height];
        for (var i = 0; i < map.Length && i < output.Length; i++)
        {
            map[i] = output[i];
        }

        return map;
    }

    /// <summary>识别预处理:行图缩到高 48、宽不超 320,右侧灰底补齐;返回张量与时间步数。</summary>
    private (DenseTensor<float> Tensor, int Steps) BuildRecTensor(SKBitmap crop)
    {
        var scale = (float)RecHeight / crop.Height;
        var width = Math.Clamp((int)(crop.Width * scale), 8, RecMaxWidth);
        using var resized = new SKBitmap(width, RecHeight);
        using (var canvas = new SKCanvas(resized))
        {
            canvas.Clear(new SKColor(127, 127, 127)); // 归一化后为 0 的灰底。
            canvas.DrawBitmap(crop, new SKRect(0, 0, width, RecHeight));
        }

        var tensor = new DenseTensor<float>([1, 3, RecHeight, width]);
        FillChw(tensor, resized);
        return (tensor, width / 8);
    }

    /// <summary>跑识别,输出 [1,T,C] logits 转成逐帧数组。</summary>
    private OcrLine RunRec(DenseTensor<float> tensor, int steps)
    {
        using var results = _rec.Run([NamedOnnxValue.CreateFromTensor(FindInput(_rec), tensor)]);
        var output = results[0].AsTensor<float>();
        var dims = output.Dimensions; // [1, T, C]
        var timeSteps = dims[1];
        var classes = dims[2];
        var frameLogits = new float[timeSteps][];
        for (var t = 0; t < timeSteps; t++)
        {
            var frame = new float[classes];
            for (var c = 0; c < classes; c++)
            {
                frame[c] = output[0, t, c];
            }

            frameLogits[t] = frame;
        }

        return OcrDecode.CtcGreedyDecode(frameLogits, _dict);
    }

    /// <summary>像素 → CHW 张量,PP-OCR 归一化:(x/255 - 0.5)/0.5。</summary>
    private static void FillChw(DenseTensor<float> tensor, SKBitmap bitmap)
    {
        var width = bitmap.Width;
        var pixels = bitmap.Pixels;
        var plane = width * bitmap.Height;
        for (var i = 0; i < plane; i++)
        {
            var pixel = pixels[i];
            var y = i / width;
            var x = i % width;
            tensor[0, 0, y, x] = ((pixel.Red / 255f) - 0.5f) / 0.5f;
            tensor[0, 1, y, x] = ((pixel.Green / 255f) - 0.5f) / 0.5f;
            tensor[0, 2, y, x] = ((pixel.Blue / 255f) - 0.5f) / 0.5f;
        }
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
