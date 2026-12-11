namespace CVideo.Infrastructure.Mcp;

/// <summary>
/// MCP 写操作确认门:外部 AI 客户端要改图库数据时,先过这一关。
/// App 侧实现弹窗(App 装好了窗口依赖),测试用 AllowAll / DenyAll。
/// </summary>
public interface IMcpConfirmationGate
{
    /// <summary>返回 true 放行;false 拒绝(拒绝会记入审计并给客户端回错误)。</summary>
    Task<bool> ConfirmAsync(string tool, string target);
}

/// <summary>无 UI 场景的默认门:全部放行(确认逻辑由调用方的 RequireConfirmation 开关控制)。</summary>
public sealed class AllowAllConfirmationGate : IMcpConfirmationGate
{
    public static readonly AllowAllConfirmationGate Instance = new();

    public Task<bool> ConfirmAsync(string tool, string target) => Task.FromResult(true);
}

/// <summary>测试用:全部拒绝。</summary>
public sealed class DenyAllConfirmationGate : IMcpConfirmationGate
{
    public static readonly DenyAllConfirmationGate Instance = new();

    public Task<bool> ConfirmAsync(string tool, string target) => Task.FromResult(false);
}
