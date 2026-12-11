using System.Buffers.Binary;
using System.Text.Json;

namespace CVideo.Core.Matching;

/// <summary>零样本标签:中文名、分组与该组的召回阈值。</summary>
public sealed record SemanticTag(
    string Id,
    string Title,
    string Group,
    double Threshold,
    IReadOnlyList<string> Prompts,
    IReadOnlyList<string> Aliases);

/// <summary>一张图对某个标签的命中。</summary>
public sealed record TagMatch(SemanticTag Tag, double Similarity);

/// <summary>
/// 标签索引:tags.json(标签表)+ tag_embeddings.bin(Float16 小端,每标签一 768 维向量)。
/// 图像编码器(M3)产出图向量后,用余弦相似度做零样本中文标签召回。
/// 本类是纯数学,不依赖推理框架,合成数据即可全量测试。
/// </summary>
public sealed class TagIndex
{
    private readonly float[][] _vectors;

    public TagIndex(IReadOnlyList<SemanticTag> tags, float[][] vectors, double defaultThreshold)
    {
        if (tags.Count != vectors.Length)
        {
            throw new ArgumentException("标签数与向量数不一致。");
        }

        Tags = tags;
        _vectors = vectors;
        DefaultThreshold = defaultThreshold;
    }

    public IReadOnlyList<SemanticTag> Tags { get; }

    public double DefaultThreshold { get; }

    /// <summary>加载(tags.json 流 + embeddings.bin 流;bin 为 Float16 小端、按标签顺序)。</summary>
    public static TagIndex Load(Stream tagsJson, Stream embeddingsBin)
    {
        using var document = JsonDocument.Parse(tagsJson);
        var root = document.RootElement;
        var dimension = root.TryGetProperty("embeddingDim", out var dim) ? dim.GetInt32() : throw new InvalidDataException("tags.json 缺 embeddingDim");
        var defaultThreshold = root.TryGetProperty("defaultThreshold", out var threshold)
            ? threshold.GetDouble()
            : 0.085;

        var tags = new List<SemanticTag>();
        foreach (var element in root.GetProperty("tags").EnumerateArray())
        {
            tags.Add(new SemanticTag(
                element.GetProperty("id").GetString() ?? string.Empty,
                element.GetProperty("title").GetString() ?? string.Empty,
                element.TryGetProperty("group", out var group) ? group.GetString() ?? string.Empty : string.Empty,
                element.TryGetProperty("threshold", out var t) ? t.GetDouble() : defaultThreshold,
                ReadStrings(element, "prompts"),
                ReadStrings(element, "aliases")));
        }

        var bytes = new byte[tags.Count * dimension * 2];
        if (embeddingsBin.Read(bytes, 0, bytes.Length) != bytes.Length)
        {
            throw new InvalidDataException("embedding 数据不足。");
        }

        var vectors = new float[tags.Count][];
        for (var i = 0; i < tags.Count; i++)
        {
            var vector = new float[dimension];
            for (var d = 0; d < dimension; d++)
            {
                var half = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan((i * dimension + d) * 2, 2));
                vector[d] = (float)BitConverter.UInt16BitsToHalf(half);
            }

            vectors[i] = vector;
        }

        return new TagIndex(tags, vectors, defaultThreshold);
    }

    /// <summary>按余弦相似度排名;超过各标签自身阈值的才入选。</summary>
    public IReadOnlyList<TagMatch> Rank(ReadOnlySpan<float> imageEmbedding, int max = 10)
    {
        var matches = new List<TagMatch>();
        for (var i = 0; i < Tags.Count; i++)
        {
            var similarity = CosineSimilarity(imageEmbedding, _vectors[i]);
            if (similarity >= Tags[i].Threshold)
            {
                matches.Add(new TagMatch(Tags[i], similarity));
            }
        }

        matches.Sort((a, b) => b.Similarity.CompareTo(a.Similarity));
        return matches.Take(max).ToList();
    }

    public static double CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            throw new ArgumentException("向量维度不一致或为空。");
        }

        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        var denominator = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denominator == 0 ? 0 : dot / denominator;
    }

    private static IReadOnlyList<string> ReadStrings(JsonElement element, string name) =>
        element.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(v => v.GetString() ?? string.Empty).ToList()
            : [];
}
