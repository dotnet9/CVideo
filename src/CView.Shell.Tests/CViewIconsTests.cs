using AwAUI.Svg;
using CView.Shell.Icons;
using Xunit;

namespace CView.Shell.Tests;

/// <summary>图标集:键取值与未知名容错(导航图标名来自产品配置,必须回落不抛)。</summary>
public sealed class CViewIconsTests
{
    [Theory]
    [InlineData("play")]
    [InlineData("pause")]
    [InlineData("volume-2")]
    [InlineData("skip-forward")]
    [InlineData("clapperboard")]
    [InlineData("tv")]
    public void Get_KnownKey_ParsesDocument(string key)
    {
        Assert.IsType<SvgDocument>(CViewIcons.Get(key));
    }

    [Fact]
    public void Get_UnknownKey_FallsBackToFilm()
    {
        Assert.Same(CViewIcons.Get("film"), CViewIcons.Get("no-such-icon"));
    }

    [Fact]
    public void Get_CachesPerKey()
    {
        Assert.Same(CViewIcons.Get("play"), CViewIcons.Get("play"));
    }

    [Theory]
    [InlineData("Play")]
    [InlineData("Sparkles")]
    [InlineData("MonitorPlay")]
    public void PascalCase_Properties_Available(string name)
    {
        var document = typeof(CViewIcons).GetProperty(name)?.GetValue(null);
        Assert.IsType<SvgDocument>(document);
    }
}
