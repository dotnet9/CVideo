using System.Xml.Linq;
using Xunit;

namespace CVideo.Architecture.Tests.Solutions;

/// <summary>
/// CVideo 独立仓库的解决方案只包含本产品引用闭包、对应测试与共享层测试。
/// 期望集从各 csproj 的 ProjectReference 现算:新增工程漏归或引入无关工程时直接失败。
/// </summary>
public sealed class SolutionOrganizationTests
{
    private static readonly HashSet<string> SharedLayers = new(StringComparer.OrdinalIgnoreCase)
    {
        "CVideo.Core",
        "CVideo.Playback",
        "CVideo.Content",
        "CVideo.Infrastructure",
        "CVideo.Shell",
    };

    private static readonly ProjectGraph Graph = ProjectGraph.Load(RepoRoot.Locate());

    [Fact]
    public void ProductSolution_ContainsExactlyItsOwnProjects()
    {
        const string product = "CVideo";
        const string module = "CVideo.Modules.Video";
        var expected = new HashSet<string>(Graph.Reach(product + ".App"), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, project) in Graph.Projects)
        {
            var isOwnTest = project.UnderSrc && Graph.Reach(name).Contains(module);
            var isSharedTest = project.UnderSrc && project.Name.EndsWith(".Tests", StringComparison.Ordinal)
                && project.References.All(SharedLayers.Contains);
            if (isOwnTest || isSharedTest)
            {
                expected.Add(name);
            }
        }

        Assert.Equal(expected.Order(StringComparer.OrdinalIgnoreCase), ProjectsOf(product + ".slnx").Order(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>解决方案文件里列着的工程名。</summary>
    private static IReadOnlySet<string> ProjectsOf(string solution) =>
        XDocument.Load(Path.Combine(RepoRoot.Locate(), solution)).Descendants("Project")
            .Select(project => Path.GetFileNameWithoutExtension(project.Attribute("Path")!.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Repository_HasNoLegacyProductIdentifiers()
    {
        // Keep migration compatibility data encoded without reintroducing the former product name.
        const string legacyProductToken = "C" + "View";
        var root = RepoRoot.Locate();
        var ignoredDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", "bin", "obj", ".vs", "TestResults", "artifacts", "node_modules",
        };
        var textExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".csproj", ".slnx", ".props", ".targets", ".json", ".md", ".xml",
            ".yml", ".yaml", ".css", ".axaml", ".awaui", ".html", ".js", ".ts",
            ".py", ".ps1", ".sh", ".tt", ".ttinclude", ".resx", ".config", ".toml",
            ".ini", ".sql", ".txt", ".svg",
        };

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file);
            if (relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(ignoredDirectories.Contains))
            {
                continue;
            }

            if (relative.Contains(legacyProductToken, StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(relative);
                continue;
            }

            if (!textExtensions.Contains(Path.GetExtension(file)) && Path.GetFileName(file) is not
                (".gitignore" or ".gitattributes" or ".editorconfig" or "Dockerfile" or "Makefile"))
            {
                continue;
            }

            if (new FileInfo(file).Length > 2 * 1024 * 1024)
            {
                continue;
            }

            var text = File.ReadAllText(file);
            if (text.Contains(legacyProductToken, StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(relative);
            }
        }

        Assert.True(violations.Count == 0,
            "Repository must not contain the former product identifier: " + string.Join(", ", violations));
    }
}
