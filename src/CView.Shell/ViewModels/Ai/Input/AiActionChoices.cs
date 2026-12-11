namespace CVideo.Shell.ViewModels.Ai.Input;

/// <summary>
/// 行动候选:回复正文里出现「选项A/B/…」或「A) B)」分叉时,把候选抽成可点 chips,点按即以该选项文本继续对话。
/// </summary>
internal static class AiActionChoices
{
    private const int MaxReplyLength = 4000;

    private const int MaxChoices = 4;

    /// <summary>从回复正文抽候选选项(A./B./… 或 选项A:/选项B: 或 A) B));太长 / 太短 / 重复的不要。</summary>
    public static IReadOnlyList<string> Extract(string reply)
    {
        var choices = new List<string>();
        if (reply.Length == 0 || reply.Length > MaxReplyLength)
        {
            return choices;
        }

        var seen = new HashSet<string>();
        foreach (var line in reply.Split('\n'))
        {
            var trimmed = line.Trim();
            string? choice = null;
            if (trimmed.Length > 2 && trimmed[1] is '.' or '、' or ')' or '）'
                && char.IsAsciiLetter(trimmed[0]))
            {
                choice = trimmed[2..].TrimStart(':', '：', ' ', '-');
            }
            else if (trimmed.StartsWith("选项", StringComparison.Ordinal) && trimmed.Length > 3)
            {
                choice = trimmed[3..].TrimStart('A', 'B', 'C', 'D', ':', '：', ' ', '.');
            }

            if (string.IsNullOrWhiteSpace(choice) || choice.Length < 2 || choice.Length > 60 || !seen.Add(choice))
            {
                continue;
            }

            choices.Add(choice.TrimEnd('。', '.'));
            if (choices.Count >= MaxChoices)
            {
                break;
            }
        }

        return choices;
    }
}
