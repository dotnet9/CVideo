namespace CVideo.Core.Imaging;

/// <summary>
/// 五点相似变换对齐(纯逻辑,离线可测):把检测出的五个关键点
/// 仿射缩放旋转到 ArcFace 标准模板,得到 112×112 识别输入。
/// 解法 = Umeyama 相似变换(允许各向同性缩放,不允许镜像)。
/// </summary>
public static class FaceAlign
{
    /// <summary>ArcFace/insightface 112×112 参考五点(左眼/右眼/鼻/左嘴角/右嘴角)。</summary>
    public static readonly (float X, float Y)[] Reference =
    [
        (38.2946f, 51.6963f),
        (73.5318f, 51.5014f),
        (56.0252f, 71.7366f),
        (45.0227f, 92.3655f),
        (65.8047f, 92.2041f),
    ];

    /// <summary>对齐后边长。</summary>
    public const int AlignedSize = 112;

    /// <summary>
    /// 求 src → dst 的相似变换:dst = [a -b; b a]·src + (tx,ty)。
    /// 返回 (A, B, Tx, Ty);点数不足两个返回 null。
    /// </summary>
    public static (float A, float B, float Tx, float Ty)? SimilarityTransform(
        IReadOnlyList<(float X, float Y)> src, IReadOnlyList<(float X, float Y)> dst)
    {
        if (src.Count < 2 || dst.Count < 2)
        {
            return null;
        }

        var n = Math.Min(src.Count, dst.Count);
        double meanSx = 0, meanSy = 0, meanDx = 0, meanDy = 0;
        for (var i = 0; i < n; i++)
        {
            meanSx += src[i].X;
            meanSy += src[i].Y;
            meanDx += dst[i].X;
            meanDy += dst[i].Y;
        }

        meanSx /= n; meanSy /= n; meanDx /= n; meanDy /= n;

        // 最小二乘闭式(2D Umeyama,镜像被 [[a,-b],[b,a]] 形式天然排除):
        //   a = Σ(sx·dx + sy·dy) / Σ(sx² + sy²)
        //   b = Σ(sy·dx - sx·dy) / Σ(sx² + sy²)
        double variance = 0, numA = 0, numB = 0;
        for (var i = 0; i < n; i++)
        {
            var sx = src[i].X - meanSx;
            var sy = src[i].Y - meanSy;
            var dx = dst[i].X - meanDx;
            var dy = dst[i].Y - meanDy;
            variance += sx * sx + sy * sy;
            numA += sx * dx + sy * dy;
            numB += sx * dy - sy * dx;
        }

        if (variance <= 1e-12)
        {
            return null;
        }

        var a = numA / variance;
        var b = numB / variance;

        // 平移:t = mean_d - R·mean_s。
        var tx = meanDx - (a * meanSx - b * meanSy);
        var ty = meanDy - (b * meanSx + a * meanSy);
        return ((float)a, (float)b, (float)tx, (float)ty);
    }

    /// <summary>检测五点 → 112×112 模板五点的变换;失败(点太少/退化)返回 null。</summary>
    public static (float A, float B, float Tx, float Ty)? TransformFor(IReadOnlyList<(float X, float Y)> landmarks) =>
        SimilarityTransform(landmarks, Reference);

    /// <summary>应用变换到一点(对齐空间坐标)。</summary>
    public static (float X, float Y) Apply((float A, float B, float Tx, float Ty) t, (float X, float Y) point) =>
        (t.A * point.X - t.B * point.Y + t.Tx, t.B * point.X + t.A * point.Y + t.Ty);
}
