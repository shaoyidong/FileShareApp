using FileShare.Core.Network;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace FileShare.Core.Tests.Network;

public class ConnectionLimiterTests
{
    private static ConnectionLimiter Create(int maxConcurrent = 10, int maxPerIp = 2) =>
        new(maxConcurrent, maxPerIp, NullLogger.Instance);

    [Fact]
    public void Constructor_RejectsInvalidLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionLimiter(0, 1, NullLogger.Instance));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConnectionLimiter(1, 0, NullLogger.Instance));
        Assert.Throws<ArgumentNullException>(() => new ConnectionLimiter(1, 1, null!));
    }

    [Fact]
    public void TryAcquire_EnforcesGlobalLimit_AndReleasesOnDispose()
    {
        using var limiter = Create(maxConcurrent: 2, maxPerIp: 10);

        var first = limiter.TryAcquire("10.0.0.1");
        var second = limiter.TryAcquire("10.0.0.2");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(limiter.TryAcquire("10.0.0.3"));

        first!.Dispose();
        var replacement = limiter.TryAcquire("10.0.0.3");
        Assert.NotNull(replacement);

        replacement!.Dispose();
        second!.Dispose();
    }

    [Fact]
    public void TryAcquire_EnforcesPerIpLimit_WithoutBlockingOtherIps()
    {
        using var limiter = Create(maxConcurrent: 10, maxPerIp: 2);

        var first = limiter.TryAcquire("192.168.1.10");
        var second = limiter.TryAcquire("192.168.1.10");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(limiter.TryAcquire("192.168.1.10"));
        Assert.NotNull(limiter.TryAcquire("192.168.1.11"));

        first!.Dispose();
        var again = limiter.TryAcquire("192.168.1.10");
        Assert.NotNull(again);

        again!.Dispose();
        second!.Dispose();
    }

    [Fact]
    public void DoubleDispose_OnlyReleasesOnce()
    {
        using var limiter = Create(maxConcurrent: 2, maxPerIp: 10);

        var lease = limiter.TryAcquire("10.0.0.1")!;
        lease.Dispose();
        lease.Dispose();

        var second = limiter.TryAcquire("10.0.0.2");
        var third = limiter.TryAcquire("10.0.0.3");
        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.Null(limiter.TryAcquire("10.0.0.4"));

        second!.Dispose();
        third!.Dispose();
    }

    [Fact]
    public void UnknownIp_IsLimitedOnlyGlobally()
    {
        using var limiter = Create(maxConcurrent: 3, maxPerIp: 1);

        var first = limiter.TryAcquire(null);
        var second = limiter.TryAcquire(null);
        var third = limiter.TryAcquire(null);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.Null(limiter.TryAcquire(null));

        first!.Dispose();
        second!.Dispose();
        third!.Dispose();
    }
}
