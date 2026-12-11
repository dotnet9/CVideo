using System.Security.Cryptography;

namespace CVideo.Infrastructure.Mcp;

/// <summary>MCP Bearer 令牌:32 字节随机数的 hex 形式(64 字符)。</summary>
public static class McpTokenGenerator
{
    public static string Generate()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
