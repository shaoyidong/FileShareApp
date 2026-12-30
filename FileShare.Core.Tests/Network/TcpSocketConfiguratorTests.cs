using System.Net;
using System.Net.Sockets;
using FileShare.Core.Network;
using Xunit;

namespace FileShare.Core.Tests.Network;

/// <summary>
/// 入站连接调优守卫：accept 后的套接字必须启用 NoDelay 与 TCP keepalive，
/// 与 LocalSend 上游 <c>TCP_KEEPALIVE</c> 对齐（避免半开连接长期占用连接限额）。
/// </summary>
public class TcpSocketConfiguratorTests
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

        TcpSocketConfigurator.ConfigureAccepted(accepted);

        Assert.True(accepted.NoDelay);
        var keepAlive = accepted.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive);
        Assert.True(Convert.ToBoolean(keepAlive, System.Globalization.CultureInfo.InvariantCulture));
    }
}
