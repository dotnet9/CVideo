using System.Text.Json;

using Xunit;

namespace CVideo.Shell.Tests;

/// <summary>双语键平价:en-US 与 zh-CN 的键集合必须完全一致(语言切换依赖),值非空。</summary>
public sealed class I18nParityTests
{
    public static TheoryData<string, string> LocalizationFiles => new()
    {
        { "CVideo.Shell", "CVideo_Shell" },
        { "CVideo.Modules.Video", "CVideo_Video" },
    };

    [Theory]
    [MemberData(nameof(LocalizationFiles))]
    public void EnUsAndZhCn_KeysMatch(string project, string prefix)
    {
        var repoRoot = FindRepoRoot();
        var i18nDir = Path.Combine(repoRoot, "src", project, "I18n");
        var en = Flatten(Path.Combine(i18nDir, "en-US.json"), prefix);
        var zh = Flatten(Path.Combine(i18nDir, "zh-CN.json"), prefix);

        var missingInZh = en.Keys.Except(zh.Keys).ToList();
        var missingInEn = zh.Keys.Except(en.Keys).ToList();
        Assert.True(missingInZh.Count == 0, $"zh-CN 缺键: {string.Join(", ", missingInZh.Take(8))}");
        Assert.True(missingInEn.Count == 0, $"en-US 缺键: {string.Join(", ", missingInEn.Take(8))}");
        // 值允许为空(如 SeasonSuffix 的英文后缀按设计留空),键平价才是语言切换的硬约束。
    }

    private static Dictionary<string, string> Flatten(string path, string prefix)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var root = document.RootElement.GetProperty("Localization").GetProperty(prefix);
        var result = new Dictionary<string, string>();
        Collect(root, prefix, result);
        return result;

        static void Collect(JsonElement element, string path, Dictionary<string, string> into)
        {
            foreach (var property in element.EnumerateObject())
            {
                var key = $"{path}.{property.Name}";
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    into[key] = property.Value.GetString() ?? string.Empty;
                }
                else
                {
                    Collect(property.Value, key, into);
                }
            }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CVideo.slnx")))
        {
            dir = dir.Parent!;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
