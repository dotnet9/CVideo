namespace CVideo.Core.Imaging;

/// <summary>
/// 差异哈希(dHash):相邻像素亮度比较生成 64 位指纹,
/// 对缩放、轻微调色稳健,用于重复项与相似照片体检。
/// </summary>
public static class PerceptualHash
{
    /// <summary>对 9×8 灰度图计算 64 位差异哈希;输入布局按行优先。</summary>
    public static ulong DHash64(ReadOnlySpan<byte> gray, int width = 9, int height = 8)
    {
        if (width != 9 || height != 8)
        {
            throw new ArgumentException("dHash 需要 9×8 灰度输入,先在外层完成缩放与灰度化。");
        }

        ulong hash = 0;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width - 1; x++)
            {
                hash <<= 1;
                hash |= gray[row + x] > gray[row + x + 1] ? 1ul : 0ul;
            }
        }

        return hash;
    }

    /// <summary>汉明距离:不同的位数;经验上 ≤ 8 可视为相似图。</summary>
    public static int HammingDistance(ulong a, ulong b)
    {
        var d = a ^ b;
        var count = 0;
        while (d != 0)
        {
            d &= d - 1;
            count++;
        }

        return count;
    }
}
