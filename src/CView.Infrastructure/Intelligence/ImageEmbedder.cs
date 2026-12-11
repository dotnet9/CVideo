using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// SigLIP2 图像编码器(ONNX):解码 → 拉伸到 256² → (x/255−0.5)/0.5 归一化 →
/// 推理 → L2 归一化输出 768 维向量,与 TagIndex 的标签向量同空间。
/// 输入/输出名从模型元数据自动发现,适配不同导出命名。
/// </summary>
public sealed class ImageEmbedder : IDisposable
{
    public const int InputSize = 256;
    private const float Mean = 0.5f;
    private const float Std = 0.5f;

    private readonly InferenceSession _session;
    private readonly string _inputName;
    private readonly string _outputName;
    private readonly ProjectionLoader.Projection? _projection;

    private ImageEmbedder(InferenceSession session, string inputName, string outputName,
        ProjectionLoader.Projection? projection)
    {
        _session = session;
        _inputName = inputName;
        _outputName = outputName;
        _projection = projection;
    }

    /// <summary>
    /// 模型不存在或加载失败返回 null,调用方降级为无智能模式。
    /// 给了投影层则用视觉塔(pooler_output + 手动投影),否则要求全模型(image_embeds)。
    /// </summary>
    public static ImageEmbedder? TryCreate(string modelPath, ProjectionLoader.Projection? projection = null,
        bool disableGraphOptimization = false)
    {
        if (!File.Exists(modelPath))
        {
            return null;
        }

        try
        {
            var options = new SessionOptions();
            if (disableGraphOptimization)
            {
                // 部分 fp16 全模型导出在优化融合后子图裁剪失效,关掉可解。
                options.GraphOptimizationLevel = GraphOptimizationLevel.ORT_DISABLE_ALL;
            }

            var session = new InferenceSession(modelPath, options);
            var inputName = session.InputMetadata.Keys
                .FirstOrDefault(k => k.Contains("pixel", StringComparison.OrdinalIgnoreCase))
                ?? session.InputMetadata.Keys.First();
            var outputName = session.OutputMetadata.Keys
                .FirstOrDefault(k => k.Contains("image_embeds", StringComparison.OrdinalIgnoreCase))
                ?? session.OutputMetadata.Keys
                    .FirstOrDefault(k => k.Contains("pooler", StringComparison.OrdinalIgnoreCase))
                ?? session.OutputMetadata.Keys
                    .FirstOrDefault(k => k.Contains("embed", StringComparison.OrdinalIgnoreCase))
                ?? session.OutputMetadata.Keys.First();
            return new ImageEmbedder(session, inputName, outputName, projection);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException)
        {
            return null;
        }
    }

    /// <summary>模型输入元数据(名字→形状/类型),诊断用。</summary>
    public IReadOnlyDictionary<string, NodeMetadata> Inputs => _session.InputMetadata;

    /// <summary>模型输出元数据,诊断用。</summary>
    public IReadOnlyDictionary<string, NodeMetadata> Outputs => _session.OutputMetadata;

    /// <summary>实际请求的输入/输出名,诊断用。</summary>
    public string InputName => _inputName;

    public string OutputName => _outputName;

    /// <summary>图像字节 → 归一化嵌入向量;解码失败抛 InvalidDataException。</summary>
    public float[] Embed(byte[] imageBytes)
    {
        using var bitmap = SKBitmap.Decode(imageBytes)
            ?? throw new InvalidDataException("无法解码图像。");
        var tensor = Preprocess(bitmap);
        // 只请求所需输出;有投影层时拿 pooler_output,否则拿全模型的 image_embeds。
        using var results = _session.Run(
            new NamedOnnxValue[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) },
            new[] { _outputName });
        var raw = results.First().AsEnumerable<float>().ToArray();
        if (_projection is not null)
        {
            raw = ProjectionLoader.Apply(_projection, raw);
        }

        Normalize(raw);
        return raw;
    }

    public DenseTensor<float> Preprocess(SKBitmap source)
    {
        using var resized = source.Resize(
            new SKImageInfo(InputSize, InputSize), new SKSamplingOptions(SKCubicResampler.Mitchell));

        var plane = InputSize * InputSize;
        var data = new float[3 * plane];
        var tensor = new DenseTensor<float>(data, new[] { 1, 3, InputSize, InputSize });
        for (var y = 0; y < InputSize; y++)
        {
            for (var x = 0; x < InputSize; x++)
            {
                var pixel = resized.GetPixel(x, y);
                var target = y * InputSize + x;
                data[target] = NormalizeChannel(pixel.Red);
                data[plane + target] = NormalizeChannel(pixel.Green);
                data[plane * 2 + target] = NormalizeChannel(pixel.Blue);
            }
        }

        return tensor;
    }

    private static float NormalizeChannel(byte value) => (value / 255f - Mean) / Std;

    private static void Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var value in vector)
        {
            sum += value * value;
        }

        var norm = Math.Sqrt(sum);
        if (norm == 0)
        {
            return;
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }
    }

    public void Dispose() => _session.Dispose();
}
