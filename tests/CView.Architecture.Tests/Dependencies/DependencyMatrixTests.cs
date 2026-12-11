using Xunit;

namespace CVideo.Architecture.Tests.Dependencies;

/// <summary>
/// 工程边界:每个工程只许引用依赖矩阵点名的工程(可拆性的守门——越界引用直接红,将来按层拆仓才快)。
/// </summary>
public sealed class DependencyMatrixTests
{
    private static readonly ProjectGraph Graph = ProjectGraph.Load(RepoRoot.Locate());

    [Theory]
    [InlineData("CVideo.Core", new string[0])]
    [InlineData("CVideo.Playback", new[] { "CVideo.Core" })]
    [InlineData("CVideo.Content", new[] { "CVideo.Core", "CVideo.Playback" })]
    [InlineData("CVideo.Infrastructure", new[] { "CVideo.Core", "CVideo.Playback", "CVideo.Content" })]
    [InlineData("CVideo.Shell", new[] { "CVideo.Core", "CVideo.Playback", "CVideo.Content", "CVideo.Infrastructure" })]
    [InlineData("CVideo.Modules.Video", new[] { "CVideo.Core", "CVideo.Playback", "CVideo.Content", "CVideo.Infrastructure", "CVideo.Shell" })]
    [InlineData("CVideo.App", new[] { "CVideo.Shell", "CVideo.Modules.Video" })]
    public void Project_OnlyReferencesWhatTheMatrixAllows(string project, string[] allowed)
    {
        Assert.True(Graph.Projects.ContainsKey(project), $"仓库里缺少工程 {project}");

        var offenders = Graph.Projects[project].References
            .Where(reference => !allowed.Contains(reference))
            .ToList();

        Assert.True(offenders.Count == 0, $"{project} 越界引用 {string.Join(", ", offenders)}(依赖矩阵)");
    }
}
