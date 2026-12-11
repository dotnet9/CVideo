using System.Security.Cryptography;

namespace CVideo.Infrastructure.TV;

/// <summary>
/// 台标缓存:按 URL 的 FNV-1a 短哈希落盘到图库旁挂目录,跨启动稳定。
/// 命中直接回文件路径;未命中由调用方取字节后 Write 填充。
/// </summary>
public sealed class TvLogoCache
{
    private readonly string _cacheDir;

    public TvLogoCache(string cacheDir)
    {
        _cacheDir = cacheDir;
        Directory.CreateDirectory(cacheDir);
    }

    /// <summary>缓存文件路径(不一定已存在)。</summary>
    public string PathFor(string logoUrl)
    {
        var extension = Path.GetExtension(
            new Uri(logoUrl).AbsolutePath is { Length: > 0 } p ? p : logoUrl);
        if (string.IsNullOrEmpty(extension) || extension.Length > 5)
        {
            extension = ".img";
        }

        return Path.Combine(_cacheDir, Fnv1a64(logoUrl) + extension);
    }

    public bool TryGetCached(string logoUrl, out string path)
    {
        path = PathFor(logoUrl);
        return File.Exists(path);
    }

    /// <summary>把已取得的台标字节写入缓存;返回文件路径。</summary>
    public string Write(string logoUrl, byte[] bytes)
    {
        var path = PathFor(logoUrl);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>与参考实现一致的 FNV-1a 64 短哈希(十六进制)。</summary>
    public static string Fnv1a64(string value)
    {
        ulong hash = 0xcbf29ce484222325;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(value))
        {
            hash ^= b;
            hash *= 0x100000001b3;
        }

        return hash.ToString("x", System.Globalization.CultureInfo.InvariantCulture);
    }
}
