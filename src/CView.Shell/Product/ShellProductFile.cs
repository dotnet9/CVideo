using System.Text.Json;
using CVideo.Shell.ViewModels;
using CVideo.Shell.ViewModels;
using System.Text.Json.Serialization;

namespace CVideo.Shell.Product;

/// <summary>
/// 产品配置文件(product.json):品牌/模块集/端口/配色/推荐模型全部外置,
/// 安装后输出到用户数据目录,用户可编辑;代码零硬编码。
/// </summary>
public sealed class ShellProductFile
{
    public string Id { get; set; } = "";
    public string Brand { get; set; } = "";
    public string ChineseName { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string WelcomeTagline { get; set; } = "";
    public string WelcomeOpenLabel { get; set; } = "";
    public string WelcomeCreateLabel { get; set; } = "";
    public string WelcomeHint { get; set; } = "";
    public string WizardHeadline { get; set; } = "";
    public string DefaultModule { get; set; } = "";
    public string[] AlwaysModules { get; set; } = [];
    public string[] OptionalModules { get; set; } = [];
    public string AccentHex { get; set; } = "#FFC46B";
    public string DefaultAppearance { get; set; } = "light";
    public string DefaultAiApproval { get; set; } = "each";
    public int DefaultMcpPort { get; set; } = 17900;
    public string? AuditPath { get; set; }
    public string? SettingsFallbackPath { get; set; }
    public string? AssetAssembly { get; set; }
    public string RecommendedModelId { get; set; } = "";
    public WizardLabelItem[] WizardLabels { get; set; } = [];

    /// <summary>AI 欢迎页案例卡(title/detail/prompt);缺省用内置默认。</summary>
    public List<WelcomeCaseFile> WelcomeCases { get; set; } = [];

    /// <summary>向导勾选项(JSON 友好的扁平结构)。</summary>
    public sealed class WizardLabelItem
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
    }

    /// <summary>AI 欢迎案例卡条目(JSON 友好的扁平结构);En 字段供英文界面,缺省回落中文。</summary>
    public sealed class WelcomeCaseFile
    {
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Prompt { get; set; } = "";
        public string TitleEn { get; set; } = "";
        public string DetailEn { get; set; } = "";
        public string PromptEn { get; set; } = "";
    }
}

/// <summary>AI 欢迎案例卡:标题/说明/提示词(点按填入输入框)。</summary>
public sealed record ShellWelcomeCase(
    string Title, string Detail, string Prompt,
    string TitleEn = "", string DetailEn = "", string PromptEn = "");

/// <summary>ShellProductFile ⇄ ShellProduct 的双向转换 + 文件加载/用户目录回写。</summary>
public static class ShellProductFileLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        // brand/*/product.json 是 camelCase;不开大小写不敏感会把权威源反序列化成全空(单测抓出的真 bug)。
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 加载产品配置:优先用户数据目录(用户可编辑),缺文件时从应用内置默认复制过去。
    /// </summary>
    /// <param name="embeddedJsonPath">应用输出目录里的 product.json 路径(随包分发)。</param>
    /// <param name="userDataDir">用户数据目录(%LOCALAPPDATA%\CVideo)。</param>
    /// <param name="productId">产品 Id(用于用户目录文件名)。</param>
    public static ShellProduct Load(string embeddedJsonPath, string userDataDir, string productId)
    {
        var userPath = Path.Combine(userDataDir, $"product.{productId}.json");
        var json = ReadWithFallback(embeddedJsonPath, userPath);
        var dto = JsonSerializer.Deserialize<ShellProductFile>(json, JsonOptions)
            ?? throw new InvalidOperationException($"product.{productId}.json 解析失败。");
        EnsureUserCopy(embeddedJsonPath, userPath);
        return ToProduct(dto, userDataDir);
    }

    /// <summary>从 JSON 文本直接构建(测试与 Snaps 用)。</summary>
    public static ShellProduct FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<ShellProductFile>(json, JsonOptions)
            ?? throw new InvalidOperationException("product json 解析失败。");
        return ToProduct(dto, null);
    }
    /// <summary>ShellProduct → JSON(用户目录输出用)。</summary>
    public static string ToJson(ShellProduct product)
    {
        var dto = new ShellProductFile
        {
            Id = product.Id,
            Brand = product.Brand,
            ChineseName = product.ChineseName,
            WindowTitle = product.WindowTitle,
            WelcomeTagline = product.WelcomeTagline,
            WelcomeOpenLabel = product.WelcomeOpenLabel,
            WelcomeCreateLabel = product.WelcomeCreateLabel,
            WelcomeHint = product.WelcomeHint,
            WizardHeadline = product.WizardHeadline,
            DefaultModule = product.DefaultModule,
            AlwaysModules = product.AlwaysModules.ToArray(),
            OptionalModules = product.OptionalModules.ToArray(),
            AccentHex = product.AccentHex,
            DefaultAppearance = product.DefaultAppearance,
            DefaultAiApproval = product.DefaultAiApproval,
            DefaultMcpPort = product.DefaultMcpPort,
            AuditPath = product.AuditPath,
            SettingsFallbackPath = product.SettingsFallbackPath,
            AssetAssembly = product.AssetAssembly,
            RecommendedModelId = product.RecommendedModelId,
            WizardLabels = product.WizardLabels
                .Select(w => new ShellProductFile.WizardLabelItem { Key = w.Key, Label = w.Label })
                .ToArray(),
        };
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    private static ShellProduct ToProduct(ShellProductFile dto, string? userDataDir)
    {
        var wizardLabels = dto.WizardLabels
            .Select(w => (w.Key, w.Label))
            .ToArray();
        return new ShellProduct(
            dto.Id, dto.Brand, dto.WindowTitle,
            dto.WelcomeTagline, dto.WelcomeOpenLabel, dto.WelcomeCreateLabel,
            dto.WelcomeHint, dto.WizardHeadline, dto.DefaultModule,
            dto.AlwaysModules, dto.OptionalModules,
            dto.DefaultMcpPort, dto.AuditPath, dto.SettingsFallbackPath, dto.AssetAssembly)
        {
            ChineseName = dto.ChineseName,
            AccentHex = dto.AccentHex,
            DefaultAppearance = dto.DefaultAppearance,
            DefaultAiApproval = dto.DefaultAiApproval,
            RecommendedModelId = dto.RecommendedModelId,
            DataRoot = userDataDir ?? string.Empty,
            WizardLabels = wizardLabels,
            WelcomeCases = dto.WelcomeCases
                .Select(w => new ShellWelcomeCase(w.Title, w.Detail, w.Prompt, w.TitleEn, w.DetailEn, w.PromptEn))
                .ToArray(),
        };
    }

    /// <summary>内置默认存在但用户目录缺文件时复制过去(更新不覆盖)。</summary>
    private static void EnsureUserCopy(string embeddedPath, string userPath)
    {
        if (!File.Exists(embeddedPath) || File.Exists(userPath))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(userPath)!);
        File.Copy(embeddedPath, userPath);
    }

    private static string ReadWithFallback(string embeddedPath, string userPath)
    {
        if (File.Exists(userPath))
        {
            return File.ReadAllText(userPath);
        }

        if (File.Exists(embeddedPath))
        {
            return File.ReadAllText(embeddedPath);
        }

        throw new FileNotFoundException(
            $"产品配置文件缺失:用户目录 {userPath} 与内置 {embeddedPath} 都不存在。");
    }
}
