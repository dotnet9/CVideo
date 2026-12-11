using System.Xml.Linq;

namespace CVideo.Architecture.Tests;

/// <summary>仓库里的工程图:src/ 与 tests/ 下每个 csproj 的直接引用,从 ProjectReference 现读。</summary>
public sealed class ProjectGraph
{
    private readonly Dictionary<string, Project> _projects = new(StringComparer.OrdinalIgnoreCase);

    private ProjectGraph(string root)
    {
        foreach (var folder in new[] { Path.Combine(root, "src"), Path.Combine(root, "tests") })
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            {
                var parts = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (parts.Any(part => part is "bin" or "obj"))
                {
                    continue;
                }

                var references = XDocument.Load(file).Descendants("ProjectReference")
                    .Select(reference => Path.GetFileNameWithoutExtension(reference.Attribute("Include")!.Value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var name = Path.GetFileNameWithoutExtension(file);
                _projects[name] = new Project(name, file, references, parts[0] == "src");
            }
        }
    }

    /// <summary>读出仓库的工程图。</summary>
    public static ProjectGraph Load(string root) => new(root);

    /// <summary>工程名 → 工程。</summary>
    public IReadOnlyDictionary<string, Project> Projects => _projects;

    /// <summary>一个工程连同它直接、间接引用的全部工程。</summary>
    public IReadOnlySet<string> Reach(string project)
    {
        var reach = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(project);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!reach.Add(current) || !_projects.TryGetValue(current, out var metadata))
            {
                continue;
            }

            foreach (var reference in metadata.References)
            {
                pending.Push(reference);
            }
        }

        return reach;
    }
}
