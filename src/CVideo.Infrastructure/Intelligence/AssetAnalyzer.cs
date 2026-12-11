using CVideo.Core.Matching;
using CVideo.Core.Media;
using CVideo.Infrastructure.Data;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// 端侧识别管道:未分析的照片 → SigLIP2 嵌入 → 零样本中文标签排名
/// → 写 asset_analysis,并把前 3 个标签并入关键词列(进入搜索与智能相簿)。
/// </summary>
public static class AssetAnalyzer
{
    /// <summary>单批分析上限;单张失败跳过不中断。</summary>
    public static int AnalyzeBatch(
        ImageEmbedder embedder,
        TagIndex tags,
        MetadataStore store,
        string photoRoot,
        int limit = 200,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var pending = store.GetUnanalyzedAssets(limit);
        var done = 0;
        foreach (var asset in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Path.Combine(photoRoot, asset.Id);
            if (!File.Exists(file))
            {
                continue;
            }

            try
            {
                var embedding = embedder.Embed(File.ReadAllBytes(file));
                var matches = tags.Rank(embedding, max: 5)
                    .Where(m => m.Similarity >= 0.18)
                    .ToList();
                store.SaveAnalysis(asset.Id, matches.Select(m => (m.Tag.Id, m.Similarity)).ToList());

                // 前 3 个标签标题并入关键词(去重,逗号分隔列),检索与智能相簿即可命中。
                var keywords = store.GetKeywords(asset.Id).ToList();
                foreach (var tag in matches.Take(3).Select(m => m.Tag.Title))
                {
                    if (!keywords.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    {
                        keywords.Add(tag);
                    }
                }

                store.SetKeywords(asset.Id, keywords);
                done++;
                progress?.Report(done);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // 解码失败的单张留待下次;不炸整批。
            }
        }

        return done;
    }
}
