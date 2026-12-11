using Microsoft.Extensions.Caching.Memory;

namespace CVideo.Infrastructure.Caching;

/// <summary>
/// 容量受限的进程内缓存(<see cref="MemoryCache"/> 之上的薄门面):
/// 产品生命周期内有效、不落盘;每条目 Size=1、滑动过期,超容量即时收缩。
/// 纯内存表无反射,AOT/跨平台安全。用途:在线搜索结果、封面直链/字节、歌词等网络资源的去重请求
/// (换歌手来回切、重搜同词秒回,QQ 音乐式跟手感)。
/// </summary>
public sealed class MemoryStore
{
    /// <summary>全局共享实例(进程内单例;测试可另起实例隔离键空间)。</summary>
    public static MemoryStore Shared { get; } = new(512);

    private readonly MemoryCache _cache;
    private readonly TimeSpan _slidingTtl;

    public MemoryStore(int capacity, TimeSpan? slidingTtl = null)
    {
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = capacity });
        _slidingTtl = slidingTtl ?? TimeSpan.FromMinutes(30);
    }

    public T? Get<T>(string key) where T : class =>
        _cache.TryGetValue(key, out T? value) ? value : default;

    public void Set<T>(string key, T value) where T : class =>
        _cache.Set(key, value, new MemoryCacheEntryOptions
        {
            Size = 1,
            SlidingExpiration = _slidingTtl,
        });
}
