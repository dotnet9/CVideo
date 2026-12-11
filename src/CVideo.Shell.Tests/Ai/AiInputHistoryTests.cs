using CVideo.Shell.ViewModels.Ai.Input;
using Xunit;

namespace CVideo.Shell.Tests.Ai;

/// <summary>输入历史翻查(↑ 往早、↓ 往新;首次 ↑ 存草稿,翻出尽头还草稿)。</summary>
public sealed class AiInputHistoryTests
{
    [Fact]
    public void WithoutHistory_TheInputStaysWhereItIs()
    {
        var history = new AiInputHistory();

        Assert.Null(history.Browse(-1, "草稿"));
        Assert.Null(history.Browse(1, "草稿"));
    }

    [Fact]
    public void FirstArrowUp_KeepsTheDraft_AndShowsTheLatestSent()
    {
        var history = new AiInputHistory();
        history.Record("第一句");
        history.Record("第二句");

        Assert.Equal("第二句", history.Browse(-1, "打到一半的草稿"));
    }

    [Fact]
    public void ArrowUp_WalksTowardsOlder_Lines_AndStopsAtTheOldest()
    {
        var history = new AiInputHistory();
        foreach (var line in new[] { "一", "二", "三" })
        {
            history.Record(line);
        }

        Assert.Equal("三", history.Browse(-1, string.Empty));
        Assert.Equal("二", history.Browse(-1, string.Empty));
        Assert.Equal("一", history.Browse(-1, string.Empty));
        Assert.Equal("一", history.Browse(-1, string.Empty)); // 到头:停在最早一句
    }

    [Fact]
    public void ArrowDown_WalksBackTowardsNewer_AndPastTheNewest_GivesTheDraftBack()
    {
        var history = new AiInputHistory();
        foreach (var line in new[] { "一", "二", "三" })
        {
            history.Record(line);
        }
        history.Browse(-1, "草稿");
        history.Browse(-1, "草稿"); // 停在「二」

        Assert.Equal("三", history.Browse(1, string.Empty));
        Assert.Equal("草稿", history.Browse(1, string.Empty)); // 翻出最近一句:回到手头的草稿
        Assert.Null(history.Browse(1, string.Empty)); // 已经不在翻查里:往新没得翻,输入框不动
        Assert.Equal("三", history.Browse(-1, "新草稿")); // 再按 ↑ 从最近一句重新翻起,存的也是此刻的草稿
    }

    [Fact]
    public void SendingALine_EndsTheBrowsing()
    {
        var history = new AiInputHistory();
        history.Record("一");
        history.Record("二");
        history.Browse(-1, string.Empty);
        history.Browse(-1, string.Empty); // 停在「一」

        history.Record("三");

        Assert.Equal("三", history.Browse(-1, string.Empty)); // 不接着旧位置翻:下次 ↑ 从最新一句起
        Assert.Equal("二", history.Browse(-1, string.Empty));
    }

    [Fact]
    public void OnlyTheLastFiftyLinesAreKept()
    {
        var history = new AiInputHistory();
        for (var i = 1; i <= 60; i++)
        {
            history.Record($"第{i}句");
        }

        var walked = new List<string> { history.Browse(-1, string.Empty)! };
        for (var i = 0; i < 49; i++)
        {
            walked.Add(history.Browse(-1, string.Empty)!);
        }

        Assert.Equal(Enumerable.Range(11, 50).Reverse().Select(n => $"第{n}句"), walked); // 第 60 句一路到第 11 句
        Assert.Equal("第11句", history.Browse(-1, string.Empty)); // 前 10 句已经挤出去:到头停在最早一句
    }
}
