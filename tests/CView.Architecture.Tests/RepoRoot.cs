namespace CView.Architecture.Tests;

/// <summary>仓库根:从测试输出目录向上找到 CView.slnx 的那一层。</summary>
public static class RepoRoot
{
    public static string Locate()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CView.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("找不到仓库根(CView.slnx)。");
    }
}
