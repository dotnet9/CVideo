using CVideo.Core.Media;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>扩展名 → 资产类型映射:图片/视频白名单,大小写不敏感,其余 null。</summary>
public sealed class AssetKindTests
{
    [Theory]
    [InlineData(".jpg", AssetKind.Image)]
    [InlineData(".JPEG", AssetKind.Image)]
    [InlineData(".png", AssetKind.Image)]
    [InlineData(".webp", AssetKind.Image)]
    [InlineData(".mp4", AssetKind.Video)]
    [InlineData(".MKV", AssetKind.Video)]
    [InlineData(".webm", AssetKind.Video)]
    public void KnownExtensions_MapToKind(string extension, AssetKind expected)
    {
        Assert.Equal(expected, AssetKindExtensions.FromExtension(extension));
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".pdf")]
    [InlineData("")]
    public void UnsupportedExtensions_ReturnNull(string extension)
    {
        Assert.Null(AssetKindExtensions.FromExtension(extension));
    }
}
