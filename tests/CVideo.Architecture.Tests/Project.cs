namespace CVideo.Architecture.Tests;

/// <summary>一个工程:名字、csproj 路径、直接引用的工程名、在不在 src/ 下(tests/ 下只有跨产品的工具与测试)。</summary>
public sealed record Project(string Name, string Path, IReadOnlyList<string> References, bool UnderSrc);
