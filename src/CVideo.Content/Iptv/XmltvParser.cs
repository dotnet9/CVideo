using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace CVideo.Content.Iptv;

/// <summary>XMLTV 里的一个频道:id 与它的全部 display-name(供台名匹配)。</summary>
public sealed record EpgChannel(string Id, IReadOnlyList<string> Names);

/// <summary>一档节目:id 形如「频道#起始秒」;时间为 Unix 毫秒。</summary>
public sealed record EpgProgram(
    string Id,
    string ChannelId,
    string Title,
    string? Subtitle,
    string? Overview,
    long StartMs,
    long EndMs);

/// <summary>
/// XMLTV 节目单解析:流式读取,内存只存结果;
/// 无标题、起止倒挂的节目丢弃,频道 display-name 去重收集。
/// </summary>
public static partial class XmltvParser
{
    [GeneratedRegex(@"^(\d{14})(?:\s*([+-]\d{4}))?$")]
    private static partial Regex XmltvDatePattern();

    public static (IReadOnlyList<EpgChannel> Channels, IReadOnlyList<EpgProgram> Programs) Parse(Stream stream)
    {
        var channels = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var programs = new List<EpgProgram>();

        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            DtdProcessing = DtdProcessing.Ignore,
        });

        var channelId = string.Empty;
        string title = string.Empty;
        string? subtitle = null;
        string? overview = null;
        long startMs = 0, endMs = 0;
        var inProgramme = false;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "programme" && inProgramme)
                {
                    inProgramme = false;
                    if (title.Length > 0)
                    {
                        programs.Add(new EpgProgram(
                            $"{channelId}#{startMs / 1000}", channelId,
                            title, subtitle, overview, startMs, endMs));
                    }
                }

                continue;
            }

            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            switch (reader.LocalName)
            {
                case "channel":
                    channelId = reader.GetAttribute("id") ?? string.Empty;
                    break;

                case "display-name":
                {
                    var name = reader.ReadElementContentAsString().Trim();
                    if (name.Length == 0 || channelId.Length == 0)
                    {
                        break;
                    }

                    if (!channels.TryGetValue(channelId, out var names))
                    {
                        channels[channelId] = names = [];
                    }

                    if (!names.Contains(name))
                    {
                        names.Add(name);
                    }

                    break;
                }

                case "programme":
                {
                    var channel = reader.GetAttribute("channel") ?? string.Empty;
                    var start = ParseXmltvDate(reader.GetAttribute("start"));
                    var end = ParseXmltvDate(reader.GetAttribute("stop"));
                    if (reader.IsEmptyElement || channel.Length == 0 || start is null || end is null || end <= start)
                    {
                        continue;
                    }

                    channelId = channel;
                    startMs = start.Value;
                    endMs = end.Value;
                    title = string.Empty;
                    subtitle = null;
                    overview = null;
                    inProgramme = true;
                    break;
                }

                case "title" when inProgramme:
                    title = reader.ReadElementContentAsString().Trim();
                    break;

                case "sub-title" when inProgramme:
                    subtitle = reader.ReadElementContentAsString().Trim();
                    break;

                case "desc" when inProgramme:
                    overview = reader.ReadElementContentAsString().Trim();
                    break;
            }
        }

        return (channels.Select(kv => new EpgChannel(kv.Key, kv.Value)).ToList(), programs);
    }

    /// <summary>XMLTV 三种时间写法:yyyyMMddHHmmss ±HHMM / 本地无时区 / ISO8601。</summary>
    public static long? ParseXmltvDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var value = raw.Trim();
        var match = XmltvDatePattern().Match(value);
        if (match.Success)
        {
            var local = DateTime.ParseExact(
                match.Groups[1].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None);
            if (match.Groups[2].Success)
            {
                var zone = match.Groups[2].Value;
                var sign = zone[0] == '-' ? -1 : 1;
                var offset = new TimeSpan(sign * int.Parse(zone[1..3]), sign * int.Parse(zone[3..5]), 0);
                return new DateTimeOffset(local, offset).ToUnixTimeMilliseconds();
            }

            // 无时区按本地时间。
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local))
                .ToUnixTimeMilliseconds();
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)
            ? iso.ToUnixTimeMilliseconds()
            : null;
    }
}
