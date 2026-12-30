using LocalSend.Core;
using LocalSend.Core.Discovery;
using LocalSend.Core.Http.DtoV2;
using Xunit;

namespace LocalSend.Core.Tests;

public class LocalSendProtocolTests
{
    [Fact]
    public void Defaults_MatchOfficialLocalSend()
    {
        Assert.Equal(53317, LocalSendProtocol.DefaultPort);
        Assert.Equal("224.0.0.167", LocalSendProtocol.MulticastGroup);
        Assert.Equal("2.3", LocalSendProtocol.AnnounceVersion);
    }

    [Fact]
    public void MulticastAndServer_ReuseSharedConstants()
    {
        Assert.Equal(LocalSendProtocol.DefaultPort, MulticastDiscoveryService.DefaultMulticastPort);
        Assert.Equal(LocalSendProtocol.MulticastGroup, MulticastDiscoveryService.DefaultMulticastGroup);
        Assert.Equal(LocalSendProtocol.ServerVersion, ProtocolVersionV2.Version);
        Assert.Equal("2.1", ProtocolVersionV2.Version);
    }
}
