using LocalSend.Core.Util;
using Xunit;

namespace LocalSend.Core.Tests;

public class LruCacheTests
{
    [Fact]
    public void Constructor_RejectsNonPositiveCapacity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LruCache<string, int>(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LruCache<string, int>(-1));
    }

    [Fact]
    public void Put_EvictsLeastRecentlyUsedEntry()
    {
        var cache = new LruCache<string, int>(2);
        cache.Put("a", 1);
        cache.Put("b", 2);

        cache.Put("c", 3);

        Assert.Equal(2, cache.Count);
        Assert.Equal(0, cache.Get("a"));
        Assert.Equal(2, cache.Get("b"));
        Assert.Equal(3, cache.Get("c"));
#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(new[] { "c", "b" }, cache.Select(kv => kv.Key));
#pragma warning restore CA1861 // 不要将常量数组作为参数
    }

    [Fact]
    public void Get_PromotesEntry_ButPeekDoesNot()
    {
        var cache = new LruCache<string, int>(2);
        cache.Put("a", 1);
        cache.Put("b", 2);

        Assert.Equal(1, cache.Get("a")); // a 变为最新
        cache.Put("c", 3);              // 应淘汰 b

        Assert.Equal(0, cache.Get("b"));

        // Peek 不改变热度：cache 现在是 c(新), a(旧)
        Assert.Equal(1, cache.Peek("a"));
        cache.Put("d", 4);              // 仍应淘汰 a
        Assert.Equal(0, cache.Peek("a"));
        Assert.Equal(3, cache.Peek("c"));
    }

    [Fact]
    public void Put_ExistingKey_UpdatesValueAndPromotes()
    {
        var cache = new LruCache<string, int>(2);
        cache.Put("a", 1);
        cache.Put("b", 2);

        cache.Put("a", 10); // 更新并提升 a
        cache.Put("c", 3);  // 淘汰 b

        Assert.Equal(10, cache.Get("a"));
        Assert.Equal(0, cache.Get("b"));
        Assert.Equal(3, cache.Get("c"));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Remove_ReturnsWhetherKeyExisted()
    {
        var cache = new LruCache<string, int>(2);
        cache.Put("a", 1);

        Assert.True(cache.Remove("a"));
        Assert.False(cache.Remove("a"));
        Assert.Equal(0, cache.Get("a"));
        Assert.Equal(0, cache.Count);
    }
}
