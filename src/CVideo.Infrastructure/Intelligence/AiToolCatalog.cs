using System.Text.Json;
using CVideo.Content.Ai;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>工具读写类别:Read 只读直通,Write 落库/播放/外部动作(按审批档询问)。</summary>
public enum AiToolKind
{
    Read,
    Write,
}

/// <summary>风险级:Normal 常规写;High 删除类/凭据/外部端点,「仅高危审批」档仍会询问。</summary>
public enum AiToolRisk
{
    Normal,
    High,
}

/// <summary>工具归属模块:分产品工具箱按此过滤(CVideoer=图库 / CVideo=影院+资源+电视 / CMusic=音乐)。</summary>
public enum AiToolModule
{
    Gallery,
    Cinema,
    Resource,
    Tv,
    NetCinema,
    Music,
}

/// <summary>候选优先级:1 核心(fast 档可见)/ 2 扩展(standard 档追加)/ 3 深水(deep 档全量)。</summary>
public enum AiToolPriority
{
    Core = 1,
    Extended = 2,
    Deep = 3,
}

/// <summary>一个 AI 工具:定义 + 读写类别 + 风险级 + 候选档位 + 归属模块。</summary>
public sealed record AiToolSpec(AiToolDef Def, AiToolKind Kind, AiToolRisk Risk, AiToolPriority Priority,
    AiToolModule Module = AiToolModule.Gallery)
{
    /// <summary>写操作在「逐项审批」档一律询问(兼容旧判断入口)。</summary>
    public bool NeedsApproval => Kind == AiToolKind.Write;
}

/// <summary>
/// 三档模式(候选集/轮数)与分级审批的纯逻辑:全部离线可测,VM 只调用不实现。
/// fast 只看核心 24 件,standard 追加到 40,deep 全量 73;轮数 12/24/48。
/// 审批档:each 写操作全问 / highrisk 只问高危 / auto 全免(轨迹仍全量可见)。
/// </summary>
public static class AiPolicy
{
    public static string NormalizeToolMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "fast" => "fast",
        "deep" => "deep",
        _ => "standard",
    };

    /// <summary>
    /// 审批档归一;兼容旧 AiAutoApprove(未填档且旧开关开 → auto);
    /// 没填档时落到产品默认档(卡带 = 原型默认的「高危询问」),默认档本身非法再回 each。
    /// </summary>
    public static string NormalizeApprovalMode(string? mode, bool legacyAutoApprove = false, string? defaultMode = "each") =>
        mode?.Trim().ToLowerInvariant() switch
        {
            "each" => "each",
            "highrisk" => "highrisk",
            "auto" => "auto",
            _ => legacyAutoApprove ? "auto" : NormalizeApprovalMode(defaultMode),
        };

    /// <summary>该工具在该审批档下是否要先问用户。</summary>
    public static bool ShouldAsk(AiToolKind kind, AiToolRisk risk, string approvalMode) => kind switch
    {
        AiToolKind.Read => false,
        _ => approvalMode switch
        {
            "auto" => false,
            "highrisk" => risk == AiToolRisk.High,
            _ => true,
        },
    };

    /// <summary>单次对话的工具调用轮数上限:档位越高预算越大。</summary>
    public static int MaxRounds(string toolMode) => toolMode switch
    {
        "fast" => 12,
        "deep" => 48,
        _ => 24,
    };

    /// <summary>该工具是否进入该档的候选集(随请求发给模型)。</summary>
    public static bool InCandidates(AiToolSpec spec, string toolMode) => toolMode switch
    {
        "fast" => spec.Priority == AiToolPriority.Core,
        "deep" => true,
        _ => spec.Priority <= AiToolPriority.Extended,
    };
}

/// <summary>
/// CVideo 的 73 件 AI 工具目录,按上游五模块划分:
/// 图库 36 + 影院 14 + 网络资源 10 + 网盘 6 + 电视 7。
/// 核心档 24 / 扩展档 40 / 全量 73;高危 8 件集中在删除、凭据与外部端点。
/// </summary>
public static class AiToolCatalog
{
    /// <summary>图库根录下的完整目录;顺序即五模块分组。</summary>
    /// <summary>工具名 → 归属模块(目录里按分组排列,这里集中登记;新工具漏登记会直接抛错暴露)。</summary>
    private static readonly IReadOnlyDictionary<string, AiToolModule> ToolModules =
        new Dictionary<string, AiToolModule>
        {
            // 控制
            ["ask_user"] = AiToolModule.Gallery,
            // 图库
            ["get_stats"] = AiToolModule.Gallery,
            ["search_photos"] = AiToolModule.Gallery,
            ["get_photo_detail"] = AiToolModule.Gallery,
            ["list_recent"] = AiToolModule.Gallery,
            ["list_favorites"] = AiToolModule.Gallery,
            ["list_videos"] = AiToolModule.Gallery,
            ["list_months"] = AiToolModule.Gallery,
            ["list_photos_by_month"] = AiToolModule.Gallery,
            ["list_keywords"] = AiToolModule.Gallery,
            ["list_deleted"] = AiToolModule.Gallery,
            ["list_albums"] = AiToolModule.Gallery,
            ["get_album_photos"] = AiToolModule.Gallery,
            ["list_smart_albums"] = AiToolModule.Gallery,
            ["preview_smart_album"] = AiToolModule.Gallery,
            ["get_analysis_tags"] = AiToolModule.Gallery,
            ["get_ai_progress"] = AiToolModule.Gallery,
            ["find_by_sha256"] = AiToolModule.Gallery,
            ["get_duplicates_report"] = AiToolModule.Gallery,
            ["list_large_files"] = AiToolModule.Gallery,
            ["get_watch_history"] = AiToolModule.Gallery,
            ["get_storage_overview"] = AiToolModule.Gallery,
            ["play_media"] = AiToolModule.Gallery,
            ["favorite_photos"] = AiToolModule.Gallery,
            ["tag_photos"] = AiToolModule.Gallery,
            ["remove_keyword"] = AiToolModule.Gallery,
            ["add_to_album"] = AiToolModule.Gallery,
            ["remove_from_album"] = AiToolModule.Gallery,
            ["create_album"] = AiToolModule.Gallery,
            ["rename_album"] = AiToolModule.Gallery,
            ["delete_album"] = AiToolModule.Gallery,
            ["set_album_cover"] = AiToolModule.Gallery,
            ["create_smart_album"] = AiToolModule.Gallery,
            ["delete_smart_album"] = AiToolModule.Gallery,
            ["delete_photos"] = AiToolModule.Gallery,
            ["restore_photos"] = AiToolModule.Gallery,
            ["run_health_check"] = AiToolModule.Gallery,
            // 影院
            ["search_movies"] = AiToolModule.Cinema,
            ["get_movie_detail"] = AiToolModule.Cinema,
            ["list_series"] = AiToolModule.Cinema,
            ["list_episodes"] = AiToolModule.Cinema,
            ["list_movies_by_genre"] = AiToolModule.Cinema,
            ["list_favorite_movies"] = AiToolModule.Cinema,
            ["list_recent_movies"] = AiToolModule.Cinema,
            ["get_cinema_resume"] = AiToolModule.Cinema,
            ["list_unmatched_movies"] = AiToolModule.Cinema,
            ["list_missing_art"] = AiToolModule.Cinema,
            ["play_episode"] = AiToolModule.Cinema,
            ["favorite_movie"] = AiToolModule.Cinema,
            ["rescan_cinema"] = AiToolModule.Cinema,
            ["remove_movie_from_library"] = AiToolModule.Cinema,
            // 网络资源
            ["list_resource_sources"] = AiToolModule.Resource,
            ["search_resource"] = AiToolModule.Resource,
            ["get_resource_detail"] = AiToolModule.Resource,
            ["get_resource_categories"] = AiToolModule.Resource,
            ["list_bookmarks"] = AiToolModule.Resource,
            ["play_resource"] = AiToolModule.Resource,
            ["bookmark_resource"] = AiToolModule.Resource,
            ["remove_bookmark"] = AiToolModule.Resource,
            ["add_resource_source"] = AiToolModule.Resource,
            ["delete_resource_source"] = AiToolModule.Resource,
            // 电视
            ["list_playlists"] = AiToolModule.Tv,
            ["search_channels"] = AiToolModule.Tv,
            ["get_epg_now"] = AiToolModule.Tv,
            ["list_favorite_channels"] = AiToolModule.Tv,
            ["list_recent_channels"] = AiToolModule.Tv,
            ["favorite_channel"] = AiToolModule.Tv,
            ["play_channel"] = AiToolModule.Tv,
            // 音乐
            ["search_music"] = AiToolModule.Music,
            ["list_radio_stations"] = AiToolModule.Music,
            ["music_stats"] = AiToolModule.Music,
            ["music_albums"] = AiToolModule.Music,
            ["music_artists"] = AiToolModule.Music,
            ["list_favorite_tracks"] = AiToolModule.Music,
            ["play_music"] = AiToolModule.Music,
            ["toggle_favorite_music"] = AiToolModule.Music,
            ["add_radio_source"] = AiToolModule.Music,
            ["remove_radio_source"] = AiToolModule.Music,
            ["list_music_playlists"] = AiToolModule.Music,
            ["create_playlist"] = AiToolModule.Music,
            ["add_track_to_playlist"] = AiToolModule.Music,
            ["play_online_music"] = AiToolModule.Music,
            ["queue_info"] = AiToolModule.Music,
            ["queue_next"] = AiToolModule.Music,
            ["queue_previous"] = AiToolModule.Music,
        };

    public static IReadOnlyList<AiToolSpec> Build()
    {
        var tools = BuildCore();
        var stamped = new List<AiToolSpec>(tools.Count);
        foreach (var spec in tools)
        {
            if (!ToolModules.TryGetValue(spec.Def.Name, out var module))
            {
                throw new InvalidOperationException($"AI 工具 {spec.Def.Name} 未登记归属模块(ToolModules)。");
            }

            stamped.Add(spec with { Module = module });
        }

        return stamped;
    }

    private static IReadOnlyList<AiToolSpec> BuildCore() =>
    [
        // —— 控制(1):ask_user 恒在候选(任何模块集都保留) ——
        W("ask_user", AiToolKind.Read, 1,
            "信息不足时向用户追问:提出问题并给 2-4 个候选选项,用户会点选或自由回答",
            Json([("question", "string", "要问的问题"),
                    ("options", "array of string", "2-4 个候选选项字符串")],
                ["question", "options"])),

        W("get_stats", AiToolKind.Read, 1,
            "图库总览:照片/视频/收藏/相簿/回收站/影片/频道数量与根目录",
            Json([], [])),
        W("search_photos", AiToolKind.Read, 1,
            "搜索图库资产:关键词(文件名+关键词列)/月份/类型/收藏过滤,可排序",
            Json([("keyword", "string", "文件名或关键词,可空"), ("month", "string", "yyyy-MM,可空"),
                    ("kind", "string", "Image 或 Video,可空"), ("favorite", "boolean", "只看收藏,可空"),
                    ("sort", "string", "captured_desc/captured_asc/title_asc/title_desc/size_desc/size_asc,可空"),
                    ("limit", "integer", "返回条数上限,默认 20,最大 50")], [])),
        W("get_photo_detail", AiToolKind.Read, 1,
            "按 id 查资产详情:文件名/尺寸/体积/拍摄时间/关键词/路径",
            Json([("id", "string", "资产 ID")], ["id"])),
        W("list_recent", AiToolKind.Read, 1,
            "最近导入的资产(按添加时间倒序)",
            Json([("limit", "integer", "条数上限,默认 20")], [])),
        W("list_favorites", AiToolKind.Read, 1,
            "收藏的资产列表", Json([("limit", "integer", "条数上限,默认 20")], [])),
        W("list_videos", AiToolKind.Read, 1,
            "图库里的视频资产列表", Json([("limit", "integer", "条数上限,默认 20")], [])),
        W("list_months", AiToolKind.Read, 2,
            "月份分布:每月资产数(yyyy-MM)", Json([], [])),
        W("list_photos_by_month", AiToolKind.Read, 2,
            "某月资产列表", Json([("month", "string", "yyyy-MM"), ("limit", "integer", "条数上限,默认 20")],
                ["month"])),
        W("list_keywords", AiToolKind.Read, 3,
            "全库关键词与使用次数(含端侧标签),按次数倒序", Json([], [])),
        W("list_deleted", AiToolKind.Read, 2,
            "回收站内容(可恢复)", Json([("limit", "integer", "条数上限,默认 20")], [])),
        W("list_albums", AiToolKind.Read, 1,
            "全部相簿与张数", Json([], [])),
        W("get_album_photos", AiToolKind.Read, 1,
            "相簿内容列表(相簿名或 ID)",
            Json([("album", "string", "相簿名或 ID"), ("limit", "integer", "条数上限,默认 20")], ["album"])),
        W("list_smart_albums", AiToolKind.Read, 3,
            "智能相簿规则列表(条件与张数)", Json([], [])),
        W("preview_smart_album", AiToolKind.Read, 3,
            "按智能相簿规则预览命中的资产",
            Json([("name", "string", "智能相簿名"), ("limit", "integer", "条数上限,默认 20")], ["name"])),
        W("get_analysis_tags", AiToolKind.Read, 2,
            "某资产的端侧识别标签与得分(SigLIP2 零样本)",
            Json([("id", "string", "资产 ID")], ["id"])),
        W("get_ai_progress", AiToolKind.Read, 3,
            "端侧分析进度:已分析/总数与未分析样本", Json([], [])),
        W("find_by_sha256", AiToolKind.Read, 3,
            "按 SHA-256 查资产是否已入库(查重)",
            Json([("sha", "string", "十六进制 SHA-256")], ["sha"])),
        W("get_duplicates_report", AiToolKind.Read, 3,
            "重复文件报告:同 SHA-256 的资产分组", Json([], [])),
        W("list_large_files", AiToolKind.Read, 3,
            "按体积倒序的大文件列表(清理候选)",
            Json([("min_mb", "integer", "体积下限 MB,默认 100"), ("limit", "integer", "条数上限,默认 20")], [])),
        W("get_watch_history", AiToolKind.Read, 3,
            "播放进度列表(影片与图库视频混排,键即播放键)", Json([], [])),
        W("get_storage_overview", AiToolKind.Read, 3,
            "存储统计:图库总体积/类型分布/最大文件", Json([], [])),

        // —— 图库·写(15) ——
        W("play_media", AiToolKind.Write, 1,
            "播放影片或视频(按标题/文件名匹配后起播,网盘键走云缓存管线)",
            Json([("query", "string", "标题或文件名关键词")], ["query"])),
        W("favorite_photos", AiToolKind.Write, 1,
            "批量收藏或取消收藏",
            Json([("ids", "array of string", "资产 ID 列表"), ("favorite", "boolean", "true 收藏 false 取消")],
                ["ids", "favorite"])),
        W("tag_photos", AiToolKind.Write, 1,
            "批量加关键词",
            Json([("ids", "array of string", "资产 ID 列表"), ("keyword", "string", "要加的关键词")],
                ["ids", "keyword"])),
        W("remove_keyword", AiToolKind.Write, 3,
            "批量移除关键词",
            Json([("ids", "array of string", "资产 ID 列表"), ("keyword", "string", "要移除的关键词")],
                ["ids", "keyword"])),
        W("add_to_album", AiToolKind.Write, 1,
            "把资产加入相簿,相簿不存在时先创建",
            Json([("album", "string", "相簿名"), ("ids", "array of string", "资产 ID 列表")],
                ["album", "ids"])),
        W("remove_from_album", AiToolKind.Write, 2,
            "把资产移出相簿(不动资产本体)",
            Json([("album", "string", "相簿名或 ID"), ("ids", "array of string", "资产 ID 列表")],
                ["album", "ids"])),
        W("create_album", AiToolKind.Write, 2,
            "创建相簿", Json([("name", "string", "相簿名")], ["name"])),
        W("rename_album", AiToolKind.Write, 3,
            "重命名相簿",
            Json([("album", "string", "相簿名或 ID"), ("new_name", "string", "新名称")],
                ["album", "new_name"])),
        W("delete_album", AiToolKind.Write, 2,
            "删除相簿(只删相簿,资产不动)", Json([("album", "string", "相簿名或 ID")], ["album"]),
            AiToolRisk.High),
        W("set_album_cover", AiToolKind.Write, 3,
            "设置相簿封面",
            Json([("album", "string", "相簿名或 ID"), ("asset_id", "string", "封面资产 ID")],
                ["album", "asset_id"])),
        W("create_smart_album", AiToolKind.Write, 3,
            "创建智能相簿(条件:类型/收藏/关键词/月份)",
            Json([("name", "string", "智能相簿名"), ("kind", "string", "Image 或 Video,可空"),
                    ("favorite", "boolean", "只看收藏,可空"), ("keyword", "string", "关键词条件,可空"),
                    ("month", "string", "yyyy-MM 条件,可空")], ["name"])),
        W("delete_smart_album", AiToolKind.Write, 3,
            "删除智能相簿规则", Json([("name", "string", "智能相簿名")], ["name"])),
        W("delete_photos", AiToolKind.Write, 1,
            "把资产移入回收站(软删除,可恢复)",
            Json([("ids", "array of string", "资产 ID 列表")], ["ids"]), AiToolRisk.High),
        W("restore_photos", AiToolKind.Write, 3,
            "从回收站恢复资产",
            Json([("ids", "array of string", "资产 ID 列表")], ["ids"])),
        W("run_health_check", AiToolKind.Write, 3,
            "运行图库体检:模糊/超大视频/相似/重复/损坏五项(每张图解码一次,大库耗时)",
            Json([], [])),

        // —— 影院·只读(10) ——
        W("search_movies", AiToolKind.Read, 1,
            "按标题搜索影片(含网盘与剧集归组),返回播放键",
            Json([("query", "string", "标题关键词")], ["query"])),
        W("get_movie_detail", AiToolKind.Read, 1,
            "影片详情:年份/评分/简介/类型/演员;剧集附分集列表",
            Json([("query", "string", "标题关键词")], ["query"])),
        W("list_series", AiToolKind.Read, 2,
            "剧集列表(按系列归组与集数)", Json([], [])),
        W("list_episodes", AiToolKind.Read, 1,
            "某剧集的分集列表(季/集/文件键)",
            Json([("series", "string", "剧名关键词")], ["series"])),
        W("list_movies_by_genre", AiToolKind.Read, 2,
            "按类型筛选影片(刮削后有类型)",
            Json([("genre", "string", "类型名,如 Sci-Fi/Animation"), ("limit", "integer", "条数上限,默认 20")],
                ["genre"])),
        W("list_favorite_movies", AiToolKind.Read, 3,
            "收藏的影片列表", Json([], [])),
        W("list_recent_movies", AiToolKind.Read, 2,
            "最近入库的影片", Json([("limit", "integer", "条数上限,默认 20")], [])),
        W("get_cinema_resume", AiToolKind.Read, 3,
            "影院继续观看:有播放进度的影片与百分比", Json([], [])),
        W("list_unmatched_movies", AiToolKind.Read, 3,
            "未刮削(TMDB 未匹配)的影片清单", Json([], [])),
        W("list_missing_art", AiToolKind.Read, 3,
            "缺海报/背景图的影片清单", Json([], [])),

        // —— 影院·写(4) ——
        W("play_episode", AiToolKind.Write, 1,
            "播放剧集的某一集;不指定季/集时播第一个匹配",
            Json([("series", "string", "剧名关键词"), ("season", "integer", "季号,可空"),
                    ("episode", "integer", "集号,可空")], ["series"])),
        W("favorite_movie", AiToolKind.Write, 2,
            "收藏或取消收藏影片",
            Json([("query", "string", "标题关键词"), ("favorite", "boolean", "true 收藏 false 取消")],
                ["query", "favorite"])),
        W("rescan_cinema", AiToolKind.Write, 3,
            "重扫图库根目录入库新片(已匹配行不动;长任务)",
            Json([], [])),
        W("remove_movie_from_library", AiToolKind.Write, 3,
            "从影院库移除条目(不动文件本体;series=true 移除整部剧)",
            Json([("query", "string", "标题或文件路径"), ("series", "boolean", "true 连分集一起移除")],
                ["query"]), AiToolRisk.High),

        // —— 网络资源·只读(5) ——
        W("list_resource_sources", AiToolKind.Read, 2,
            "已添加的资源站点列表", Json([], [])),
        W("search_resource", AiToolKind.Read, 1,
            "站点内搜索影片(直连苹果 CMS 接口)",
            Json([("query", "string", "标题关键词"), ("source", "string", "站点名/ID/地址,缺省用第一个"),
                    ("page", "integer", "页码,默认 1")], ["query"])),
        W("get_resource_detail", AiToolKind.Read, 1,
            "资源详情与分集播放列表",
            Json([("vod_id", "string", "资源 ID(搜索结果里给的 vod_id)"), ("source", "string", "站点名/ID/地址,缺省用第一个")],
                ["vod_id"])),
        W("get_resource_categories", AiToolKind.Read, 3,
            "站点的分类目录", Json([("source", "string", "站点名/ID/地址,缺省用第一个")], [])),
        W("list_bookmarks", AiToolKind.Read, 2,
            "稍后看书签列表", Json([("limit", "integer", "条数上限,默认 20")], [])),

        // —— 网络资源·写(5) ——
        W("play_resource", AiToolKind.Write, 1,
            "播放资源的某一集;episode 用序号(1 起)或标题,缺省播第一集",
            Json([("vod_id", "string", "资源 ID(搜索结果里给的 vod_id)"), ("episode", "string", "集序号或标题,可空"),
                    ("source", "string", "站点名/ID/地址,可空")], ["vod_id"])),
        W("bookmark_resource", AiToolKind.Write, 2,
            "把资源加入稍后看(name 缺省时自动取详情)",
            Json([("vod_id", "string", "资源 ID(搜索结果里给的 vod_id)"), ("name", "string", "资源名,可空"),
                    ("source", "string", "站点名/ID/地址,可空")], ["vod_id"])),
        W("remove_bookmark", AiToolKind.Write, 3,
            "移除稍后看书签",
            Json([("vod_id", "string", "资源 ID(搜索结果里给的 vod_id)"), ("source", "string", "站点名/ID/地址,可空")],
                ["vod_id"])),
        W("add_resource_source", AiToolKind.Write, 3,
            "添加资源站点(外部端点,接口地址自己把关)",
            Json([("name", "string", "站点名"), ("api_url", "string", "苹果 CMS 接口地址")],
                ["name", "api_url"]), AiToolRisk.High),
        W("delete_resource_source", AiToolKind.Write, 3,
            "删除资源站点", Json([("source", "string", "站点名或 ID")], ["source"]), AiToolRisk.High),

        // —— 电视·只读(5) ——
        W("list_playlists", AiToolKind.Read, 1,
            "播放列表(源)清单与频道数", Json([], [])),
        W("search_channels", AiToolKind.Read, 1,
            "按台名或分组搜索频道",
            Json([("query", "string", "台名或分组关键词"), ("limit", "integer", "条数上限,默认 10")],
                ["query"])),
        W("get_epg_now", AiToolKind.Read, 1,
            "电子节目单:某台正在播与下一档;不给台名则给某源全部台的现在播放",
            Json([("channel", "string", "台名关键词,可空"), ("playlist", "string", "源名或 ID,可空")], [])),
        W("list_favorite_channels", AiToolKind.Read, 3,
            "收藏频道列表", Json([("playlist", "string", "源名或 ID,可空")], [])),
        W("list_recent_channels", AiToolKind.Read, 3,
            "最近观看的频道",
            Json([("playlist", "string", "源名或 ID,可空"), ("limit", "integer", "条数上限,默认 10")], [])),

        // —— 电视·写(2) ——
        W("favorite_channel", AiToolKind.Write, 3,
            "收藏或取消收藏频道",
            Json([("query", "string", "台名关键词"), ("favorite", "boolean", "true 收藏 false 取消")],
                ["query", "favorite"])),
        // —— 音乐·只读 ——
        W("search_music", AiToolKind.Read, 1,
            "搜曲目:标题/艺术家/专辑/流派",
            Json([("query", "string", "关键词"), ("limit", "integer", "条数上限,默认 20")],
                ["query"])),
        W("list_radio_stations", AiToolKind.Read, 1,
            "电台站点列表(可按名称/分组过滤)",
            Json([("query", "string", "关键词,可空"), ("limit", "integer", "条数上限,默认 30")], [])),
        W("music_stats", AiToolKind.Read, 2,
            "音乐库总览:曲目数/专辑数/歌手数/电台源与站点数", Json([], [])),
        W("music_albums", AiToolKind.Read, 2,
            "音乐库专辑归组(专辑名/艺术家/曲目数)",
            Json([("limit", "integer", "条数上限,默认 30")], [])),
        W("music_artists", AiToolKind.Read, 2,
            "音乐库歌手归组(艺术家/曲目数/专辑数)",
            Json([("limit", "integer", "条数上限,默认 30")], [])),
        W("list_favorite_tracks", AiToolKind.Read, 3,
            "收藏的曲目列表", Json([], [])),
        // —— 音乐·写 ——
        W("play_music", AiToolKind.Write, 1,
            "播放曲目。给 query:按标题/艺术家搜索,命中整列连播;给 file(search_music / list_favorite_tracks 返回的路径):"
            + "精确播这一首,可带同列的 queue(整列入队、从 file 起播)",
            Json([("query", "string", "歌名/艺术家关键词;与 file 二选一"),
                  ("file", "string", "要起播的那一首的 file 路径,可空"),
                  ("queue", "array of string", "同一次返回里的 file 列表(整列入队、从 file 起播),可空")], [])),
        W("toggle_favorite_music", AiToolKind.Write, 2,
            "收藏/取消收藏曲目(按多数态反向)",
            Json([("query", "string", "歌名/艺术家关键词")], ["query"])),
        W("add_radio_source", AiToolKind.Write, 3,
            "添加电台 M3U 源(外部端点,地址自己把关)",
            Json([("name", "string", "源名"), ("url", "string", "M3U 地址")],
                ["name", "url"]), AiToolRisk.High),
        W("remove_radio_source", AiToolKind.Write, 3,
            "删除电台源及其站点",
            Json([("name", "string", "源名或 ID")], ["name"]), AiToolRisk.High),
        W("list_music_playlists", AiToolKind.Read, 1,
            "歌单列表(名称与曲目数;注意与电视播放列表 list_playlists 区分) ",
            Json([("limit", "integer", "条数上限,默认 30")], [])),
        W("create_playlist", AiToolKind.Write, 2,
            "建歌单并收歌(可从最常听/收藏取曲)",
            Json([("name", "string", "歌单名"), ("from", "string", "most-played / favorites,可空"),
                ("limit", "integer", "收歌上限,默认 20")],
                ["name"])),
        W("add_track_to_playlist", AiToolKind.Write, 2,
            "按关键词把匹配曲目收进歌单",
            Json([("query", "string", "歌名/歌手关键词"), ("name", "string", "目标歌单名"),
                ("limit", "integer", "收歌上限,默认 3")],
                ["query", "name"])),
        W("play_online_music", AiToolKind.Write, 1,
            "在线搜歌并整列连播(需已配置搜歌音源)",
            Json([("query", "string", "歌名/歌手关键词")], ["query"])),
        W("queue_info", AiToolKind.Read, 1,
            "当前播放队列(条目与正在播放标记)",
            Json([], [])),
        W("queue_next", AiToolKind.Write, 1,
            "切到队列下一首",
            Json([], [])),
        W("queue_previous", AiToolKind.Write, 1,
            "切回队列上一首",
            Json([], [])),

        W("play_channel", AiToolKind.Write, 1,
            "播放电视频道(直播流)",
            Json([("query", "string", "台名关键词")], ["query"])),
    ];

    private static AiToolSpec W(string name, AiToolKind kind, int priority, string description,
        string parameters, AiToolRisk risk = AiToolRisk.Normal) =>
        new(new AiToolDef(name, description, parameters), kind, risk, (AiToolPriority)priority);

    internal static string Json((string Name, string Type, string Description)[] properties, string[]? required = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            writer.WriteStartObject("properties");
            foreach (var (name, type, description) in properties)
            {
                writer.WriteStartObject(name);
                if (type.StartsWith("array of ", StringComparison.Ordinal))
                {
                    // 标准展开:{"type":"array","items":{"type":"…"}}。云端模型宽容,
                    // Ollama 要把 schema 编译成语法树,非标准类型会让整个请求 400。
                    writer.WriteString("type", "array");
                    writer.WriteStartObject("items");
                    writer.WriteString("type", type["array of ".Length..]);
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteString("type", type);
                }

                writer.WriteString("description", description);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            if (required is { Length: > 0 })
            {
                writer.WriteStartArray("required");
                foreach (var name in required)
                {
                    writer.WriteStringValue(name);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
