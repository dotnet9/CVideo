using CVideo.Core.Imaging;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// dHash 语义:9×8 灰度逐行水平比较,左&gt;右置位;平坦图全 0,
/// 行内反转(左&lt;右)全 1,两者距离 64。汉明距离按异或置位数计数。
/// </summary>
public sealed class PerceptualHashTests
{
    private static byte[] FlatGray(byte value = 128) => Enumerable.Repeat(value, 9 * 8).ToArray();

    private static byte[] RampGray() // 每行从亮到暗:所有比较左>右 → 全 1 位。
        => Enumerable.Range(0, 8).SelectMany(y => Enumerable.Range(0, 9).Select(x => (byte)(200 - x))).ToArray();

    [Fact]
    public void FlatImage_HashIsZero()
    {
        Assert.Equal(0ul, PerceptualHash.DHash64(FlatGray()));
    }

    [Fact]
    public void HorizontalRamp_AllBitsSet()
    {
        Assert.Equal(ulong.MaxValue, PerceptualHash.DHash64(RampGray()));
    }

    [Fact]
    public void RowReversal_MaxHammingDistance()
    {
        // 平面图反转还是自身(距离 0);亮→暗斜坡反转后每位比较结果都翻转 → 距离 64。
        var forward = PerceptualHash.DHash64(RampGray());
        var reversed = PerceptualHash.DHash64(RampGray().Reverse().ToArray());
        Assert.Equal(64, PerceptualHash.HammingDistance(forward, reversed));
    }

    [Theory]
    [InlineData(0ul, 0ul, 0)]
    [InlineData(0x0Ful, 0xF0ul, 8)]
    [InlineData(ulong.MaxValue, 0ul, 64)]
    public void HammingDistance_CountsDifferingBits(ulong a, ulong b, int expected)
    {
        Assert.Equal(expected, PerceptualHash.HammingDistance(a, b));
    }

    [Fact]
    public void SingleBitFlip_DistanceOne()
    {
        var gray = RampGray();
        var baseline = PerceptualHash.DHash64(gray);
        // 中间像素抬亮翻转一位比较结果。
        gray[4 * 9 + 4] = 255;
        var flipped = PerceptualHash.DHash64(gray);
        Assert.Equal(1, PerceptualHash.HammingDistance(baseline, flipped));
    }

    [Fact]
    public void WrongDimensions_Throws()
    {
        Assert.Throws<ArgumentException>(() => PerceptualHash.DHash64(new byte[64], width: 8, height: 8));
    }
}
