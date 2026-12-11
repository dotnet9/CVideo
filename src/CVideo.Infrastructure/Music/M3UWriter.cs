using System.Text;

namespace CVideo.Infrastructure.Music;

/// <summary>歌单导出(纯逻辑,离线可测):标准 #EXTM3U——#EXTINF:秒,艺术家 - 标题,本地路径原样(正斜杠归一)。</summary>
public static class M3UWriter
{
    public static string Write(IReadOnlyList<(string Title, string Artist, long DurationMs, string FilePath)> tracks)
    {
        var builder = new StringBuilder("#EXTM3U\n");
        foreach (var (title, artist, durationMs, filePath) in tracks)
        {
            var seconds = (int)Math.Round(durationMs / 1000.0);
            builder.Append($"#EXTINF:{seconds},{artist} - {title}\n");
            builder.Append(filePath.Replace('\\', '/')).Append('\n');
        }

        return builder.ToString();
    }
}
