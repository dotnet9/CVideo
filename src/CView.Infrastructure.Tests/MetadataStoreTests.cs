using CVideo.Core.Media;
using CVideo.Infrastructure.Data;

using Xunit;

namespace CVideo.Infrastructure.Tests;

/// <summary>
/// 元数据库语义:建表幂等(重复 Initialize 不炸)、资产往返含 EXIF 提纯列、
/// 冲突更新 COALESCE 保护已有指纹与相机字段、软删除/恢复、评分旗标收藏关键词写读一致。
/// </summary>
public sealed class MetadataStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cvideo-store-tests", Guid.NewGuid().ToString("N"));
    private readonly MetadataStore _store;

    public MetadataStoreTests()
    {
        Directory.CreateDirectory(_root);
        var gallery = new GalleryDatabase(_root);
        _store = new MetadataStore(gallery);
        _store.Initialize();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private AssetRecord MakeAsset(string id, int rating = 0, string? camera = null) => new(
        id, id, CapturedAt: 1_000, AddedAt: 1_000, PixelWidth: 100, PixelHeight: 80,
        FileSize: 1_234, AssetKind.Image, IsDeleted: false,
        Rating: rating, Camera: camera);

    [Fact]
    public void Initialize_Twice_IsIdempotent()
    {
        _store.Initialize();
        _store.Initialize();
        Assert.Equal(0, _store.CountVisibleAssets());
    }

    [Fact]
    public void UpsertAndQuery_RoundTripsExifColumns()
    {
        // 评分/旗标/收藏是用户态,Upsert 不写(重扫不得覆盖),走 Set* 管线;EXIF 列随 Upsert 落库。
        _store.UpsertAssets([MakeAsset("a.jpg", camera: "Canon EOS R6")]);
        _store.SetRatings(["a.jpg"], 4);

        var page = _store.QueryPage(0, 10);
        var asset = Assert.Single(page);
        Assert.Equal("a.jpg", asset.Id);
        Assert.Equal(4, asset.Rating);
        Assert.Equal("Canon EOS R6", asset.Camera);
        Assert.Equal(AssetKind.Image, asset.Kind);
    }

    [Fact]
    public void UpsertConflict_CoalesceKeepsExistingFingerprints()
    {
        _store.UpsertAssets([MakeAsset("a.jpg", camera: "Canon EOS R6")]);
        // 重扫:EXIF 解不出(空值)时不得抹掉库里已有字段。
        _store.UpsertAssets([MakeAsset("a.jpg")]);

        var asset = Assert.Single(_store.QueryPage(0, 10));
        Assert.Equal("Canon EOS R6", asset.Camera);
    }

    [Fact]
    public void SoftDelete_HidesAndRestores()
    {
        _store.UpsertAssets([MakeAsset("a.jpg"), MakeAsset("b.jpg")]);

        _store.MarkDeleted(["a.jpg"]);
        Assert.Equal(1, _store.CountVisibleAssets());
        Assert.Single(_store.QueryPage(0, 10), a => a.Id == "b.jpg");

        _store.RestoreDeleted(["a.jpg"]);
        Assert.Equal(2, _store.CountVisibleAssets());
    }

    [Fact]
    public void StateWriters_RoundTrip()
    {
        _store.UpsertAssets([MakeAsset("a.jpg")]);

        _store.SetRatings(["a.jpg"], 5);
        _store.SetFlags(["a.jpg"], 1);
        _store.SetFavorite("a.jpg", true);
        _store.SetKeywords("a.jpg", ["海边", "日落"]);

        var asset = Assert.Single(_store.QueryPage(0, 10));
        Assert.Equal(5, asset.Rating);
        Assert.Equal(1, asset.Flag);
        Assert.True(asset.Favorite);
        Assert.Equal(["海边", "日落"], _store.GetKeywords("a.jpg"));
    }

    [Fact]
    public void RatingFilter_QueryPushdown()
    {
        _store.UpsertAssets([MakeAsset("a.jpg"), MakeAsset("b.jpg")]);
        _store.SetRatings(["a.jpg"], 2);
        _store.SetRatings(["b.jpg"], 4);

        var highOnly = _store.QueryPage(new AssetQuery(Offset: 0, Limit: 10, RatingMin: 3));
        Assert.Single(highOnly);
        Assert.Equal("b.jpg", highOnly[0].Id);
    }

    [Fact]
    public void Hidden_ExcludedByDefault_FindableViaHiddenQuery()
    {
        _store.UpsertAssets([MakeAsset("a.jpg"), MakeAsset("b.jpg")]);

        _store.SetHidden(["a.jpg"], hidden: true);

        // 默认浏览(可见计数/分页)不含隐藏张;记录带 IsHidden 标记。
        Assert.Equal(1, _store.CountVisibleAssets());
        var page = _store.QueryPage(0, 10);
        var remaining = Assert.Single(page);
        Assert.Equal("b.jpg", remaining.Id);

        // 「已隐藏」筛选找回;取消隐藏恢复默认可见。
        var hiddenOnly = _store.QueryPage(new AssetQuery(Offset: 0, Limit: 10, Hidden: true));
        var hidden = Assert.Single(hiddenOnly);
        Assert.Equal("a.jpg", hidden.Id);
        Assert.True(hidden.IsHidden);

        _store.SetHidden(["a.jpg"], hidden: false);
        Assert.Equal(2, _store.CountVisibleAssets());
        Assert.False(_store.QueryPage(0, 10).Single(a => a.Id == "a.jpg").IsHidden);
    }

    [Fact]
    public void UpsertConflict_PreservesHiddenFlag()
    {
        _store.UpsertAssets([MakeAsset("a.jpg")]);
        _store.SetHidden(["a.jpg"], hidden: true);

        // 重扫刷新资产行时不得把隐藏状态抹掉(重扫 COALESCE 语义)。
        _store.UpsertAssets([MakeAsset("a.jpg")]);

        Assert.Equal(0, _store.CountVisibleAssets());
        Assert.Single(_store.QueryPage(new AssetQuery(Offset: 0, Limit: 10, Hidden: true)));
    }
}
