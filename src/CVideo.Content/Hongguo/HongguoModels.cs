using System.Text.Json;

namespace CVideo.Content.Hongguo;

/// <summary>一部红果短剧(search/discover/info 共用;封面只有 info 批量接口给)。</summary>
public sealed record HongguoSeries(
    string Id,
    string Title,
    string? Description,
    string? CoverUrl,
    int EpisodeCount,
    long Heat = 0,
    string? RightText = null,
    IReadOnlyList<string>? Tags = null,
    string? Roles = null);

/// <summary>红果一集:number 是全集连续编号,也是缓存文件名与下载参数。</summary>
public sealed record HongguoEpisode(int Number, string Title, string EpisodeId, int DurationSeconds);

/// <summary>一条弹幕:相对片头毫秒 + 文本(热度供排序参考)。</summary>
public sealed record HongguoDanmaku(long OffsetMs, string Text, int Likes = 0);

/// <summary>
/// ohg CLI 输出(JSON / 制表符行)的窄解析:契约只认本软件用到的字段,
/// ohg 上游加字段不影响;缺字段一律落默认值、不抛。
/// </summary>
public static class HongguoJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        MaxDepth = 16,
    };

    private sealed class JsonSeries
    {
        public string? Id { get; set; }
        public string? Title { get; set; }
        public string? Description { get; set; }
        public string? CoverUrl { get; set; }
        public int EpisodeCount { get; set; }
        public long Heat { get; set; }
        public long PlayCount { get; set; }
        public string? RightText { get; set; }
        public JsonRow[]? Rows { get; set; }
    }

    private sealed class JsonRow
    {
        public int Kind { get; set; }
        public string? Text { get; set; }
    }

    private sealed class JsonEpisode
    {
        public string? Id { get; set; }
        public int Number { get; set; }
        public string? Title { get; set; }
        public int DurationSeconds { get; set; }
    }

    private sealed class JsonEnvelope
    {
        public JsonSeries[]? Items { get; set; }
        public JsonEpisode[]? Items2 { get; set; }
    }

    /// <summary>search / discover 的 {"items":[…]} 与批量 info 的 […] 两种形态都吃。</summary>
    public static IReadOnlyList<HongguoSeries> ParseSeriesList(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var trimmed = json.Trim();
            if (trimmed.StartsWith('['))
            {
                var direct = JsonSerializer.Deserialize<JsonSeries[]>(trimmed, Options);
                return direct is null ? [] : direct.Select(ToSeries).ToList();
            }

            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                // search / discover 是 {"items":[…]};单 id info 是裸对象,也当一条。
                if (doc.RootElement.TryGetProperty("items", out var items) &&
                    items.ValueKind == JsonValueKind.Array)
                {
                    var parsed = JsonSerializer.Deserialize<JsonSeries[]>(items.GetRawText(), Options);
                    return parsed is null ? [] : parsed.Select(ToSeries).ToList();
                }

                var single = JsonSerializer.Deserialize<JsonSeries>(trimmed, Options);
                return single is null || string.IsNullOrEmpty(single.Id) ? [] : [ToSeries(single)];
            }

            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static IReadOnlyList<HongguoEpisode> ParseEpisodes(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json.Trim());
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var parsed = JsonSerializer.Deserialize<JsonEpisode[]>(items.GetRawText(), Options);
            if (parsed is null)
            {
                return [];
            }

            return parsed
                .Select(e => new HongguoEpisode(
                    e.Number,
                    e.Title ?? $"第{e.Number}集",
                    e.Id ?? string.Empty,
                    e.DurationSeconds))
                .OrderBy(e => e.Number)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>「第12集」→ 12;解析不出给 0。</summary>
    public static int EpisodeNumberOf(string title)
    {
        var digits = new string(title.SkipWhile(c => !char.IsDigit(c)).TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : 0;
    }

    private sealed class JsonDanmaku
    {
        public string? Text { get; set; }
        public long OffsetMs { get; set; }
        public int Likes { get; set; }
    }

    /// <summary>ohg danmaku --json:{items:[{text,offset_ms,likes}]} → 按 offset 升序;坏行剔除。</summary>
    public static IReadOnlyList<HongguoDanmaku> ParseDanmaku(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json.Trim());
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("items", out var items) ||
                items.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var parsed = JsonSerializer.Deserialize<JsonDanmaku[]>(items.GetRawText(), Options);
            if (parsed is null)
            {
                return [];
            }

            return parsed
                .Where(d => !string.IsNullOrWhiteSpace(d.Text))
                .Select(d => new HongguoDanmaku(d.OffsetMs, d.Text!.Trim(), d.Likes))
                .OrderBy(d => d.OffsetMs)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>ohg download 输出:每行「序号\t路径\t字节」;取最后一条成功行。</summary>
    public static string? ParseDownloadedPath(string stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout))
        {
            return null;
        }

        foreach (var line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries |
                     StringSplitOptions.TrimEntries).Reverse())
        {
            var parts = line.Split('\t');
            if (parts.Length >= 2 && parts[1].EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            {
                return parts[1];
            }
        }

        return null;
    }

    private static HongguoSeries ToSeries(JsonSeries s) => new(
        s.Id ?? string.Empty,
        s.Title ?? string.Empty,
        s.Description,
        s.CoverUrl,
        s.EpisodeCount,
        s.Heat,
        s.RightText,
        TagsOf(s.Rows),
        RolesOf(s.Rows));

    private static List<string> TagsOf(JsonRow[]? rows) =>
        rows?.Where(r => r.Kind == 3 && r.Text is not null).Select(r => r.Text!).ToList() ?? [];

    private static string? RolesOf(JsonRow[]? rows) =>
        rows?.FirstOrDefault(r => r.Kind == 48)?.Text;
}
