using System.Net;
using System.Net.Sockets;
using LocalSend.Core.Http.Server;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// 入站连接调优守卫：与上游 <c>packages/core/src/http/server/mod.rs</c> 的
/// <c>set_nodelay</c> / <c>TCP_KEEPALIVE</c> 行为对齐。
/// </summary>
public class AcceptedSocketConfiguratorTests
{
    [Fact]
    public async Task ConfigureAccepted_EnablesNoDelayAndKeepAlive()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var client = new TcpClient();
        var connectTask = client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
        using var accepted = await listener.AcceptSocketAsync(TestContext.Current.CancellationToken);
        await connectTask;

        AcceptedSocketConfigurator.ConfigureAccepted(accepted);

        Assert.True(accepted.NoDelay);
        var keepAlive = accepted.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive);
        Assert.True(Convert.ToBoolean(keepAlive, System.Globalization.CultureInfo.InvariantCulture));
    }
}
