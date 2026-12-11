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
}
