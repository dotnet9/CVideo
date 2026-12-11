namespace CVideo.Content.Iptv;

/// <summary>一个地区分组:显示名 + 命中关键词(小写)。</summary>
public sealed record RegionRule(string Region, IReadOnlyList<string> Keywords);

/// <summary>
/// IPTV 频道地区分类:group-title 里没有标准地区字段,
/// 用关键词映射把「CCTV-香港 / 广东体育 / TVB 資訊 /凤凰…」归进地区组。
/// 纯规则离线可测;命中不了的落「其他」。
/// </summary>
public static class RegionClassifier
{
    private static readonly RegionRule[] Rules =
    [
        new("中国大陆", ["cctv", "央视", "cntv", "cgtn", "中国", "卫视", "北京", "上海", "广东",
            "深圳", "浙江", "江苏", "湖南", "湖北", "四川", "重庆", "山东", "河南", "安徽", "福建",
            "天津", "河北", "山西", "辽宁", "吉林", "黑龙江", "江西", "广西", "海南", "贵州", "云南",
            "陕西", "甘肃", "青海", "宁夏", "新疆", "西藏", "内蒙古", "大湾区", "珠三角"]),
        new("香港", ["香港", "港", "tvb", "翡翠", "凤凰", "viutv", "hootv", "rthk", "港台"]),
        new("澳门", ["澳门", "澳亚", "莲花"]),
        new("台湾", ["台湾", "台", "tvbs", "东森", "中天", "民视", "三立", "华视", "八大", "纬来"]),
        new("日本", ["日本", "nhk", "富士", "朝日", "tbs", "东京", "日"]),
        new("韩国", ["韩国", "kbs", "mbc", "sbs", "jtbc", "tvn", "韩"]),
        new("美国", ["美国", "usa", "cnn", "hbo", "fox", "nbc", "abc", "cbs", "espn", "discovery",
            "national geographic", "netflix"]),
        new("英国", ["英国", "uk", "bbc", "itv", "sky"]),
        new("法国", ["法国", "france", "tf1"]),
        new("德国", ["德国", "germany", "zdf", "ard", "dlf"]),
        new("意大利", ["意大利", "italy", "rai"]),
        new("新加坡", ["新加坡", "singapore", "8频道", "5频道", "u频道"]),
        new("东南亚", ["泰国", "马来西亚", "越南", "菲律宾", "印尼", "柬埔寨", "缅甸", "老挝"]),
    ];

    /// <summary>地区名按固定顺序(分组的展示顺序)。</summary>
    public static IReadOnlyList<string> Regions => Rules.Select(r => r.Region).ToList();

    /// <summary>group-title(或频道名兜底)→ 地区;未命中返回 null(调用方落「其他」)。</summary>
    public static string? Classify(string? groupTitle, string? channelName = null)
    {
        var text = $"{groupTitle} {channelName}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        foreach (var rule in Rules)
        {
            foreach (var keyword in rule.Keywords)
            {
                if (text.Contains(keyword, StringComparison.Ordinal))
                {
                    return rule.Region;
                }
            }
        }

        return null;
    }
}
