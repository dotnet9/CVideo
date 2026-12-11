using System.Text;

namespace CVideo.Playback.Subtitles;

/// <summary>
/// 字幕中文偏好自动选轨(纯逻辑,离线可测):轨名打分取最高——
/// 简体 &gt; 繁体 &gt; 泛中文;同分偏好「default」标记,「forced」降权(仅对白字幕);
/// 大小写不敏感;找不到中文轨返回 null(保持关闭,不硬开外语字幕——外语音频用户按需手开)。
/// </summary>
public static class SubtitlePreference
{
    private static readonly (string[] Keys, int Score)[] Rules =
    [
        (["简", "chs", "zh-hans", "gb", "simplified", "简体"], 40),
        (["繁", "cht", "zh-hant", "big5", "traditional", "繁體"], 30),
        (["zh", "中", "chinese", "中文"], 20),
    ];

    public static int? Pick(IReadOnlyList<string> trackNames)
    {
        var best = -1;
        var bestScore = 0;
        for (var index = 0; index < trackNames.Count; index++)
        {
            var score = Score(trackNames[index]);
            if (score > bestScore)
            {
                bestScore = score;
                best = index;
            }
        }

        return best >= 0 ? best : null;
    }

    public static int Score(string trackName)
    {
        var name = trackName.ToLowerInvariant();
        var score = 0;
        foreach (var (keys, value) in Rules)
        {
            foreach (var key in keys)
            {
                if (name.Contains(key, StringComparison.OrdinalIgnoreCase))
                {
                    score = Math.Max(score, value);
                    break;
                }
            }
        }

        if (score == 0)
        {
            return 0;
        }

        // 同语言级别内:default 加分,forced 降权(只在对白出现,不当主字幕)。
        if (name.Contains("default"))
        {
            score += 3;
        }

        if (name.Contains("forced"))
        {
            score -= 5;
        }

        return score;
    }
}
