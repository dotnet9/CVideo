namespace CVideo.Core.Imaging;

/// <summary>一个检出物体:原图坐标框 + 类别与置信度。</summary>
public sealed record YoloDetection(
    float X, float Y, float W, float H, int ClassId, string Class, float Score);

/// <summary>
/// YOLOv8/v11n 输出解码(纯逻辑,离线可测):
/// ONNX 输出 [1, 4+nc, N](通道在前),前 4 行是 cx/cy/w/h(letterbox 坐标系),
/// 后 nc 行是各类别分数(v8/v11 无 objectness,类别分即置信度)。
/// 解码后按原图坐标还原(letterbox 逆变换)再做 IoU 0.45 NMS。
/// </summary>
public static class YoloDecode
{
    /// <summary>COCO 80 类(YOLO 官方类别序)。</summary>
    public static readonly string[] Coco80 =
    [
        "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat",
        "traffic light", "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat",
        "dog", "horse", "sheep", "cow", "elephant", "bear", "zebra", "giraffe", "backpack",
        "umbrella", "handbag", "tie", "suitcase", "frisbee", "skis", "snowboard", "sports ball",
        "kite", "baseball bat", "baseball glove", "skateboard", "surfboard", "tennis racket",
        "bottle", "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple",
        "sandwich", "orange", "broccoli", "carrot", "hot dog", "pizza", "donut", "cake",
        "chair", "couch", "potted plant", "bed", "dining table", "toilet", "tv", "laptop",
        "mouse", "remote", "keyboard", "cell phone", "microwave", "oven", "toaster", "sink",
        "refrigerator", "book", "clock", "vase", "scissors", "teddy bear", "hair drier",
        "toothbrush",
    ];

    public const float NmsThreshold = 0.45f;

    /// <summary>
    /// letterbox 数学:等比缩进 target×target,余量上下/左右均分,目标边对齐 32 倍数。
    /// 返回缩放比与横向/纵向补边(px,letterbox 坐标系)。
    /// </summary>
    public static (float Scale, int PadX, int PadY, int TargetW, int TargetH) Letterbox(
        int srcW, int srcH, int target = 640)
    {
        var scale = Math.Min((float)target / srcW, (float)target / srcH);
        var drawW = (int)(srcW * scale);
        var drawH = (int)(srcH * scale);
        var targetW = Math.Max(32, (drawW + 31) / 32 * 32);
        var targetH = Math.Max(32, (drawH + 31) / 32 * 32);
        return (scale, (targetW - drawW) / 2, (targetH - drawH) / 2, targetW, targetH);
    }

    /// <summary>
    /// 解码:output 为展平的 [1, C, N](C=4+nc,通道在前)。
    /// letterboxScale/pad 用于把框还原回原图坐标。
    /// </summary>
    public static IReadOnlyList<YoloDetection> Decode(
        float[] output, int channels, int anchors,
        float letterboxScale, int padX, int padY, float scoreThreshold)
    {
        var classCount = channels - 4;
        var boxes = new List<YoloDetection>();
        for (var anchor = 0; anchor < anchors; anchor++)
        {
            var best = -1;
            var bestScore = scoreThreshold;
            for (var classId = 0; classId < classCount; classId++)
            {
                var score = output[(4 + classId) * anchors + anchor];
                if (score > bestScore)
                {
                    bestScore = score;
                    best = classId;
                }
            }

            if (best < 0)
            {
                continue;
            }

            var cx = output[0 * anchors + anchor];
            var cy = output[1 * anchors + anchor];
            var w = output[2 * anchors + anchor];
            var h = output[3 * anchors + anchor];
            if (w <= 0 || h <= 0)
            {
                continue;
            }

            // letterbox 逆变换:去补边、除缩放。
            var x = (cx - w / 2 - padX) / letterboxScale;
            var y = (cy - h / 2 - padY) / letterboxScale;
            boxes.Add(new YoloDetection(
                x, y, w / letterboxScale, h / letterboxScale,
                best, best < Coco80.Length ? Coco80[best] : $"class{best}", bestScore));
        }

        return Nms(boxes);
    }

    /// <summary>IoU 贪心 NMS(按分排序,同类同框重叠即压)。</summary>
    public static IReadOnlyList<YoloDetection> Nms(List<YoloDetection> boxes)
    {
        var kept = new List<YoloDetection>();
        foreach (var candidate in boxes.OrderByDescending(box => box.Score))
        {
            if (kept.All(k => IoU(k, candidate) <= NmsThreshold))
            {
                kept.Add(candidate);
            }
        }

        return kept;
    }

    public static float IoU(YoloDetection a, YoloDetection b)
    {
        var x1 = Math.Max(a.X, b.X);
        var y1 = Math.Max(a.Y, b.Y);
        var x2 = Math.Min(a.X + a.W, b.X + b.W);
        var y2 = Math.Min(a.Y + a.H, b.Y + b.H);
        var inter = Math.Max(0, x2 - x1) * Math.Max(0, y2 - y1);
        var union = a.W * a.H + b.W * b.H - inter;
        return union <= 0 ? 0 : inter / union;
    }
}
