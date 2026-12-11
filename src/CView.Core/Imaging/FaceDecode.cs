namespace CVideo.Core.Imaging;

/// <summary>一张人脸:框与五点(原图坐标),检测置信度。</summary>
public sealed record FaceBox(
    float X, float Y, float W, float H, float Score,
    IReadOnlyList<(float X, float Y)> Landmarks);

/// <summary>
/// YuNet 人脸检测输出解码(纯逻辑,离线可测)。
/// 对齐 OpenCV FaceDetectorYN(4.x)语义:
///   · 输入按右下零填充到 32 倍数,strides 8/16/32 各一格一锚;
///   · 12 输出 cls_{s}/obj_{s}/bbox_{s}/kps_{s}(2023mar 导出):bbox 是 (dx,dy,exp) 型,
///     cx=(列+dx)×stride,w=exp(dw)×stride;五点同式;分=√(cls×obj);
///   · 3 输出 loc/conf/iou(旧 libfacedetection 导出):RetinaFace 距离式,
///     min_sizes {10,16,24}/{32,48}/{64,96,128},方差 0.1/0.2,分=conf 通道 1。
/// 解码后 IoU 0.3 NMS,保留 topK。
/// </summary>
public static class FaceDecode
{
    private const float NmsThreshold = 0.3f;
    private const int TopK = 5000;
    private const float LegacyVariance = 0.1f;
    private static readonly int[][] LegacyMinSizes = [[10, 16, 24], [32, 48], [64, 96, 128]];

    /// <summary>新式 12 输出解码。paddedW/H 为实际推理(含填充)尺寸。</summary>
    public static IReadOnlyList<FaceBox> Decode(
        IReadOnlyDictionary<string, float[]> outputs, int paddedW, int paddedH, float scoreThreshold)
    {
        var boxes = new List<FaceBox>();
        int[] strides = [8, 16, 32];
        foreach (var stride in strides)
        {
            if (!outputs.TryGetValue($"bbox_{stride}", out var bbox)
                || !outputs.TryGetValue($"cls_{stride}", out var cls)
                || !outputs.TryGetValue($"obj_{stride}", out var obj)
                || !outputs.TryGetValue($"kps_{stride}", out var kps))
            {
                continue;
            }

            var cols = paddedW / stride;
            var rows = paddedH / stride;
            var count = Math.Min(rows * cols, Math.Min(cls.Length, bbox.Length / 4));
            for (var idx = 0; idx < count; idx++)
            {
                var score = MathF.Sqrt(
                    Math.Clamp(cls[idx], 0f, 1f) * Math.Clamp(obj.Length > idx ? obj[idx] : 0f, 0f, 1f));
                if (score < scoreThreshold)
                {
                    continue;
                }

                var row = idx / cols;
                var col = idx % cols;
                var cx = (col + bbox[idx * 4 + 0]) * stride;
                var cy = (row + bbox[idx * 4 + 1]) * stride;
                var w = MathF.Exp(Math.Clamp(bbox[idx * 4 + 2], -10f, 10f)) * stride;
                var h = MathF.Exp(Math.Clamp(bbox[idx * 4 + 3], -10f, 10f)) * stride;
                var landmarks = new List<(float, float)>(5);
                for (var n = 0; n < 5; n++)
                {
                    landmarks.Add((
                        (kps[idx * 10 + 2 * n] + col) * stride,
                        (kps[idx * 10 + 2 * n + 1] + row) * stride));
                }

                boxes.Add(new FaceBox(cx - w / 2, cy - h / 2, w, h, score, landmarks));
            }
        }

        return Nms(boxes, scoreThreshold);
    }

    /// <summary>旧式 3 输出(loc/conf/iou)距离式解码;width/height 为模型输入尺寸。</summary>
    public static IReadOnlyList<FaceBox> DecodeLegacy(
        float[] loc, float[] conf, float[] kps, int width, int height, float scoreThreshold)
    {
        var boxes = new List<FaceBox>();
        int[] strides = [8, 16, 32];
        var anchor = 0;
        for (var i = 0; i < strides.Length; i++)
        {
            var stride = strides[i];
            var cols = width / stride;
            var rows = height / stride;
            foreach (var minSize in LegacyMinSizes[i])
            {
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        if (anchor * 2 + 1 >= conf.Length || anchor * 4 + 3 >= loc.Length)
                        {
                            break;
                        }

                        var score = conf[anchor * 2 + 1];
                        if (score >= scoreThreshold)
                        {
                            var acx = (c + 0.5f) * stride;
                            var acy = (r + 0.5f) * stride;
                            var x1 = acx - loc[anchor * 4 + 0] * LegacyVariance * minSize;
                            var y1 = acy - loc[anchor * 4 + 1] * LegacyVariance * minSize;
                            var x2 = acx + loc[anchor * 4 + 2] * LegacyVariance * minSize;
                            var y2 = acy + loc[anchor * 4 + 3] * LegacyVariance * minSize;
                            var landmarks = new List<(float, float)>(5);
                            for (var n = 0; n < 5; n++)
                            {
                                landmarks.Add((
                                    acx + kps[anchor * 10 + 2 * n] * LegacyVariance * minSize,
                                    acy + kps[anchor * 10 + 2 * n + 1] * LegacyVariance * minSize));
                            }

                            boxes.Add(new FaceBox(x1, y1, x2 - x1, y2 - y1, score, landmarks));
                        }

                        anchor++;
                    }
                }
            }
        }

        return Nms(boxes, scoreThreshold);
    }

    /// <summary>IoU 贪心 NMS:按分排序,压掉与保留框交并比超阈的。</summary>
    public static IReadOnlyList<FaceBox> Nms(List<FaceBox> boxes, float scoreThreshold)
    {
        var ordered = boxes
            .Where(b => b.Score >= scoreThreshold && b.W > 0 && b.H > 0)
            .OrderByDescending(b => b.Score)
            .ToList();
        var kept = new List<FaceBox>();
        foreach (var candidate in ordered)
        {
            if (kept.Count >= TopK)
            {
                break;
            }

            if (kept.All(k => IoU(k, candidate) <= NmsThreshold))
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    public static float IoU(FaceBox a, FaceBox b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.W, b.X + b.W);
        var y2 = Math.Min(a.Y + a.H, b.Y + b.H);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = a.W * a.H + b.W * b.H - inter;
        return union <= 0 ? 0 : inter / union;
    }

    /// <summary>余弦相似度(向量已按需归一即同欧氏内积;这里标准余弦)。</summary>
    public static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length && i < b.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * (double)a[i];
            nb += b[i] * (double)b[i];
        }

        return na <= 0 || nb <= 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    /// <summary>
    /// 贪心聚类:每条向量加入第一个代表(簇首)相似度 ≥ 阈值的簇,否则自立新簇。
    /// 返回逐条簇号(0 起,顺序即输入顺序);O(n²),千级人脸秒级。
    /// </summary>
    public static int[] GreedyCluster(IReadOnlyList<float[]> embeddings, double threshold)
    {
        var labels = new int[embeddings.Count];
        var representatives = new List<float[]>();
        for (var i = 0; i < embeddings.Count; i++)
        {
            var hit = -1;
            for (var cluster = 0; cluster < representatives.Count; cluster++)
            {
                if (Cosine(representatives[cluster], embeddings[i]) >= threshold)
                {
                    hit = cluster;
                    break;
                }
            }

            if (hit >= 0)
            {
                labels[i] = hit;
            }
            else
            {
                representatives.Add(embeddings[i]);
                labels[i] = representatives.Count - 1;
            }
        }

        return labels;
    }
    /// <summary>
    /// 合并建议(M53):重聚类后,簇均值向量相似度落在 [阈值-margin, 阈值) 的簇对
    /// 提示「疑似同一人」;≥阈值本就同簇,< 阈值-margin 视为无关。纯逻辑离线可测。
    /// 返回簇对(A<B,均为输入 labels 中的簇号)与相似度,按相似度降序。
    /// </summary>
    public static IReadOnlyList<(int ClusterA, int ClusterB, double Similarity)> MergeSuggestions(
        IReadOnlyList<float[]> embeddings, int[] labels, double threshold, double margin = 0.08)
    {
        if (embeddings.Count != labels.Length || embeddings.Count == 0)
        {
            return [];
        }

        // 簇均值向量(分量和再归一;全零簇跳过)。
        var sums = new Dictionary<int, float[]>();
        var counts = new Dictionary<int, int>();
        for (var i = 0; i < embeddings.Count; i++)
        {
            var cluster = labels[i];
            if (!sums.TryGetValue(cluster, out var sum))
            {
                sums[cluster] = sum = new float[embeddings[i].Length];
                counts[cluster] = 0;
            }

            for (var j = 0; j < sum.Length && j < embeddings[i].Length; j++)
            {
                sum[j] += embeddings[i][j];
            }

            counts[cluster]++;
        }

        var representatives = new Dictionary<int, float[]>();
        foreach (var (cluster, sum) in sums)
        {
            var norm = Math.Sqrt(sum.Select(x => (double)x).Sum(x => x * x));
            representatives[cluster] = norm < 1e-9
                ? sum
                : sum.Select(x => (float)(x / norm)).ToArray();
        }

        var ordered = representatives.Keys.OrderBy(k => k).ToList();
        var floor = threshold - margin;
        var result = new List<(int, int, double)>();
        for (var a = 0; a < ordered.Count; a++)
        {
            for (var b = a + 1; b < ordered.Count; b++)
            {
                var similarity = Cosine(representatives[ordered[a]], representatives[ordered[b]]);
                if (similarity >= floor && similarity < threshold)
                {
                    result.Add((ordered[a], ordered[b], similarity));
                }
            }
        }

        return result.OrderByDescending(r => r.Item3).ToList();
    }

}
