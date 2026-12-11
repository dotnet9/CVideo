namespace CVideo.Core.Imaging;

/// <summary>单个色彩通道的分通道调整量:色相偏移(-1..1 = ∓30°)、饱和度、明度(-1..1)。值类型:default 即全零。</summary>
public readonly record struct HslChannelShift(float Hue = 0f, float Saturation = 0f, float Lightness = 0f)
{
    public bool IsIdentity => Hue == 0f && Saturation == 0f && Lightness == 0f;
}

/// <summary>
/// HSL 八色分通道混合器(对标差距清单「HSL 分通道」):红/橙/黄/绿/青/蓝/紫/品红八通道,
/// 每通道独立色相/饱和度/明度。像素按色相在色环上就近插值相邻两通道(平滑过渡,
/// 与 Lightroom 色彩混合器同思路);纯算法零依赖,离线可测。
/// </summary>
public sealed record HslMixer(
    HslChannelShift Red = default,
    HslChannelShift Orange = default,
    HslChannelShift Yellow = default,
    HslChannelShift Green = default,
    HslChannelShift Aqua = default,
    HslChannelShift Blue = default,
    HslChannelShift Purple = default,
    HslChannelShift Magenta = default)
{
    /// <summary>八通道中心色相(度)与默认半宽:相邻通道中心间隔不小于 40°,半宽取间隔一半实现无缝覆盖。</summary>
    public static readonly (string Name, float Center)[] Centers =
    [
        ("红", 0f), ("橙", 30f), ("黄", 60f), ("绿", 120f),
        ("青", 180f), ("蓝", 240f), ("紫", 275f), ("品红", 315f),
    ];

    public bool IsIdentity =>
        Red.IsIdentity && Orange.IsIdentity && Yellow.IsIdentity && Green.IsIdentity &&
        Aqua.IsIdentity && Blue.IsIdentity && Purple.IsIdentity && Magenta.IsIdentity;

    /// <summary>按索引取通道(0..7 对应 Centers 顺序)。</summary>
    public HslChannelShift Channel(int index) => index switch
    {
        0 => Red, 1 => Orange, 2 => Yellow, 3 => Green,
        4 => Aqua, 5 => Blue, 6 => Purple, _ => Magenta,
    };

    /// <summary>
    /// 应用到单个像素(RGB 0..255)。色相偏移全量 = 相邻两通道权重插值 ∑(hue_i·30°);
    /// 饱和/明度按 (1+shift) 缩放后钳制。快路径:IsIdentity 或灰度(饱和 0)原样返回。
    /// </summary>
    public (byte R, byte G, byte B) ApplyPixel(byte r, byte g, byte b)
    {
        if (IsIdentity)
        {
            return (r, g, b);
        }

        RgbToHsl(r / 255f, g / 255f, b / 255f, out var h, out var s, out var l);
        if (s <= 0.0005f)
        {
            // 灰度无色相:只吃各通道明度的最大权重近似(取全部均权会抖动,灰度直接原样)。
            return (r, g, b);
        }

        var hueDeg = h * 360f;
        var (i0, i1, weight) = NeighborWeights(hueDeg);
        var shift0 = Channel(i0);
        var shift1 = Channel(i1);
        var hueShift = (shift0.Hue * (1 - weight) + shift1.Hue * weight) * 30f;
        var satShift = shift0.Saturation * (1 - weight) + shift1.Saturation * weight;
        var lumShift = shift0.Lightness * (1 - weight) + shift1.Lightness * weight;

        var hue = (hueDeg + hueShift + 360f) % 360f / 360f;
        var sat = Math.Clamp(s * (1f + satShift), 0f, 1f);
        var lum = Math.Clamp(l * (1f + lumShift), 0f, 1f);

        HslToRgb(hue, sat, lum, out var nr, out var ng, out var nb);
        return ((byte)MathF.Round(nr * 255), (byte)MathF.Round(ng * 255), (byte)MathF.Round(nb * 255));
    }

    /// <summary>
    /// 色环邻居插权:返回(通道 A, 通道 B, 落在 B 上的比例 0..1)。
    /// 找像素色相所在的两中心夹角区间,线性归一。
    /// </summary>
    public static (int A, int B, float Weight) NeighborWeights(float hueDeg)
    {
        var n = Centers.Length;
        var h = ((hueDeg % 360f) + 360f) % 360f;
        for (var i = 0; i < n; i++)
        {
            var a = Centers[i].Center;
            var b = Centers[(i + 1) % n].Center;
            var span = ((b - a) + 360f) % 360f;
            var offset = ((h - a) + 360f) % 360f;
            if (offset <= span)
            {
                var next = (i + 1) % n;
                return span <= 0.0001f ? (i, next, 0f) : (i, next, offset / span);
            }
        }

        return (0, 1, 0f); // 不可达:h 已归一化。
    }

    /// <summary>RGB(0..1) → HSL(h 0..1, s 0..1, l 0..1)。标准公式。</summary>
    public static void RgbToHsl(float r, float g, float b, out float h, out float s, out float l)
    {
        var max = MathF.Max(r, MathF.Max(g, b));
        var min = MathF.Min(r, MathF.Min(g, b));
        var delta = max - min;
        l = (max + min) / 2f;
        if (delta <= 0.000001f)
        {
            h = 0f;
            s = 0f;
            return;
        }

        s = delta / (1f - MathF.Abs(2f * l - 1f));
        if (s > 1f)
        {
            s = 1f;
        }

        h = max switch
        {
            _ when max == r => ((g - b) / delta) % 6f,
            _ when max == g => (b - r) / delta + 2f,
            _ => (r - g) / delta + 4f,
        };
        h *= 60f;
        if (h < 0f)
        {
            h += 360f;
        }

        h /= 360f;
    }

    /// <summary>HSL(0..1) → RGB(0..1)。标准公式。</summary>
    public static void HslToRgb(float h, float s, float l, out float r, out float g, out float b)
    {
        if (s <= 0.000001f)
        {
            r = g = b = l;
            return;
        }

        var q = l < 0.5f ? l * (1f + s) : l + s - l * s;
        var p = 2f * l - q;
        r = HueToRgb(p, q, h + 1f / 3f);
        g = HueToRgb(p, q, h);
        b = HueToRgb(p, q, h - 1f / 3f);
    }

    private static float HueToRgb(float p, float q, float t)
    {
        var tt = ((t % 1f) + 1f) % 1f;
        if (tt < 1f / 6f)
        {
            return p + (q - p) * 6f * tt;
        }

        if (tt < 1f / 2f)
        {
            return q;
        }

        if (tt < 2f / 3f)
        {
            return p + (q - p) * (2f / 3f - tt) * 6f;
        }

        return p;
    }
}
