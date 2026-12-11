using CVideo.Infrastructure.Caching;
using Xunit;

namespace CVideo.Infrastructure.Tests.Caching;

/// <summary>进程内缓存(Microsoft.Extensions.Caching.Memory 门面):值往返、超容量收缩。纯托管无反射,AOT/跨平台安全。</summary>
public sealed class MemoryStoreTests
{
    [Fact]
    public void RoundTrip()
    {
        var store = new MemoryStore(8);

        store.Set("a", "alpha");
        store.Set("b", new byte[] { 1, 2, 3 });

        Assert.Equal("alpha", store.Get<string>("a"));
        Assert.Equal([1, 2, 3], store.Get<byte[]>("b"));
        Assert.Null(store.Get<string>("missing"));
    }

    [Fact]
    public void CapacityTrims()
    {
        var store = new MemoryStore(2);

        store.Set("k1", "v1");
        store.Set("k2", "v2");
        store.Set("k3", "v3");

        var remaining = new[] { "k1", "k2", "k3" }.Count(k => store.Get<string>(k) is not null);
        Assert.True(remaining <= 2, $"超容量应即时收缩(实际剩 {remaining} 条)");
    }
}
