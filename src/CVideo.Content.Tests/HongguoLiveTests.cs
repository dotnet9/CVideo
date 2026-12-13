using CVideo.Content.Hongguo;
using Xunit;
using Xunit.Sdk;

namespace CVideo.Content.Tests;

/// <summary>
/// 红果活体契约:真实跑 ohg search/info/episodes(免登录免 Key,只读不下载)。
/// CVIDEO_HONGGUO_LIVE=1 才执行,CI 与日常单测不依赖外网。
/// </summary>
public sealed class HongguoLiveTests
{
    private static bool LiveEnabled() =>
        Environment.GetEnvironmentVariable("CVIDEO_HONGGUO_LIVE") == "1";

    private static OhgCli CreateCli()
    {
        // 活体测试常从测试 bin 目录跑,定位不到仓库的 Vendor;env 里给显式路径。
        return new OhgCli(
            Environment.GetEnvironmentVariable("CVIDEO_OHG_EXE"),
            Environment.GetEnvironmentVariable("CVIDEO_OHG_FFMPEG_DIR"));
    }

    private static string Truncate(string text, int max = 300)
    {
        var t = text.Replace("\n", "\\n").Replace("\r", string.Empty);
        return t.Length <= max ? t : t[..max];
    }

    [Fact]
    public async Task OhgCli_SearchAndEpisodes_ReturnRealContract()
    {
        if (!LiveEnabled())
        {
            throw SkipException.ForSkip("CVIDEO_HONGGUO_LIVE 未开启(需真实 ohg.exe 与外网)。");
        }

        var cli = CreateCli();
        if (!cli.IsAvailable())
        {
            throw SkipException.ForSkip("ohg.exe 未定位到(Vendor/ohg 或 PATH)。");
        }

        var search = await cli.RunAsync("search 卿本红尘却相宜 --json");
        Assert.True(search.Ok, $"search 失败:{search.Stderr}");
        var series = HongguoJson.ParseSeriesList(search.Stdout);
        Assert.True(series.Count > 0,
            $"search 解析为 0 条。stdout 前 300 字:{Truncate(search.Stdout)} stderr 前 200 字:{Truncate(search.Stderr)}");
        Assert.All(series, s => Assert.False(string.IsNullOrWhiteSpace(s.Id)));
        // 搜索混着合集卡片(EpisodeCount=0),真剧至少有一部。
        var realSeries = series.Where(s => s.EpisodeCount > 0).ToList();
        Assert.True(realSeries.Count > 0,
            $"search {series.Count} 条全无分集。原始 stdout 前 500 字:{Truncate(search.Stdout, 500)}");

        var first = realSeries[0];
        var episodes = await cli.RunAsync($"episodes {first.Id} --json");
        Assert.True(episodes.Ok, $"episodes 失败:{episodes.Stderr}");
        var list = HongguoJson.ParseEpisodes(episodes.Stdout);
        Assert.True(list.Count > 0);
        Assert.All(list, e => Assert.True(e.Number > 0));

        var info = await cli.RunAsync($"info {first.Id} --json");
        Assert.True(info.Ok, $"info 失败:{info.Stderr}");
        var detailed = HongguoJson.ParseSeriesList(info.Stdout);
        Assert.NotEmpty(detailed);
        Assert.False(string.IsNullOrWhiteSpace(detailed[0].CoverUrl), "info 应带封面");
    }
}
