using System.Xml.Linq;
using Xunit;

namespace CView.Architecture.Tests.Solutions;

/// <summary>
/// 解决方案组织:全仓库解决方案 CView.slnx 装着 src/ 与 tests/ 下的每一个工程;
/// 单产品解决方案(CVideo.slnx)装着、且只装着
/// 「自家产品的引用闭包 + 依赖自家模块的测试与测试支撑件 + 只引用共享层的单测」。
/// 期望集从各 csproj 的 ProjectReference 现算:新增工程漏归、或把别家产品带进单产品解决方案,这里直接红。
/// </summary>
public sealed class SolutionOrganizationTests
{
    private static readonly HashSet<string> SharedLayers = new(StringComparer.OrdinalIgnoreCase)
    {
        "CView.Core",
        "CView.Playback",
        "CView.Content",
        "CView.Infrastructure",
        "CView.Shell",
    };

    private static readonly ProjectGraph Graph = ProjectGraph.Load(RepoRoot.Locate());

    [Fact]
    public void FullSolution_ListsEveryProjectUnderSrcAndTests()
    {
        var listed = ProjectsOf("CView.slnx");

        Assert.Equal(Graph.Projects.Keys.Order(StringComparer.OrdinalIgnoreCase), listed.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("CVideo", "CView.Modules.Video")]
    public void ProductSolution_ContainsExactlyItsOwnProjects(string product, string module)
    {
        var expected = new HashSet<string>(Graph.Reach(product + ".App"), StringComparer.OrdinalIgnoreCase);
        foreach (var (name, project) in Graph.Projects)
        {
            // tests/ 下的 Checks / Snaps 是跨三产品的守门工具,只归全仓库解决方案。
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
