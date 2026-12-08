using Xunit;

namespace CView.Architecture.Tests.Purity;

/// <summary>
/// 共享层与模块的纯净度:算法 / 平台层不引 UI 与媒体内核包;共享层源码不出现产品名(注释豁免);模块之间零互引。
/// </summary>
public sealed class SharedLayerPurityTests
{
    private static readonly string[] Products = ["CVideo"];

    private static readonly string[] SharedLayers =
    [
        "CView.Core", "CView.Playback", "CView.Content", "CView.Infrastructure", "CView.Shell",
    ];

    private static readonly string[] Modules =
    [
        "CView.Modules.Video",
    ];

    private static readonly ProjectGraph Graph = ProjectGraph.Load(RepoRoot.Locate());

    [Theory]
    [InlineData("CView.Core", "Avalonia")]
    [InlineData("CView.Core", "TKCode.Arc")]
    [InlineData("CView.Core", "LibVLCSharp")]
    [InlineData("CView.Content", "Avalonia")]
    [InlineData("CView.Content", "TKCode.Arc")]
    [InlineData("CView.Infrastructure", "Avalonia")]
    [InlineData("CView.Infrastructure", "TKCode.Arc")]
    public void AlgorithmAndPlatformLayers_DoNotTakeUiPackages(string project, string package)
    {
        var text = File.ReadAllText(Graph.Projects[project].Path);

        Assert.DoesNotContain($"Include=\"{package}", text);
    }

    [Theory]
    [InlineData("CView.Core")]
    [InlineData("CView.Playback")]
    [InlineData("CView.Content")]
    [InlineData("CView.Infrastructure")]
    [InlineData("CView.Shell")]
    public void SharedLayers_NeverMentionAProductName(string project)
    {
        var offenders = new List<string>();
        foreach (var file in SourceFiles(project, ".cs", ".axaml"))
        {
            foreach (var (line, index) in File.ReadLines(file).Select((line, index) => (line, index)))
            {
                var code = line.Contains("//") ? line[..line.IndexOf("//")] : line;
                offenders.AddRange(Products.Where(product => code.Contains(product))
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
