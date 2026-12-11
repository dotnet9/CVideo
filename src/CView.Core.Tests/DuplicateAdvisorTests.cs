using CVideo.Core.Imaging;
using CVideo.Core.Media;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// 保留建议:收藏 &gt; 评分 &gt; 像素+文件 &gt; 先入库;模糊副本剔除(全模糊回退);
/// 排序后 KeepId 恒在首位,其余成员保持原相对顺序。
/// </summary>
public sealed class DuplicateAdvisorTests
{
    private static AssetRecord Make(string id, long addedAt, bool favorite = false, int rating = 0,
        int width = 1000, int height = 800, long size = 1_000_000) => new(
        id, id, CapturedAt: 0, AddedAt: addedAt, PixelWidth: width, PixelHeight: height,
        FileSize: size, AssetKind.Image, IsDeleted: false, Favorite: favorite, Rating: rating);

    [Fact]
    public void Favorite_BeatsEverything()
    {
        var big = Make("big", addedAt: 1, size: 9_999_999);
        var smallFavorite = Make("fav", addedAt: 9, favorite: true, size: 1);

        var (keepId, ordered) = DuplicateAdvisor.PickKeep([big, smallFavorite]);

        Assert.Equal("fav", keepId);
        Assert.Equal(["fav", "big"], ordered);
    }

    [Fact]
    public void Rating_BeatsResolution()
    {
        var plain4K = Make("plain4k", addedAt: 1, width: 3840, height: 2160);
        var starred = Make("starred", addedAt: 9, rating: 5, width: 1000, height: 800);

        var (keepId, _) = DuplicateAdvisor.PickKeep([plain4K, starred]);

        Assert.Equal("starred", keepId);
    }

    [Fact]
    public void ResolutionPlusSize_BreaksRatingTie()
    {
        var large = Make("large", addedAt: 9, width: 4000, height: 3000);
        var small = Make("small", addedAt: 1, width: 800, height: 600, size: 100);

        var (keepId, _) = DuplicateAdvisor.PickKeep([small, large]);

        Assert.Equal("large", keepId);
    }

    [Fact]
    public void FullTie_EarlierAddedAtWins()
    {
        var first = Make("first", addedAt: 1);
        var second = Make("second", addedAt: 2);

        var (keepId, _) = DuplicateAdvisor.PickKeep([second, first]);

        Assert.Equal("first", keepId);
    }

    [Fact]
    public void BlurryCandidates_Excluded_UnlessAllBlurry()
    {
        var sharpSmall = Make("sharp", addedAt: 9, width: 100, height: 100);
        var blurryBig = Make("blurry", addedAt: 1, width: 4000, height: 3000);

        var (keepId, _) = DuplicateAdvisor.PickKeep([blurryBig, sharpSmall], blurryIds: new HashSet<string> { "blurry" });
        Assert.Equal("sharp", keepId);

        var (fallbackKeep, _) = DuplicateAdvisor.PickKeep([blurryBig], blurryIds: new HashSet<string> { "blurry" });
        Assert.Equal("blurry", fallbackKeep); // 全模糊回退:没人可留也得留一张
    }

    [Fact]
    public void EmptyCandidates_Throws()
    {
        Assert.Throws<ArgumentException>(() => DuplicateAdvisor.PickKeep([]));
    }
}
