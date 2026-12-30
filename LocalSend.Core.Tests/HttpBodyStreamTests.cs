using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using LocalSend.Core.Http.Server;
using LocalSend.Core.Http.State;
using LocalSend.Core.Model;
using Xunit;

namespace LocalSend.Core.Tests;

/// <summary>
/// HTTP 请求体流与请求头边界测试：
/// 流式解码（Content-Length / chunked + 预读前缀 + chunk-ext + trailer）以及超大请求头拒绝。
/// </summary>
public class HttpBodyStreamTests
{
    [Fact]
    public async Task ContentLengthBodyStream_ReturnsPrefixThenNetworkBytes_AndStopsAtLength()
    {
        var network = new MemoryStream(Encoding.ASCII.GetBytes("world!!!"));
        var prefix = Encoding.ASCII.GetBytes("hello");
        await using var body = new ContentLengthBodyStream(network, prefix, 0, prefix.Length, 10);

        using var ms = new MemoryStream();
        await body.CopyToAsync(ms, TestContext.Current.CancellationToken);

        Assert.Equal("helloworld", Encoding.ASCII.GetString(ms.ToArray()));
        Assert.Equal(0, await body.ReadAsync(new byte[4], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ChunkedBodyStream_DecodesChunksWithExtensionAndTrailer()
    {
        var raw =
            "5;ext=1\r\nhello\r\n" +
            "6\r\n world\r\n" +
            "0\r\nX-Trailer: ignored\r\n\r\n";
        var bytes = Encoding.ASCII.GetBytes(raw);

        // 模拟请求头读取时预读了前 4 字节（"5;ex"），剩余从网络流读取
        const int prefixCount = 4;
        await using var body = new ChunkedBodyStream(
            new MemoryStream(bytes, prefixCount, bytes.Length - prefixCount),
            bytes, 0, prefixCount);

        using var reader = new StreamReader(body, Encoding.ASCII);
        var text = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

        Assert.Equal("hello world", text);
    }

    [Fact]
    public async Task ChunkedBodyStream_ThrowsOnMalformedSizeLine()
    {
        var bytes = Encoding.ASCII.GetBytes("zz\r\ndata\r\n0\r\n\r\n");
        await using var body = new ChunkedBodyStream(new MemoryStream(bytes), bytes, 0, 0);

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            using var ms = new MemoryStream();
            await body.CopyToAsync(ms, TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task ChunkedBodyStream_ThrowsOnPrematureEof()
    {
        var bytes = Encoding.ASCII.GetBytes("a\r\nonly");
        await using var body = new ChunkedBodyStream(new MemoryStream(bytes), bytes, 0, 0);

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            using var ms = new MemoryStream();
            await body.CopyToAsync(ms, TestContext.Current.CancellationToken);
        });
    }

    [Fact]
    public async Task Server_RejectsOversizedHeaders_AndStaysHealthy()
    {
        var port = GetFreePort();
        using var server = new LocalSendServer(
            port: port,
            tlsConfig: null,
            info: new ClientInfo
            {
                Alias = "Header Guard",
                Version = LocalSendProtocol.ServerVersion,
                DeviceType = DeviceType.Desktop,
                Token = "fp"
            },
            v2Config: new ServerConfigV2());

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        var serverTask = server.StartAsync(cts.Token);

        try
        {
            // 发送超过 64KB 的请求头：服务端应直接关闭连接且不崩溃
            using (var raw = new TcpClient())
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        await raw.ConnectAsync(IPAddress.Loopback, port, cts.Token);
                        break;
                    }
                    catch (SocketException) when (attempt < 20)
                    {
                        await Task.Delay(50, cts.Token);
                    }
                }

                var head = "GET /api/localsend/v2/info HTTP/1.1\r\nHost: x\r\nX-Fill: ";
                var oversized = Encoding.ASCII.GetBytes(head + new string('a', 70 * 1024) + "\r\n\r\n");
                await raw.GetStream().WriteAsync(oversized, cts.Token);
                await raw.GetStream().FlushAsync(cts.Token);

                // 服务端不会返回响应，直接关闭连接（未读完的入站数据可能触发 RST，也算正常关闭）
                var buf = new byte[16];
                try
                {
                    var read = await raw.GetStream().ReadAsync(buf, cts.Token);
                    Assert.Equal(0, read);
                }
                catch (Exception ex) when (ex is IOException or SocketException)
                {
                    // 连接被重置：服务端已拒绝并关闭
                }
            }

            // 之后正常请求仍可用
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var json = await http.GetStringAsync($"http://127.0.0.1:{port}/api/localsend/v2/info", cts.Token);
            Assert.Contains("Header Guard", json);
        }
        finally
        {
            cts.Cancel();
            await server.StopAsync();
            try
            {
                await serverTask;
            }
            catch (OperationCanceledException)
            {
                // 正常退出
            }
            catch (SocketException)
            {
                // listener 停止打断 Accept
            }
        }
    }

    private static ushort GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
