using System.Text;
using System.Text.Json;

namespace CVideo.Infrastructure.Interop;

/// <summary>
/// 一条源清单条目(缺字段为 null)。影视源用 BaseUrl(可选 UserAgent / Referer / ApiBase),
/// 电视源用 Url(可选 EpgUrl);去向由 kind 与字段形态决定,见 <see cref="SourcesImportPlanner"/>。
/// </summary>
public sealed record ExternalSourceItem(
    string? Kind,
    string? Name,
    string? BaseUrl,
    string? Url,
    string? EpgUrl,
    string? Region,
    bool? IsEnabled,
    string? UserAgent = null,
    string? Referer = null,
    string? ApiBase = null);

/// <summary>一份源清单 JSON。scope 只提示清单主要给哪个页面;导入逐条分类,不依赖 scope。</summary>
public sealed record ExternalSourcesFile(
    string Scope,
    string ExportedAt,
    IReadOnlyList<ExternalSourceItem> Items,
    int Version = ExternalSourcesFile.WireVersion)
{
    /// <summary>清单格式标签;以 .sources 结尾即认(兼容上游导出文件),规范值 cvideo.sources。</summary>
    public const string WireFormatTag = "cvideo.sources";

    /// <summary>清单格式版本;目前只有 1,读取方遇到更高版本仍按 1 解析。</summary>
    public const int WireVersion = 1;

    public const string ScopeResource = "catalogResource";
    public const string ScopeCinema = "networkCinema";
    public const string ScopeTelevision = "television";
}

/// <summary>
/// 源清单 JSON 的解析与生成(纯逻辑,离线可测)。站点源一律不内置,用户按本格式导入:
/// 电视条目是 M3U+EPG 地址,CMS 接口源进资源模块,受支持的网页适配器源进网络影院;
/// 其余(图集站/AV 站等不认识的 kind)跳过并回报。字段说明见 docs/source-format.md。
/// </summary>
public static class SourcesFileCodec
{
    /// <summary>
    /// 解析一份清单 JSON;坏 JSON / 根或条目形态不符 / 字段类型跑偏一律宽松回退
    /// (根非对象、条目非对象、scope 非字符串等第三方影视 JSON 常见形态不能抛异常,只取能用的部分)。
    /// </summary>
    public static ExternalSourcesFile? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.String
                || !format.GetString()!.EndsWith(".sources", StringComparison.Ordinal)
                || !root.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var scope = Str(root, "scope") ?? string.Empty;
            var exportedAt = Str(root, "exportedAt") ?? string.Empty;
            var version = root.TryGetProperty("version", out var versionValue)
                && versionValue.ValueKind == JsonValueKind.Number
                && versionValue.TryGetInt32(out var versionNumber) && versionNumber > 0
                    ? versionNumber
                    : ExternalSourcesFile.WireVersion;
            var list = new List<ExternalSourceItem>();
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                list.Add(new ExternalSourceItem(
                    Str(item, "kind"),
                    Str(item, "name"),
                    Str(item, "baseURL"),
                    Str(item, "urlString"),
                    Str(item, "epgURLString"),
                    Str(item, "region"),
                    Bool(item, "isEnabled"),
                    Str(item, "userAgent"),
                    Str(item, "referer"),
                    Str(item, "apiBase")));
            }

            return new ExternalSourcesFile(scope, exportedAt, list, version);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>生成一份清单 JSON(与上游同形:format/scope/version/items)。</summary>
    public static string Build(string scope, IReadOnlyList<ExternalSourceItem> items, string exportedAt)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("exportedAt", exportedAt);
            writer.WriteString("format", ExternalSourcesFile.WireFormatTag);
            writer.WriteStartArray("items");
            foreach (var item in items)
            {
                writer.WriteStartObject();
                if (item.Kind is not null)
                {
                    writer.WriteString("kind", item.Kind);
                }

                if (item.Name is not null)
                {
                    writer.WriteString("name", item.Name);
                }

                if (item.BaseUrl is not null)
                {
                    writer.WriteString("baseURL", item.BaseUrl);
                }

                if (item.Url is not null)
                {
                    writer.WriteString("urlString", item.Url);
                }

                if (item.EpgUrl is not null)
                {
                    writer.WriteString("epgURLString", item.EpgUrl);
                }

                if (item.Region is not null)
                {
                    writer.WriteString("region", item.Region);
                }

                if (item.IsEnabled is { } enabled)
                {
                    writer.WriteBoolean("isEnabled", enabled);
                }

                if (item.UserAgent is not null)
                {
                    writer.WriteString("userAgent", item.UserAgent);
                }

                if (item.Referer is not null)
                {
                    writer.WriteString("referer", item.Referer);
                }

                if (item.ApiBase is not null)
                {
                    writer.WriteString("apiBase", item.ApiBase);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteString("scope", scope);
            writer.WriteNumber("version", ExternalSourcesFile.WireVersion);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>是否苹果 CMS 接口源(CVideo 资源模块可驱动的唯一形态)。</summary>
    public static bool IsCmsApiSource(ExternalSourceItem item) =>
        (item.BaseUrl?.Contains("api.php", StringComparison.OrdinalIgnoreCase) ?? false)
        || (item.Kind?.Contains("cms", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>
    /// 是否 IPTV 源(M3U 地址 + 可选 EPG,CVideo 电视模块直接可导)。
    /// 按字段形态判,不赌 kind 词表:urlString 存在且非 CMS 接口,带 EPG / .m3u 后缀 / iptv 类 kind 即认。
    /// </summary>
    public static bool IsIptvSource(ExternalSourceItem item)
    {
        if (item.Url is null || IsCmsApiSource(item))
        {
            return false;
        }

        return item.EpgUrl is not null
            || item.Url.Contains(".m3u", StringComparison.OrdinalIgnoreCase)
            || (item.Kind?.Contains("iptv", StringComparison.OrdinalIgnoreCase) ?? false);
    }

    /// <summary>电视条目(导出用):kind=iptv,urlString=M3U,epgURLString=节目单。</summary>
    public static ExternalSourceItem TelevisionItem(string name, string url, string? epgUrl) =>
        new("iptv", name, null, url, epgUrl, null, true);

    /// <summary>CMS 接口条目(导出用):baseURL=苹果 CMS api 地址。</summary>
    public static ExternalSourceItem CmsApiItem(string name, string baseUrl) =>
        new("cms", name, baseUrl, null, null, null, true);

    /// <summary>网页适配器条目(导出用):baseURL=站点根,userAgent/referer 原样带出。</summary>
    public static ExternalSourceItem WebCatalogItem(string kind, string name, string baseUrl, string userAgent, string referer) =>
        new(kind, name, baseUrl, null, null, null, true, userAgent, referer);

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool? Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;
}

/// <summary>一条清单条目的导入去向。</summary>
public enum SourcesImportTarget
{
    /// <summary>M3U+EPG 电视源 → 电视模块播放列表。</summary>
    Television,

    /// <summary>苹果 CMS 接口源 → 资源模块站点。</summary>
    CmsApi,

    /// <summary>网页适配器源(fofo/ikanpp/iyf 等) → 网络影院网页源。</summary>
    WebCatalog,

    /// <summary>不受支持的条目(图集站/AV 站等),跳过。</summary>
    Skipped,
}

/// <summary>一份清单 JSON 的导入计划:逐条去向 + 汇总。</summary>
public sealed record SourcesImportPlan(
    IReadOnlyList<(ExternalSourceItem Item, SourcesImportTarget Target)> Items,
    int TelevisionCount,
    int CmsApiCount,
    int WebCatalogCount,
    int SkippedCount);

/// <summary>互导计划器(纯逻辑):清单 JSON → 逐条分类为电视源/CMS 接口源/网页源/跳过。</summary>
public static class SourcesImportPlanner
{
    /// <summary>
    /// 归网页适配器源的 kind:取 provider 注册表里 CMS 接口以外的全部 kind,新增适配器不必在这里补词表。
    /// </summary>
    public static IReadOnlyList<string> WebCatalogKinds { get; } =
        CVideo.Content.WebCatalog.WebCatalogProviders.SupportedKinds
            .Where(kind => !IsCmsKind(kind))
            .ToArray();

    /// <summary>
    /// CMS 接口源补全 api 地址(统一去掉末尾斜杠,同一个接口写不写斜杠都算同一个源):
    /// 清单写了 apiBase 用它;已是完整接口(含 api.php)原样;只有站点根时补标准路径。
    /// </summary>
    public static string CmsApiUrl(ExternalSourceItem item)
    {
        var apiBase = (item.ApiBase ?? string.Empty).Trim().TrimEnd('/');
        if (apiBase.Length > 0)
        {
            return apiBase;
        }

        var baseText = (item.BaseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (baseText.Contains("api.php", StringComparison.OrdinalIgnoreCase))
        {
            return baseText;
        }

        return baseText.Length == 0 ? string.Empty : baseText + "/api.php/provide/vod/";
    }

    /// <summary>maccms 与 cms 两种写法都归 CMS 接口源。</summary>
    private static bool IsCmsKind(string kind) =>
        kind.Contains("maccms", StringComparison.OrdinalIgnoreCase)
        || kind.Contains("cms", StringComparison.OrdinalIgnoreCase);

    public static SourcesImportPlan Plan(ExternalSourcesFile file)
    {
        var items = new List<(ExternalSourceItem, SourcesImportTarget)>();
        var television = 0;
        var cms = 0;
        var web = 0;
        var skipped = 0;
        foreach (var item in file.Items)
        {
            var target = Classify(item);
            switch (target)
            {
                case SourcesImportTarget.CmsApi:
                    cms++;
                    break;
                case SourcesImportTarget.Television:
                    television++;
                    break;
                case SourcesImportTarget.WebCatalog:
                    web++;
                    break;
                default:
                    skipped++;
                    break;
            }

            items.Add((item, target));
        }

        return new SourcesImportPlan(items, television, cms, web, skipped);
    }

    private static SourcesImportTarget Classify(ExternalSourceItem item)
    {
        if (SourcesFileCodec.IsIptvSource(item))
        {
            return SourcesImportTarget.Television;
        }

        // maccms 也归 CMS 接口源(接口地址由 CmsApiUrl 补全);其余受支持 kind 走网页源。
        // 认得出 kind 但没给地址的条目导不进任何库,按跳过处理。
        if (item.Kind is not null)
        {
            var kind = item.Kind.ToLowerInvariant();
            if (IsCmsKind(kind))
            {
                return HasAddress(item) ? SourcesImportTarget.CmsApi : SourcesImportTarget.Skipped;
            }

            if (WebCatalogKinds.Contains(kind))
            {
                return string.IsNullOrWhiteSpace(item.BaseUrl)
                    ? SourcesImportTarget.Skipped
                    : SourcesImportTarget.WebCatalog;
            }
        }

        return SourcesFileCodec.IsCmsApiSource(item) ? SourcesImportTarget.CmsApi : SourcesImportTarget.Skipped;
    }

    private static bool HasAddress(ExternalSourceItem item) =>
        !string.IsNullOrWhiteSpace(item.BaseUrl) || !string.IsNullOrWhiteSpace(item.ApiBase);
}
