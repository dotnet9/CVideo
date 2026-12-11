namespace CVideo.Core.Imaging;

/// <summary>
/// 照片基调参数(纯逻辑,离线可测):亮度/对比度/饱和度/色温,范围都压在 -1..1。
/// 汇成一张 4×5 颜色矩阵(Skia CreateColorMatrix 语义,行乘列)。
/// </summary>
public readonly record struct Adjustments(
    float Brightness = 0f,
    float Contrast = 0f,
    float Saturation = 0f,
    float Temperature = 0f)
{
    public bool IsIdentity => Brightness == 0 && Contrast == 0 && Saturation == 0 && Temperature == 0;

    /// <summary>
    /// 4×5 矩阵:亮度=平移,对比度=斜率绕 0.5,饱和度=去色再按量混回,
    /// 色温=暖(R↑B↓)冷(R↓B↑),偏移走 alpha 列。
    /// </summary>
    public float[] ToColorMatrix()
    {
        var b = Math.Clamp(Brightness, -1f, 1f) * 0.25f;   // 平移量(255 制约 ±64)
        var c = Math.Clamp(Contrast, -1f, 1f);
        var slope = 1f + c;                                 // 对比度绕 0.5 缩放
        var intercept = 0.5f - slope * 0.5f + b;

        var s = Math.Clamp(Saturation, -1f, 1f);
        var scaleR = 1f + s * 0.5f;                         // 饱和:各通道增益(负值压灰)
        var scaleG = 1f + s * 0.5f;
        var scaleB = 1f + s * 0.5f;
        var gray = -s * 0.5f / 3f;                          // 混回灰度分量

        var warm = Math.Clamp(Temperature, -1f, 1f) * 0.1f; // 暖 +0.1R −0.1B,冷反向
        var m = new float[20];
        m[0] = scaleR + warm;
        m[1] = gray;
        m[2] = gray;
        m[4] = intercept * 0.5f + warm * 0.5f;
        m[5] = gray;
        m[6] = scaleG;
        m[7] = gray;
        m[9] = intercept * 0.5f;
        m[10] = gray - warm;
        m[11] = gray;
        m[12] = scaleB - warm;
        m[14] = intercept * 0.5f - warm * 0.5f;
        m[15] = 0f;
        m[16] = 0f;
        m[17] = 0f;
        m[18] = 1f;
        m[19] = 0f;
        return m;
    }
}

/// <summary>
/// 曲线:控制点 → 256 级单调 LUT(分段线性,端点锁定 0/255)。
/// 点按 X 升序;至少一个点,不锁端点时自动补 (0,0)/(255,255)。
/// </summary>
public readonly record struct CurvePoints(IReadOnlyList<(float X, float Y)> Points)
{
    public byte[] ToLut()
    {
        var lut = new byte[256];
        if (Points.Count == 0)
        {
            for (var i = 0; i < 256; i++)
            {
                lut[i] = (byte)i;
            }

            return lut;
        }

        var ordered = Points
            .Select(p => (X: Math.Clamp(p.X, 0f, 255f), Y: Math.Clamp(p.Y, 0f, 255f)))
            .OrderBy(p => p.X)
            .ToList();

        // 端点锁定:首尾不含 0/255 时补默认点,曲线始终全幅有效。
        if (ordered[0].X > 0f)
        {
            ordered.Insert(0, (0f, 0f));
        }

        if (ordered[^1].X < 255f)
        {
            ordered.Add((255f, 255f));
        }

        for (var i = 0; i < 256; i++)
        {
            // 找到 i 所处分段,线性插值;平台段(重复 X)取该段最后一个 Y。
            var segment = 0;
            while (segment < ordered.Count - 2 && ordered[segment + 1].X < i)
            {
                segment++;
            }

            var (x0, y0) = ordered[segment];
            var (x1, y1) = ordered[segment + 1];
            var t = x1 > x0 ? (i - x0) / (x1 - x0) : 1f;
            lut[i] = (byte)MathF.Round(y0 + t * (y1 - y0));
        }

        return lut;
    }

    /// <summary>常用预设:提亮中间调(影调 S 曲线一键)。</summary>
    public static CurvePoints Lift(float amount) => new(
    [
        (64f, Math.Clamp(64f + amount * 48f, 0f, 255f)),
        (128f, Math.Clamp(128f + amount * 32f, 0f, 255f)),
        (192f, Math.Clamp(192f + amount * 16f, 0f, 255f)),
    ]);
}
