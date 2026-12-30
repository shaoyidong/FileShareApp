using FileShare.LocalSend;
using FileShare.Presentation;
using Moq;
using Xunit;
using FileShare.Presentation.LocalSend;

namespace FileShare.Core.Tests.Presentation;

public class LocalSendPeerRegistryTests
{
    private static LocalSendPeer Peer(string id, string ip, string alias = "Peer") =>
        LocalSendPeer.Create(id, alias, ip, 53317, usesHttps: true, "fp");

    [Fact]
    public void SetGetRemove_AndCount_TrackPeersById()
    {
        var registry = new LocalSendPeerRegistry();
        var peer = Peer("localsend:a", "192.168.1.10");

        registry.Set(peer);

        Assert.Equal(1, registry.Count);
        Assert.Same(peer, registry.Get("localsend:a"));
        Assert.Null(registry.Get("missing"));
        Assert.Null(registry.Get(null));

        var updated = peer with { Alias = "Renamed" };
        registry.Set(updated);
        Assert.Equal(1, registry.Count);
        Assert.Equal("Renamed", registry.Get("localsend:a")!.Alias);

        Assert.True(registry.Remove("localsend:a"));
        Assert.False(registry.Remove("localsend:a"));
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void FindByIp_MatchesCaseInsensitively_AndSkipsBlankIp()
    {
        var registry = new LocalSendPeerRegistry();
        registry.Set(Peer("localsend:a", "192.168.1.10"));
        registry.Set(Peer("localsend:b", "FE80::1"));

        Assert.Equal("localsend:a", registry.FindByIp("192.168.1.10")!.DeviceId);
        Assert.Null(registry.FindByIp(" 192.168.1.10 "));
        Assert.Equal("localsend:b", registry.FindByIp("fe80::1")!.DeviceId);
        Assert.Null(registry.FindByIp("10.0.0.1"));
        Assert.Null(registry.FindByIp(""));
        Assert.Null(registry.FindByIp(null));
    }

    [Fact]
    public void SnapshotAndClear_ReturnDetachedView()
    {
        var registry = new LocalSendPeerRegistry();
        registry.Set(Peer("localsend:a", "192.168.1.10"));

        var snapshot = registry.Snapshot();
        registry.Set(Peer("localsend:b", "192.168.1.11"));
        registry.Clear();

        Assert.Single(snapshot);
        Assert.Equal(0, registry.Count);
    }
}

public class LocalSendProbeTests
{
    private static readonly LocalSendPeer Result = LocalSendPeer.Create(
        "localsend:peer", "Phone", "192.168.1.20", 53317, usesHttps: true, "fp");

    private static Mock<ILocalSendInteropHost> RunningHost(out Mock<ILocalSendInteropHost> mock)
    {
        mock = new Mock<ILocalSendInteropHost>();
        mock.SetupGet(h => h.IsRunning).Returns(true);
        return mock;
    }

    [Fact]
    public async Task ReturnsNull_WhenHostMissingStoppedOrInputBlank()
    {
        var stopped = new Mock<ILocalSendInteropHost>();
        stopped.SetupGet(h => h.IsRunning).Returns(false);
        var running = RunningHost(out _);

        Assert.Null(await LocalSendProbe.TryProbeAsync(null, "192.168.1.20", 53317, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(await LocalSendProbe.TryProbeAsync(stopped.Object, "192.168.1.20", 53317, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(await LocalSendProbe.TryProbeAsync(running.Object, "  ", 53317, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(await LocalSendProbe.TryProbeAsync(running.Object, "http://", 53317, cancellationToken: TestContext.Current.CancellationToken));
        running.Verify(
            h => h.ProbePeerAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task UsesDefaultPort_WhenInputHasNoPort()
    {
        var host = RunningHost(out _);
        host.Setup(h => h.ProbePeerAsync("192.168.1.20", 53317, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result);

        var peer = await LocalSendProbe.TryProbeAsync(host.Object, " 192.168.1.20 ", 53317, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Same(Result, peer);
    }

    [Fact]
    public async Task UsesExplicitPort_WhenPresent()
    {
        var host = RunningHost(out _);
        host.Setup(h => h.ProbePeerAsync("192.168.1.20", 5400, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result);

        var peer = await LocalSendProbe.TryProbeAsync(host.Object, "192.168.1.20:5400", 53317, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Same(Result, peer);
        host.Verify(h => h.ProbePeerAsync("192.168.1.20", 5400, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SwallowsProbeException_AndReturnsNull()
    {
        var host = RunningHost(out _);
        host.Setup(h => h.ProbePeerAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        Assert.Null(await LocalSendProbe.TryProbeAsync(host.Object, "192.168.1.20", 53317, cancellationToken: TestContext.Current.CancellationToken));
    }
}
