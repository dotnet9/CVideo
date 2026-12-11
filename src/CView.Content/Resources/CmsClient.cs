using System.Globalization;
using System.Text.Json;

namespace CVideo.Content.Resources;

/// <summary>分类条目(ac=list 的 class)。</summary>
public sealed record CmsCategory(int Id, string Name);

/// <summary>列表/搜索条目(vod 摘要)。</summary>
public sealed record CmsVodSummary(
    int Id,
    string Name,
    string? Pic,
    string? Remarks,
    int CategoryId,
    string? CategoryName,
    string? Year);

/// <summary>详情条目:含播放地址(组名$链接#组名$链接…)。</summary>
public sealed record CmsVodDetail(
    int Id,
    string Name,
    string? Pic,
    string? Remarks,
    string? CategoryName,
    string? Year,
    string? Area,
    string? Director,
    string? Actors,
    string? Overview,
    double Rating,
    IReadOnlyList<(string Group, IReadOnlyList<(string Title, string Url)>)> PlayGroups);

/// <summary>分页结果。</summary>
public sealed record CmsPage(IReadOnlyList<CmsVodSummary> Items, int Page, int PageCount, int Total);

/// <summary>
/// 苹果 CMS v10 JSON 接口客户端:?ac=list 拿分类,?ac=videolist 拿列表/搜索/详情。
/// 站点地址由用户添加,应用不内置任何源;解析独立成静态方法便于采样测试。
/// </summary>
public sealed class CmsClient(string apiBase, HttpClient? httpClient = null)
{
    private readonly HttpClient _http = httpClient ?? new HttpClient();

    /// <summary>
    /// 接口基准地址:已是完整接口(含 api.php 或以 vod 结尾)按原样归一,否则补标准路径,
    /// 让「整条接口地址」和「站点首页」两种粘贴形态都能用。
    /// </summary>
    private string Base
    {
        get
        {
            var trimmed = apiBase.Trim();
            if (trimmed.Contains('?'))
            {
                return trimmed;
            }

            trimmed = trimmed.TrimEnd('/');
            if (trimmed.EndsWith("api.php/provide/vod", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith("provide/vod", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith("api.php/provide/vod/at/xml", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed + "/";
            }

            return trimmed + "/api.php/provide/vod/";
        }
    }

    public async Task<IReadOnlyList<CmsCategory>> GetCategoriesAsync(
        CancellationToken cancellationToken = default)
    {
        var json = await _http.GetStringAsync($"{Base}?ac=list", cancellationToken).ConfigureAwait(false);
        return ParseCategories(json);
    }

    public async Task<CmsPage> GetVodListAsync(
        int page = 1, int? categoryId = null, CancellationToken cancellationToken = default)
    {
        var url = $"{Base}?ac=videolist&pg={page}";
        if (categoryId is { } id)
        {
            url += $"&t={id}";
        }

        var json = await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        return ParsePage(json);
    }

    public async Task<CmsPage> SearchAsync(
        string keyword, int page = 1, CancellationToken cancellationToken = default)
    {
        var json = await _http.GetStringAsync(
            $"{Base}?ac=videolist&wd={Uri.EscapeDataString(keyword)}&pg={page}",
            cancellationToken).ConfigureAwait(false);
        return ParsePage(json);
    }

    public async Task<IReadOnlyList<CmsVodDetail>> GetDetailAsync(
        IReadOnlyList<int> ids, CancellationToken cancellationToken = default)
    {
        var joined = string.Join(',', ids);
        var json = await _http.GetStringAsync(
            $"{Base}?ac=videolist&ids={joined}", cancellationToken).ConfigureAwait(false);
        return ParseDetails(json);
    }

    // —— 解析层(公开以便采样测试) ——

    public static IReadOnlyList<CmsCategory> ParseCategories(string json)
    {
        using var document = JsonDocument.Parse(json);
        var list = new List<CmsCategory>();
        if (document.RootElement.TryGetProperty("class", out var classes))
        {
            foreach (var item in classes.EnumerateArray())
            {
                list.Add(new CmsCategory(
                    item.GetProperty("type_id").GetInt32(),
                    item.GetProperty("type_name").GetString() ?? string.Empty));
            }
        }

        return list;
    }

    public static CmsPage ParsePage(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var items = new List<CmsVodSummary>();
        if (root.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                items.Add(new CmsVodSummary(
                    item.GetProperty("vod_id").GetInt32(),
                    item.GetProperty("vod_name").GetString() ?? string.Empty,
                    Str(item, "vod_pic"),
                    Str(item, "vod_remarks"),
                    item.TryGetProperty("type_id", out var tid) && tid.ValueKind == JsonValueKind.Number
                        ? tid.GetInt32() : 0,
                    Str(item, "type_name"),
                    Str(item, "vod_year")));
            }
        }

        return new CmsPage(
            items,
            root.TryGetProperty("page", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : 1,
            root.TryGetProperty("pagecount", out var pc) && pc.ValueKind == JsonValueKind.Number ? pc.GetInt32() : 1,
            root.TryGetProperty("total", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : items.Count);
    }

    public static IReadOnlyList<CmsVodDetail> ParseDetails(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var details = new List<CmsVodDetail>();
        if (root.TryGetProperty("list", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                details.Add(new CmsVodDetail(
                    item.GetProperty("vod_id").GetInt32(),
                    item.GetProperty("vod_name").GetString() ?? string.Empty,
                    Str(item, "vod_pic"),
                    Str(item, "vod_remarks"),
                    Str(item, "type_name"),
                    Str(item, "vod_year"),
                    Str(item, "vod_area"),
                    Str(item, "vod_director"),
                    Str(item, "vod_actor"),
                    Str(item, "vod_content"),
                    item.TryGetProperty("vod_score", out var score) && score.ValueKind == JsonValueKind.Number
                        ? score.GetDouble()
                        : item.TryGetProperty("vod_score", out var scoreText)
                          && scoreText.ValueKind == JsonValueKind.String
                          && double.TryParse(scoreText.GetString(), NumberStyles.Float,
                              CultureInfo.InvariantCulture, out var parsed)
                            ? parsed
                            : 0,
                    ParsePlayGroups(Str(item, "vod_play_url") ?? string.Empty,
                        Str(item, "vod_play_from"))));
            }
        }

        return details;
    }

    /// <summary>播放地址:vod_play_url 用 $$$ 分组、# 分集、$ 分标题与链接;组名取 vod_play_from。</summary>
    public static IReadOnlyList<(string Group, IReadOnlyList<(string Title, string Url)>)> ParsePlayGroups(
        string playUrl, string? playFrom = null)
    {
        var fromNames = (playFrom ?? string.Empty).Split(new[] { "$$$" }, StringSplitOptions.None);
        var groups = new List<(string, IReadOnlyList<(string, string)>)>();
        var groupIndex = 0;
        foreach (var groupText in playUrl.Split(new[] { "$$$" }, StringSplitOptions.RemoveEmptyEntries))
        {
            var episodes = new List<(string, string)>();
            foreach (var episode in groupText.Split('#', StringSplitOptions.RemoveEmptyEntries))
            {
                var split = episode.IndexOf('$');
                if (split <= 0)
                {
                    continue;
                }

                episodes.Add((episode[..split].Trim(), episode[(split + 1)..].Trim()));
            }

            if (episodes.Count > 0)
            {
                var name = groupIndex < fromNames.Length && fromNames[groupIndex].Length > 0
                    ? fromNames[groupIndex].Trim()
                    : $"线路{groupIndex + 1}";
                groups.Add((name, episodes));
                groupIndex++;
            }
        }

        return groups;
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
