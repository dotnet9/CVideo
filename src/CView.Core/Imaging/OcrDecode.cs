namespace CVideo.Core.Imaging;

/// <summary>一行识别结果:文本 + 平均置信度 + 原图上的外接矩形。</summary>
public sealed record OcrLine(string Text, double Confidence, int X, int Y, int Width, int Height);

/// <summary>
/// OCR 解码纯逻辑:CTC 贪心解码(PP-OCR rec 输出)与 DBNet 概率图连通域取框(det 输出)。
/// 不依赖 ONNX 与 Skia,合成数据即可全量测试。
/// </summary>
public static class OcrDecode
{
    /// <summary>
    /// CTC 贪心解码:逐帧取最大类,类 0 是空白,相邻同类合并,
    /// 类 1..N 对应字典第 i-1 字,类 N+1 是空格;置信度取各帧最大概率的均值。
    /// </summary>
    public static OcrLine CtcGreedyDecode(float[][] frameLogits, IReadOnlyList<char> dict)
    {
        var classes = frameLogits[0].Length;
        if (classes != dict.Count + 2)
        {
            throw new ArgumentException($"类别数 {classes} 与字典(含空白+空格 {dict.Count + 2})不匹配。");
        }

        var text = new System.Text.StringBuilder();
        double confidenceSum = 0;
        int previous = 0;
        foreach (var logits in frameLogits)
        {
            var best = 0;
            var bestValue = float.NegativeInfinity;
            for (var c = 0; c < logits.Length; c++)
            {
                if (logits[c] > bestValue)
                {
                    bestValue = logits[c];
                    best = c;
                }
            }

            // 标准 softmax 概率:exp(v-max)/sum(exp(v-max))。
            var max = logits.Max();
            var expSum = 0f;
            foreach (var v in logits)
            {
                expSum += MathF.Exp(v - max);
            }

            var probability = MathF.Exp(bestValue - max) / expSum;

            if (best != 0 && best != previous)
            {
                text.Append(best <= dict.Count ? dict[best - 1] : ' ');
                confidenceSum += probability;
            }

            previous = best;
        }

        var confidentFrames = text.Length == 0 ? 1 : text.Length;
        return new OcrLine(text.ToString(), confidenceSum / confidentFrames, 0, 0, 0, 0);
    }

    /// <summary>
    /// DBNet 后处理:概率图按阈值二值化,连通域取外接矩形,
    /// 按「面积/周长」外扩近似 unclip,过滤过小框;返回图内坐标。
    /// </summary>
    public static List<(int X, int Y, int W, int H)> DbBoxes(
        float[] probMap, int width, int height,
        double threshold = 0.3, int minArea = 24)
    {
        var visited = new bool[width * height];
        var boxes = new List<(int X, int Y, int W, int H)>();
        var stack = new Stack<int>();

        for (var start = 0; start < width * height; start++)
        {
            if (visited[start] || probMap[start] < threshold)
            {
                continue;
            }

            // 洪泛填色取外接矩形。
            int minX = width, minY = height, maxX = 0, maxY = 0;
            long area = 0;
            visited[start] = true;
            stack.Clear();
            stack.Push(start);
            while (stack.Count > 0)
            {
                var index = stack.Pop();
                var x = index % width;
                var y = index / width;
                area++;
                if (x < minX)
                {
                    minX = x;
                }

                if (x > maxX)
                {
                    maxX = x;
                }

                if (y < minY)
                {
                    minY = y;
                }

                if (y > maxY)
                {
                    maxY = y;
                }

                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    var nx = x + dx;
                    var ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                    {
                        continue;
                    }

                    var neighbor = ny * width + nx;
                    if (!visited[neighbor] && probMap[neighbor] >= threshold)
                    {
                        visited[neighbor] = true;
                        stack.Push(neighbor);
                    }
                }
            }

            var w = maxX - minX + 1;
            var h = maxY - minY + 1;
            if (w * h < minArea)
            {
                continue;
            }

            // unclip:按周长比例外扩,窄行(文字行)扩得多些。
            var perimeter = 2 * (w + h);
            var expand = (int)Math.Clamp(area * 2 / perimeter, 2, 12);
            var x0 = Math.Max(0, minX - expand);
            var y0 = Math.Max(0, minY - expand);
            var x1 = Math.Min(width - 1, maxX + expand);
            var y1 = Math.Min(height - 1, maxY + expand);
            boxes.Add((x0, y0, x1 - x0 + 1, y1 - y0 + 1));
        }

        // 自上而下排序(阅读顺序)。
        return boxes.OrderBy(b => b.Y).ThenBy(b => b.X).ToList();
    }
}
