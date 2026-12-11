using CVideo.Core.Imaging;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// 人脸聚类合并建议(M53):簇均值相似度落在 [阈值-margin, 阈值) 的簇对提示合并;
/// ≥阈值本就同簇、< 阈值-margin 视为无关;结果按相似度降序;空/不匹配输入安全返回空。
/// </summary>
public sealed class FaceDecodeMergeSuggestionTests
{
    private static float[] Dir(float x, float y) => [x, y];

    [Fact]
    public void NearThresholdPair_IsSuggested()
    {
        // 簇 A 均值 (1,0),簇 B 均值 (cos8°≈0.990, sin8°≈0.139) → 相似度 ≈0.990,
        // 落在 [0.9-0.08=0.92? no: threshold 1.0, margin 0.08 → floor 0.92] 内但 < 1.0。
        var embeddings = new List<float[]>
        {
            Dir(1, 0), Dir(1, 0),                      // 簇 0
            Dir(0.990f, 0.139f),                       // 簇 1(与簇 0 相似度 ~0.990)
        };
        var labels = FaceDecode.GreedyCluster(embeddings, threshold: 1.0);

        var suggestions = FaceDecode.MergeSuggestions(embeddings, labels, threshold: 1.0, margin: 0.08);

        Assert.Single(suggestions);
        Assert.Equal(0, Math.Min(suggestions[0].ClusterA, suggestions[0].ClusterB));
        Assert.Equal(1, Math.Max(suggestions[0].ClusterA, suggestions[0].ClusterB));
        Assert.True(suggestions[0].Similarity is >= 0.92 and < 1.0);
    }

    [Fact]
    public void UnrelatedClusters_NotSuggested()
    {
        var embeddings = new List<float[]> { Dir(1, 0), Dir(0, 1) };
        var labels = FaceDecode.GreedyCluster(embeddings, threshold: 0.5);

        Assert.Empty(FaceDecode.MergeSuggestions(embeddings, labels, threshold: 0.5, margin: 0.08));
    }

    [Fact]
    public void MultiplePairs_SortedBySimilarityDescending()
    {
        var embeddings = new List<float[]>
        {
            Dir(1, 0),
            Dir(0.995f, 0.1f),   // 与簇 0 相似度 ~0.995
            Dir(0, 1),
            Dir(0.1f, 0.995f),   // 与簇 1 相似度 ~0.995
            Dir(0.5f, 0.5f),     // 与两簇相似度 ~0.707,不在建议带内 → 自立簇 2? 阈值 1.0 下会自立
        };
        var labels = FaceDecode.GreedyCluster(embeddings, threshold: 1.0);

        var suggestions = FaceDecode.MergeSuggestions(embeddings, labels, threshold: 1.0, margin: 0.08);
        Assert.True(suggestions.Count >= 2);
        Assert.True(suggestions[0].Similarity >= suggestions[^1].Similarity);
    }

    [Fact]
    public void EmptyOrMismatchedInput_SafeEmpty()
    {
        Assert.Empty(FaceDecode.MergeSuggestions([], [], 0.5));
        Assert.Empty(FaceDecode.MergeSuggestions([Dir(1, 0)], [0, 1], 0.5));
    }
}
