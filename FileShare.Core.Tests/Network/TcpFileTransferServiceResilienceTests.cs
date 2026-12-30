using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Services;
using Moq;
using Xunit;

namespace FileShare.Core.Tests.Network;

/// <summary>
/// 系统级韧性测试（对照 LocalSend 的 accept_resilience / connection_limit）：
/// 畸形帧不拖垮服务、并发连接限额生效、优雅关闭事件驱动等待且超时后强制中止。
/// </summary>
public class TcpFileTransferServiceResilienceTests : IDisposable
{
    private readonly Mock<IPlatformDirectoryService> _directoryService = new();
    private readonly string _tempRoot;

    public TcpFileTransferServiceResilienceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FileShareResilience_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _directoryService.Setup(d => d.GetDownloadsDirectory()).Returns(_tempRoot);
        _directoryService.Setup(d => d.GetPicturesDirectory()).Returns(_tempRoot);
        _directoryService.Setup(d => d.GetVideosDirectory()).Returns(_tempRoot);
        _directoryService.Setup(d => d.GetMusicDirectory()).Returns(_tempRoot);
        _directoryService.Setup(d => d.GetDocumentsDirectory()).Returns(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // 清理失败不影响测试结果
        }
        GC.SuppressFinalize(this);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public async Task MalformedFrameLength_ClosesConnection_AndServiceRemainsHealthy(int frameLength)
    {
        var receiverPort = GetFreePort();
        using var receiver = new TcpFileTransferService(_directoryService.Object, receiverPort);
        var received = new TaskCompletionSource<TransferStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.OnTransferRequestSendAndReceive += info => receiver.HandleTransferRequest(info.TransferId, true, _tempRoot);
        receiver.OnTransferCompleted += (info, _) => received.TrySetResult(info.Status);
        await receiver.StartAsync();

        // 发送畸形长度头：服务应断开该连接但不崩溃
        using (var badClient = new TcpClient())
        {
            await badClient.ConnectAsync(IPAddress.Loopback, receiverPort, TestContext.Current.CancellationToken);
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, frameLength);
            await badClient.GetStream().WriteAsync(header, TestContext.Current.CancellationToken);
        }

        await WaitUntilAsync(() => receiver.ActiveTransfers == 0);

        // 随后的正常传输必须仍然成功
        var senderPort = GetFreePort();
        using var sender = new TcpFileTransferService(_directoryService.Object, senderPort);
        await sender.StartAsync();
        var sourceFile = Path.Combine(_tempRoot, "resilience_" + Guid.NewGuid().ToString("N") + ".bin");
        var data = new byte[32 * 1024];
        Random.Shared.NextBytes(data);
        await File.WriteAllBytesAsync(sourceFile, data, TestContext.Current.CancellationToken);

        var target = new DeviceInfo
        {
            DeviceId = "receiver",
            DeviceName = "Receiver",
            DeviceType = DeviceType.Desktop,
            IpAddress = "127.0.0.1",
            Port = receiverPort
        };

        var ok = await sender.SendFileAsync(sourceFile, target, "sender", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(ok);
        Assert.Equal(TransferStatus.Completed, await received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var saved = Path.Combine(_tempRoot, Path.GetFileName(sourceFile));
        Assert.Equal(data, await File.ReadAllBytesAsync(saved, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PerIpConnectionLimit_RejectsExcessConnections()
    {
        var port = GetFreePort();
        using var service = new TcpFileTransferService(_directoryService.Object, port);
        await service.StartAsync();

        var clients = new List<TcpClient>();
        try
        {
            // 每 IP 上限 10：先占满 10 个空连接
            for (var i = 0; i < 10; i++)
            {
                var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
                clients.Add(client);
            }

            await WaitUntilAsync(() => service.ActiveTransfers == 10);

            // 第 11 个连接应被限额直接关闭（服务端不进入处理逻辑）
            using var excess = new TcpClient();
            await excess.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
            var firstByte = await excess.GetStream()
                .ReadAsync(new byte[1], TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

            Assert.Equal(0, firstByte);
            Assert.Equal(10, service.ActiveTransfers);
        }
        finally
        {
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }

        await WaitUntilAsync(() => service.ActiveTransfers == 0);
        await service.StopAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task StopAsync_WhenIdle_CompletesImmediately()
    {
        var port = GetFreePort();
        using var service = new TcpFileTransferService(_directoryService.Object, port);
        await service.StartAsync();

        var sw = Stopwatch.StartNew();
        await service.StopAsync(TimeSpan.FromSeconds(5));
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"空闲关闭耗时过长: {sw.Elapsed}");
    }

    [Fact]
    public async Task StopAsync_Timeout_AbortsHangingConnection()
    {
        var port = GetFreePort();
        using var service = new TcpFileTransferService(_directoryService.Object, port);
        await service.StartAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => service.ActiveTransfers > 0);

        var sw = Stopwatch.StartNew();
        await service.StopAsync(TimeSpan.FromMilliseconds(250));
        sw.Stop();

        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(200), $"应等待活跃连接至超时: {sw.Elapsed}");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"超时后不应久等: {sw.Elapsed}");
        // 超时后底层取消令牌应中止驻留连接
        await WaitUntilAsync(() => service.ActiveTransfers == 0);
    }

    [Fact]
    public async Task StopAsync_WakesEarly_WhenLastActiveConnectionCloses()
    {
        var port = GetFreePort();
        using var service = new TcpFileTransferService(_directoryService.Object, port);
        await service.StartAsync();

        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => service.ActiveTransfers > 0);

        var stopTask = service.StopAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(stopTask.IsCompleted, "存在活跃连接时不应立即完成优雅关闭");

        var sw = Stopwatch.StartNew();
        client.Dispose();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"活跃连接结束后应立即唤醒关闭: {sw.Elapsed}");
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                Assert.Fail("条件在超时时间内未满足");
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
