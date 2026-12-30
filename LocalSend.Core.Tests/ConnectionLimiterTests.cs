using System.Net;
using LocalSend.Core.Http.Server;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// 与上游 <c>connection_limit.rs</c> 单测一一对应的连接限额守卫：
/// 单 IP 上限、全局上限、IPv4 映射归并、回环豁免、释放归还名额。
/// </summary>
public class ConnectionLimiterTests
{
    private static IPAddress Ip(string value) => IPAddress.Parse(value);

    [Fact]
    public void LimitsConnectionsPerIp()
    {
        var limiter = new ConnectionLimiter(10, 2);
        var a1 = limiter.TryAcquire(Ip("192.168.1.2"));
        var a2 = limiter.TryAcquire(Ip("192.168.1.2"));

        Assert.NotNull(a1);
        Assert.NotNull(a2);
        Assert.Null(limiter.TryAcquire(Ip("192.168.1.2")));

        // 其它对端不受影响
        var b = limiter.TryAcquire(Ip("192.168.1.3"));
        Assert.NotNull(b);

        // 关闭连接释放名额
        a2!.Dispose();
        var a3 = limiter.TryAcquire(Ip("192.168.1.2"));
        Assert.NotNull(a3);
    }

    [Fact]
    public void Ipv4MappedAddressesCountAsTheIpv4Peer()
    {
        var limiter = new ConnectionLimiter(10, 1);
        var a = limiter.TryAcquire(Ip("192.168.1.2"));

        Assert.NotNull(a);
        Assert.Null(limiter.TryAcquire(Ip("::ffff:192.168.1.2")));
    }

    [Fact]
    public void LimitsConnectionsInTotal()
    {
        var limiter = new ConnectionLimiter(2, 2);
        var a = limiter.TryAcquire(Ip("192.168.1.2"));
        var b = limiter.TryAcquire(Ip("fe80::1"));

        Assert.NotNull(a);
        Assert.NotNull(b);
        Assert.Null(limiter.TryAcquire(Ip("192.168.1.4")));

        a!.Dispose();
        var c = limiter.TryAcquire(Ip("192.168.1.4"));
        Assert.NotNull(c);
        Assert.Equal(2, limiter.TotalCount);
    }

    [Fact]
    public void LoopbackPeersOnlyCountTowardsTheTotal()
    {
        var limiter = new ConnectionLimiter(3, 1);
        var permits = new[]
        {
            limiter.TryAcquire(Ip("127.0.0.1")),
            limiter.TryAcquire(Ip("127.0.0.1")),
            limiter.TryAcquire(Ip("::1"))
        };

        Assert.All(permits, Assert.NotNull);
        Assert.Null(limiter.TryAcquire(Ip("127.0.0.1")));

        foreach (var permit in permits)
        {
            permit!.Dispose();
        }

        Assert.Equal(0, limiter.TotalCount);
    }

    [Fact]
    public void PermitDisposeIsIdempotent()
    {
        var limiter = new ConnectionLimiter(2, 1);
        var permit = limiter.TryAcquire(Ip("192.168.1.2"))!;

        permit.Dispose();
        permit.Dispose();

        Assert.Equal(0, limiter.TotalCount);
        Assert.NotNull(limiter.TryAcquire(Ip("192.168.1.2")));
    }

    [Fact]
    public void NullRemoteIpOnlyCountsTowardsTotal()
    {
        var limiter = new ConnectionLimiter(2, 1);
        var first = limiter.TryAcquire(null);
        var second = limiter.TryAcquire(null);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(limiter.TryAcquire(null));
    }
}
