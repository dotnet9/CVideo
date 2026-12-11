using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CVideo.Infrastructure.Intelligence;

/// <summary>本地语言模型的一个分文件:视觉模型除了语言部分,还要下 mmproj 投影器。</summary>
public sealed record LocalLlmFile(string Name, long Bytes, IReadOnlyList<string> Urls);

/// <summary>一个模型档位:对应 Ollama 里注册出的一个模型。</summary>
public sealed record LocalLlmOption(
    string Id,
    string Title,
    string Detail,
    string WhenToUse,
    string Speed,
    string Memory,
    IReadOnlyList<LocalLlmFile> Files,
    IReadOnlyDictionary<string, double> Parameters,
    bool UsesBuiltinTemplate)
{
    /// <summary>视觉模型 = 语言 GGUF 之外还有 mmproj 投影器。</summary>
    public bool SupportsVision => Files.Count > 1;

    public long TotalBytes
    {
        get
        {
            long total = 0;
            foreach (var file in Files)
            {
                total += file.Bytes;
            }

            return total;
        }
    }

    /// <summary>体积的人类可读形式,设置页与进度文案共用。</summary>
    public string SizeText => LocalLlmCatalog.BytesText(TotalBytes);

    /// <summary>写进 Modelfile 的 PARAMETER 行,按参数名排序保证确定性。</summary>
    public IReadOnlyList<string> ParameterLines =>
        Parameters.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"PARAMETER {p.Key} {LocalLlmCatalog.ParameterText(p.Value)}")
            .ToList();
}

/// <summary>Ollama 运行时的下载源配置。</summary>
public sealed record LocalLlmRuntimeSpec(string Release, long Bytes, IReadOnlyList<string> Urls);

/// <summary>local-llm.json 的解析结果:运行时 + 档位列表 + 默认档。</summary>
public sealed record LocalLlmCatalogData(
    LocalLlmRuntimeSpec Runtime,
    IReadOnlyList<LocalLlmOption> Options,
    string DefaultModelId);

/// <summary>
/// 本地语言模型下载源清单:随应用分发的 <c>Resources/Models/local-llm.json</c>。
/// 换镜像、升级 Ollama、增删模型档位都只改这个文件,不需要重新编译;
/// 资源缺失或改坏时退回随代码内置的一份源,不让开关直接失效。
/// </summary>
public static class LocalLlmCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>CVideo 同款全局参数:助手上下文 + 几十个工具定义,一次请求常一两万 token,
    /// Ollama 默认 num_ctx 只有 4096,不改会直接报 context size 不够。</summary>
    public static IReadOnlyDictionary<string, double> DefaultParameters { get; } =
        new Dictionary<string, double>
        {
            ["num_ctx"] = 32768,
            ["num_predict"] = 2048,
            ["temperature"] = 0.7,
            ["top_p"] = 0.8,
            ["top_k"] = 20,
        };

    /// <summary>Qwen2.5 用 ChatML 模板;视觉模型(Qwen3-VL 等)必须沿用 GGUF 自带模板,
    /// 自己拼会丢掉图片占位符,模型只能看到文字。</summary>
    public const string ChatMlTemplateBlock =
        """"
        TEMPLATE """<|im_start|>system
        {{ .System }}<|im_end|>
        <|im_start|>user
        {{ .Prompt }}<|im_end|>
        <|im_start|>assistant
        """
        PARAMETER stop "<|im_end|>"
        PARAMETER stop "<|im_start|>"
        """";

    /// <summary>按优先级读清单:显式路径 → 应用输出目录 → 开发期仓库根目录。</summary>
    public static LocalLlmCatalogData Load(string? path = null)
    {
        foreach (var candidate in CandidatePaths(path))
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                if (Parse(File.ReadAllText(candidate)) is { } data)
                {
                    return data;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // 换下一个候选路径;全失败走内置兜底。
            }
        }

        return Fallback();
    }

    internal static IEnumerable<string> CandidatePaths(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            yield return path;
        }

        yield return Path.Combine(AppContext.BaseDirectory, "Resources", "Models", "local-llm.json");
        // 开发期从源码树直接跑时,输出目录可能没有资源副本,回退仓库根目录。
        yield return FindRepoRoot(AppContext.BaseDirectory) is { } repo
            ? Path.Combine(repo, "Resources", "Models", "local-llm.json")
            : string.Empty;
    }

    private static string? FindRepoRoot(string start)
    {
        var dir = new DirectoryInfo(start);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CVideo.slnx")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    public static LocalLlmCatalogData? Parse(string json)
    {
        var root = JsonSerializer.Deserialize<ManifestRoot>(json, JsonOptions);
        if (root?.Runtime?.Urls is not { Count: > 0 } runtimeUrls || string.IsNullOrWhiteSpace(root.Runtime.Release))
        {
            return null;
        }

        var options = new List<LocalLlmOption>();
        foreach (var model in root.Models ?? [])
        {
            var files = new List<LocalLlmFile>();
            foreach (var file in model.Files ?? [])
            {
                var urls = (file.Urls ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).ToList();
                if (urls.Count == 0 || file.Bytes <= 0 || string.IsNullOrWhiteSpace(file.File))
                {
                    continue;
                }

                files.Add(new LocalLlmFile(file.File, file.Bytes, urls));
            }

            if (files.Count == 0 || string.IsNullOrWhiteSpace(model.Id))
            {
                continue;
            }

            // 全局默认参数 + 单模型覆盖,与 CVideo 的合并规则一致。
            var parameters = new Dictionary<string, double>(root.Parameters ?? DefaultParameters);
            foreach (var (key, value) in model.Parameters ?? [])
            {
                parameters[key] = value;
            }

            options.Add(new LocalLlmOption(
                model.Id,
                model.Title ?? model.Id,
                model.Detail ?? string.Empty,
                model.When ?? model.Detail ?? string.Empty,
                model.Speed ?? string.Empty,
                model.Memory ?? string.Empty,
                files,
                parameters,
                // `chatml` 表示内置 ChatML 模板;其余(builtin)沿用 GGUF 自带的对话模板。
                !string.Equals(model.Template, "chatml", StringComparison.OrdinalIgnoreCase)));
        }

        if (options.Count == 0)
        {
            return null;
        }

        var fallbackId = options[0].Id;
        var defaultModel = options.Any(o => o.Id == root.DefaultModel) ? root.DefaultModel! : fallbackId;
        return new LocalLlmCatalogData(
            new LocalLlmRuntimeSpec(root.Runtime.Release, root.Runtime.Bytes, runtimeUrls),
            options,
            defaultModel);
    }

    /// <summary>资源缺失时的内置兜底:与 CVideo 相同的思路,保底一个最小档。</summary>
    public static LocalLlmCatalogData Fallback() => new(
        new LocalLlmRuntimeSpec(
            "v0.40.19",
            0,
            [
                "https://gh-proxy.com/https://github.com/ollama/ollama/releases/download/v0.40.19/ollama-windows-amd64.zip",
                "https://github.com/ollama/ollama/releases/download/v0.40.19/ollama-windows-amd64.zip",
            ]),
        [
            new LocalLlmOption(
                "cvideo-qwen2.5:1.5b",
                "Qwen2.5 1.5B",
                "轻量:纯对话,占用最小",
                "短问答等纯文本小任务",
                "最快",
                "约 1.5 GB",
                [
                    new LocalLlmFile(
                        "qwen2.5-1.5b-instruct-q4_k_m.gguf",
                        1_117_320_736,
                        [
                            "https://modelscope.cn/models/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/master/qwen2.5-1.5b-instruct-q4_k_m.gguf",
                        ]),
                ],
                DefaultParameters,
                UsesBuiltinTemplate: false),
        ],
        "cvideo-qwen2.5:1.5b");

    /// <summary>注册模型的 Modelfile 内容:FROM 各分文件 + 模板 + 参数。</summary>
    public static string BuildModelfile(LocalLlmOption option, IReadOnlyList<string> filePaths)
    {
        var lines = filePaths.Select(p => $"FROM \"{p}\"").ToList();
        if (!option.UsesBuiltinTemplate)
        {
            lines.Add(ChatMlTemplateBlock);
        }

        lines.AddRange(option.ParameterLines);
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>换参数不重下 GGUF 的重建模板:FROM 现有模型再写一遍 PARAMETER。</summary>
    public static string BuildParameterModelfile(LocalLlmOption option) =>
        string.Join("\n", new[] { $"FROM {option.Id}" }.Concat(option.ParameterLines)) + "\n";

    /// <summary>解析 /api/show 返回的 parameters 文本(多空格对齐),看目标参数是否已是期望值。</summary>
    public static bool ParameterMatches(string? parametersText, string key, double value)
    {
        if (string.IsNullOrEmpty(parametersText))
        {
            return true;
        }

        var pattern = $@"(?i)^{Regex.Escape(key)}\s+{Regex.Escape(ParameterText(value))}\s*$";
        foreach (var line in parametersText.Split('\n'))
        {
            if (Regex.IsMatch(line.Trim(), pattern))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>整数值不带小数点(32768 而不是 32768.0),与 Ollama 的参数写法一致。</summary>
    public static string ParameterText(double value) =>
        value == Math.Round(value) ? ((long)value).ToString() : value.ToString();

    public static string BytesText(long bytes)
    {
        if (bytes >= 1 << 30)
        {
            return $"{bytes / (double)(1 << 30):0.#} GB";
        }

        if (bytes >= 1 << 20)
        {
            return $"{bytes / (double)(1 << 20):0.#} MB";
        }

        return $"{bytes / (double)(1 << 10):0.#} KB";
    }

    // ── 清单 DTO(SnakeCaseLower 与文件键名对齐) ─────────────────────────────

    private sealed class ManifestRoot
    {
        public int Version { get; set; }
        public ManifestRuntime? Runtime { get; set; }
        public Dictionary<string, double>? Parameters { get; set; }

        // 清单里是 camelCase,SnakeCaseLower 策略覆盖不到,显式指名。
        [JsonPropertyName("defaultModel")]
        public string? DefaultModel { get; set; }

        public List<ManifestModel>? Models { get; set; }
    }

    private sealed class ManifestRuntime
    {
        public string Release { get; set; } = string.Empty;
        public long Bytes { get; set; }
        public List<string>? Urls { get; set; }
    }

    private sealed class ManifestModel
    {
        public string Id { get; set; } = string.Empty;
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public string? When { get; set; }
        public string? Speed { get; set; }
        public string? Memory { get; set; }
        public string? Template { get; set; }
        public Dictionary<string, double>? Parameters { get; set; }
        public List<ManifestFile>? Files { get; set; }
    }

    private sealed class ManifestFile
    {
        public string File { get; set; } = string.Empty;
        public long Bytes { get; set; }
        public List<string>? Urls { get; set; }
    }
}
