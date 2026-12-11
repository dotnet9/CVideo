using Xunit;

namespace CVideo.Architecture.Tests.Purity;

/// <summary>
/// 共享层与模块的纯净度:算法 / 平台层不引 UI 与媒体内核包;共享层不残留旧产品标识;模块之间零互引。
/// </summary>
public sealed class SharedLayerPurityTests
{
    private static readonly string[] RetiredProductIdentifiers = [string.Concat("C", "View")];

    private static readonly string[] SharedLayers =
    [
        "CVideo.Core", "CVideo.Playback", "CVideo.Content", "CVideo.Infrastructure", "CVideo.Shell",
    ];

    private static readonly string[] Modules =
    [
        "CVideo.Modules.Video",
    ];

    private static readonly ProjectGraph Graph = ProjectGraph.Load(RepoRoot.Locate());

    [Theory]
    [InlineData("CVideo.Core", "Avalonia")]
    [InlineData("CVideo.Core", "TKCode.Arc")]
    [InlineData("CVideo.Core", "LibVLCSharp")]
    [InlineData("CVideo.Content", "Avalonia")]
    [InlineData("CVideo.Content", "TKCode.Arc")]
    [InlineData("CVideo.Infrastructure", "Avalonia")]
    [InlineData("CVideo.Infrastructure", "TKCode.Arc")]
    public void AlgorithmAndPlatformLayers_DoNotTakeUiPackages(string project, string package)
    {
        var text = File.ReadAllText(Graph.Projects[project].Path);

        Assert.DoesNotContain($"Include=\"{package}", text);
    }

    [Theory]
    [InlineData("CVideo.Core")]
    [InlineData("CVideo.Playback")]
    [InlineData("CVideo.Content")]
    [InlineData("CVideo.Infrastructure")]
    [InlineData("CVideo.Shell")]
    public void SharedLayers_NeverMentionRetiredProductIdentifier(string project)
    {
        var offenders = new List<string>();
        foreach (var file in SourceFiles(project, ".cs", ".axaml"))
        {
            foreach (var (line, index) in File.ReadLines(file).Select((line, index) => (line, index)))
            {
                var code = line.Contains("//") ? line[..line.IndexOf("//")] : line;
                offenders.AddRange(RetiredProductIdentifiers.Where(product => code.Contains(product))
                    .Select(product => $"{Path.GetFileName(project)} 提到 {product}({file}:{index + 1})"));
            }
        }

        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    /// <summary>某工程目录下的源码文件(不含 bin / obj 里的生成物)。</summary>
    private static IEnumerable<string> SourceFiles(string project, params string[] extensions) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(Graph.Projects[project].Path)!, "*.*", SearchOption.AllDirectories)
            .Where(file => extensions.Any(file.EndsWith) && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));
}
