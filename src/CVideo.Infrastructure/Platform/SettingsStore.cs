using System.Text.Json;

namespace CVideo.Infrastructure.Platform;

/// <summary>
/// 应用级持久化设置:最近图库、TMDB 刮削密钥、启用的模块与缩略图档位、AI 助手接口;
/// AiRolePrompt = 角色提示词(≤800 字,空 = 默认);AiPlanMode = 多步任务先出计划卡;
/// Appearance = 深浅外观(light / dark,空 = 产品默认)。
/// 新增字段全部可缺省,旧 JSON 直接兼容。
/// </summary>
public sealed record AppSettings(
    string? LastLibraryPath,
    string? TmdbApiKey = null,
    IReadOnlyList<string>? EnabledModules = null,
    string? ThumbProfile = null,
    string? AiBaseUrl = null,
    string? AiApiKey = null,
    string? AiModel = null,
    bool AiAutoApprove = false,
    string? AiApprovalMode = null,
    string? AiToolMode = null,
    bool LocalLlmEnabled = false,
    string? LocalLlmModel = null,
    bool McpEnabled = false,
    int? McpPort = null,
    string? McpToken = null,
    bool McpRequireConfirmation = true,
    string? AiRolePrompt = null,
    bool AiPlanMode = true,
    string? Language = null,
    bool IntroAutoSkip = true,
    bool AutoNextEpisode = true,
    double Volume = 1.0,
    string MusicPlayMode = "loop",
    bool DeskLyricsEnabled = false,
    double DeskLyricsX = -1,
    double DeskLyricsY = -1,
    double DeskLyricsFontSize = 17,
    double WindowX = 0,
    double WindowY = 0,
    double WindowWidth = 0,
    double WindowHeight = 0,
    int EqualizerPreset = -1,
    string QueueSnapshot = "",
    bool DeskLyricsLocked = false,
    string? Appearance = null)
{
    /// <summary>模块全开(未配置时)。</summary>
    public static readonly string[] AllModules = ["gallery", "tv", "cinema", "resources", "netcinema", "ai", "music"];

    /// <summary>生效的启用模块;空配置按全开。</summary>
    public IReadOnlyList<string> Modules => EnabledModules is { Count: > 0 } list ? list : AllModules;
}

/// <summary>
/// JSON 文件存取;文件损坏时回退默认值,不让坏文件挡住启动。
/// 分产品设置文件:首启缺文件时可回落读旧版统一 settings.json(基础段迁移,保存写新文件)。
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly string? _fallbackPath;
    private readonly int _defaultMcpPort;

    public SettingsStore(string filePath, string? fallbackPath = null, int defaultMcpPort = 17900)
    {
        _filePath = filePath;
        _fallbackPath = fallbackPath;
        _defaultMcpPort = defaultMcpPort;
    }

    /// <summary>设置文件所在目录(= 产品数据目录;播放缓存等派生数据挂这底下)。</summary>
    public string Directory => System.IO.Path.GetDirectoryName(_filePath)!;

    public AppSettings Load()
    {
        try
        {
            var path = File.Exists(_filePath) ? _filePath : _fallbackPath;
            if (path is null || !File.Exists(path))
            {
                return new AppSettings(null) { McpPort = _defaultMcpPort };
            }

            var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings(null);
            // 没存过 MCP 端口时按产品默认(三个产品并行跑 MCP 不撞端口)。
            return loaded.McpPort is null or 0 ? loaded with { McpPort = _defaultMcpPort } : loaded;
        }
        catch (JsonException)
        {
            return new AppSettings(null) { McpPort = _defaultMcpPort };
        }
    }

    public void Save(AppSettings settings)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        File.WriteAllText(_filePath, JsonSerializer.Serialize(settings, Options));
    }
}
