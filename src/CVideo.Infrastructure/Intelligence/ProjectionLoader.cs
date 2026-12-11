using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// 视觉投影层加载:SigLIP 的共享空间 = 归一化(vision_projection(pooler_output))。
/// 塔模型只出 pooler_output,投影矩阵从原版权重 safetensors 里按字节偏移 Range 抽取
/// (safetensors 头部是 JSON,含每个张量的 dtype/shape/offsets),抽完落本地缓存不再联网。
/// 缓存布局:outDim、inDim(Int32 LE)+ W(out×in 行主序 fp32)+ b(out fp32)。
/// </summary>
public static class ProjectionLoader
{
    public sealed record Projection(float[][] Matrix, float[] Bias);

    private const string WeightKey = "vision_projection.weight";
    private const string BiasKey = "vision_projection.bias";

    /// <summary>缓存命中直接读;否则从 safetensors 远端按偏移拉两个张量;失败返回 null。</summary>
    public static async Task<Projection?> LoadAsync(
        string cachePath, string safetensorsUrl, CancellationToken cancellationToken = default)
    {
        if (File.Exists(cachePath))
        {
            return ReadCache(cachePath);
        }

        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("CVideo/0.1");

        var tensors = await ReadTensorIndex(http, safetensorsUrl, cancellationToken).ConfigureAwait(false);
        if (tensors is not { } index
            || !index.Tensors.TryGetValue(WeightKey, out var weightMeta)
            || !index.Tensors.TryGetValue(BiasKey, out var biasMeta))
        {
            return null;
        }

        var dataStart = 8 + index.HeaderLength;
        var weight = await FetchTensor(http, safetensorsUrl, dataStart, weightMeta, cancellationToken)
            .ConfigureAwait(false);
        var biasData = await FetchTensor(http, safetensorsUrl, dataStart, biasMeta, cancellationToken)
            .ConfigureAwait(false);
        if (weight is not { } weightTensor || biasData is not { } biasTensor
            || weightTensor.Dims.Length != 2 || biasTensor.Dims.Length != 1)
        {
            return null;
        }

        var rows = weightTensor.Dims[0];
        var cols = weightTensor.Dims[1];
        var matrix = new float[rows][];
        for (var r = 0; r < rows; r++)
        {
            var row = new float[cols];
            Array.Copy(weightTensor.Values, r * cols, row, 0, cols);
            matrix[r] = row;
        }

        WriteCache(cachePath, matrix, biasTensor.Values);
        return new Projection(matrix, biasTensor.Values);
    }

    /// <summary>投影:pooler 向量 → 共享空间向量(未归一化,调用方负责 L2)。</summary>
    public static float[] Apply(Projection projection, ReadOnlySpan<float> pooled)
    {
        var rows = projection.Matrix;
        var output = new float[rows.Length];
        for (var o = 0; o < rows.Length; o++)
        {
            var row = rows[o];
            double sum = projection.Bias[o];
            for (var i = 0; i < row.Length; i++)
            {
                sum += row[i] * pooled[i];
            }

            output[o] = (float)sum;
        }

        return output;
    }

    /// <summary>读 safetensors 头:返回 张量名→元数据 与头长(含填充)。</summary>
    private static async Task<(Dictionary<string, TensorMeta> Tensors, int HeaderLength)?> ReadTensorIndex(
        HttpClient http, string url, CancellationToken ct)
    {
        // 头长本身 8 字节,头部 JSON 从几十 KB 到几 MB;一次拉 1MB 足够常见模型。
        var head = await FetchRange(http, url, 0, 1024 * 1024, ct).ConfigureAwait(false);
        if (head is null || head.Length < 8)
        {
            return null;
        }

        var headerLength = (int)BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(0, 8));
        if (headerLength <= 0 || head.Length < 8 + headerLength)
        {
            return null;
        }

        var json = Encoding.UTF8.GetString(head, 8, headerLength);
        using var document = JsonDocument.Parse(json);
        var tensors = new Dictionary<string, TensorMeta>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Object
                || !property.Value.TryGetProperty("data_offsets", out var offsets)
                || offsets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var dims = new List<int>();
            if (property.Value.TryGetProperty("shape", out var shape))
            {
                foreach (var d in shape.EnumerateArray())
                {
                    dims.Add(d.GetInt32());
                }
            }

            tensors[property.Name] = new TensorMeta(
                property.Value.TryGetProperty("dtype", out var dtype) ? dtype.GetString() ?? string.Empty : string.Empty,
                [.. dims],
                offsets[0].GetInt64(),
                offsets[1].GetInt64());
        }

        return (tensors, headerLength);
    }

    private static async Task<(float[] Values, int[] Dims)?> FetchTensor(
        HttpClient http, string url, long dataStart, TensorMeta meta, CancellationToken ct)
    {
        if (meta.Dims.Length == 0)
        {
            return null;
        }

        var raw = await FetchRange(http, url, dataStart + meta.Begin, dataStart + meta.End, ct)
            .ConfigureAwait(false);
        if (raw is null)
        {
            return null;
        }

        var total = 1;
        foreach (var d in meta.Dims)
        {
            total *= d;
        }

        var values = new float[total];
        if (meta.Dtype == "F16")
        {
            if (raw.Length < total * 2)
            {
                return null;
            }

            for (var i = 0; i < total; i++)
            {
                values[i] = (float)BitConverter.UInt16BitsToHalf(
                    BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(i * 2, 2)));
            }
        }
        else if (meta.Dtype == "F32")
        {
            if (raw.Length < total * 4)
            {
                return null;
            }

            for (var i = 0; i < total; i++)
            {
                values[i] = BitConverter.Int32BitsToSingle(
                    BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i * 4, 4)));
            }
        }
        else
        {
            return null;
        }

        return (values, meta.Dims);
    }

    private static async Task<byte[]?> FetchRange(HttpClient http, string url, long start, long end, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static Projection? ReadCache(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 8)
        {
            return null;
        }

        var outDim = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0, 4));
        var inDim = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4));
        if (outDim <= 0 || inDim <= 0 || bytes.Length != 8 + outDim * inDim * 4 + outDim * 4)
        {
            return null;
        }

        var matrix = new float[outDim][];
        var offset = 8;
        for (var o = 0; o < outDim; o++)
        {
            var row = new float[inDim];
            for (var i = 0; i < inDim; i++)
            {
                row[i] = BitConverter.Int32BitsToSingle(
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + (o * inDim + i) * 4, 4)));
            }

            matrix[o] = row;
            offset += inDim * 4;
        }

        var bias = new float[outDim];
        for (var o = 0; o < outDim; o++)
        {
            bias[o] = BitConverter.Int32BitsToSingle(
                BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + o * 4, 4)));
        }

        return new Projection(matrix, bias);
    }

    private static void WriteCache(string path, float[][] matrix, float[] bias)
    {
        var outDim = matrix.Length;
        var inDim = matrix[0].Length;
        using var stream = File.Create(path);
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, outDim);
        stream.Write(buffer);
        BinaryPrimitives.WriteInt32LittleEndian(buffer, inDim);
        stream.Write(buffer);
        foreach (var row in matrix)
        {
            foreach (var value in row)
            {
                BinaryPrimitives.WriteInt32LittleEndian(buffer, BitConverter.SingleToInt32Bits(value));
                stream.Write(buffer);
            }
        }

        foreach (var value in bias)
        {
            BinaryPrimitives.WriteInt32LittleEndian(buffer, BitConverter.SingleToInt32Bits(value));
            stream.Write(buffer);
        }
    }

    private sealed record TensorMeta(string Dtype, int[] Dims, long Begin, long End);
}
