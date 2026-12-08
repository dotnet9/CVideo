using CView.Shell.Theming;
using TKCode.Arc;
using Xunit;

namespace CView.Shell.Tests.Theming;

/// <summary>外观取值词表:设置文件/产品配置里的文本 ⇄ Arc 外观枚举,只认 light / dark 两种。</summary>
public sealed class ShellAppearanceTests
{
    [Theory]
    [InlineData("dark", "dark")]
    [InlineData("DARK ", "dark")]
    [InlineData("Light", "light")]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData("system", null)]
    [InlineData(null, null)]
    public void Normalize_AcceptsOnlyLightAndDark(string? text, string? expected)
    {
        Assert.Equal(expected, ShellAppearance.Normalize(text));
    }

    [Theory]
    [InlineData("dark", ArcAppearance.Dark)]
    [InlineData("light", ArcAppearance.Light)]
    [InlineData("blue", ArcAppearance.Light)]
    [InlineData(null, ArcAppearance.Light)]
    public void Parse_UnrecognizedFallsBackToLight(string? text, ArcAppearance expected)
    {
        Assert.Equal(expected, ShellAppearance.Parse(text));
    }

    [Theory]
    [InlineData(true, "dark")]
    [InlineData(false, "light")]
    public void Name_RoundTripsWithParse(bool isDark, string expected)
    {
        Assert.Equal(expected, ShellAppearance.Name(isDark));
    }
}
