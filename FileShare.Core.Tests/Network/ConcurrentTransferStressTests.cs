using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Services;
using Moq;
using Xunit;

namespace FileShare.Core.Tests.Network;

/// <summary>
/// 并发压力与资源回收测试（对照 LocalSend 的 stress_send 场景）：
/// 多个发送端同时向同一接收端传文件，验证全部成功、内容逐字节一致、
/// 活跃连接计数归零且累计收发字节数准确，覆盖 Channel 背压与停止信号在真实并发下的行为。
/// </summary>
public class ConcurrentTransferStressTests : IDisposable
{
    private const int ConcurrentTransfers = 8;
    private const int BaseFileSize = 256 * 1024;

    private readonly Mock<IPlatformDirectoryService> _directoryService = new();
    private readonly string _tempRoot;
    private readonly string _sourceDir;
    private readonly string _receiveDir;

    public ConcurrentTransferStressTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FileShareStress_" + Guid.NewGuid().ToString("N"));
        _sourceDir = Path.Combine(_tempRoot, "source");
        _receiveDir = Path.Combine(_tempRoot, "receive");
        Directory.CreateDirectory(_sourceDir);
        Directory.CreateDirectory(_receiveDir);
        _directoryService.Setup(d => d.GetDownloadsDirectory()).Returns(_receiveDir);
        _directoryService.Setup(d => d.GetPicturesDirectory()).Returns(_receiveDir);
        _directoryService.Setup(d => d.GetVideosDirectory()).Returns(_receiveDir);
        _directoryService.Setup(d => d.GetMusicDirectory()).Returns(_receiveDir);
        _directoryService.Setup(d => d.GetDocumentsDirectory()).Returns(_receiveDir);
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

    [Fact]
    public async Task ConcurrentSenders_AllComplete_AndResourcesAreReleased()
    {
        var receiverPort = GetFreePort();
        using var receiver = new TcpFileTransferService(_directoryService.Object, receiverPort);
        var completedCount = 0;
        var failedCount = 0;

        receiver.OnTransferRequestSendAndReceive += info =>
            receiver.HandleTransferRequest(info.TransferId, true, _receiveDir);
        receiver.OnTransferCompleted += (info, _) =>
        {
            if (info.Status == TransferStatus.Completed)
            {
                Interlocked.Increment(ref completedCount);
            }
            else
            {
                Interlocked.Increment(ref failedCount);
            }
        };
        await receiver.StartAsync();

        var target = new DeviceInfo
        {
            DeviceId = "receiver-device",
            DeviceName = "Receiver",
            DeviceType = DeviceType.Desktop,
            IpAddress = "127.0.0.1",
            Port = receiverPort
        };

        var files = new List<(string Path, byte[] Data)>(ConcurrentTransfers);
        for (var i = 0; i < ConcurrentTransfers; i++)
        {
            // 每份文件大小略有差异，避免所有连接同步抵达同一读写节奏
            var data = new byte[BaseFileSize + i * 1024];
            Random.Shared.NextBytes(data);
            var path = Path.Combine(_sourceDir, $"stress_{i}_{Guid.NewGuid():N}.bin");
            await File.WriteAllBytesAsync(path, data, TestContext.Current.CancellationToken);
            files.Add((path, data));
        }

        var senders = new List<TcpFileTransferService>(ConcurrentTransfers);
        try
        {
            for (var i = 0; i < ConcurrentTransfers; i++)
            {
                var sender = new TcpFileTransferService(_directoryService.Object, GetFreePort());
                senders.Add(sender);
                await sender.StartAsync();
            }

            // 8 个发送端并发发起传输（每 IP 上限 10，处于限额内）
            var results = await Task.WhenAll(senders.Select((sender, i) =>
                sender.SendFileAsync(files[i].Path, target, $"sender-{i}",
                    cancellationToken: TestContext.Current.CancellationToken)));

            Assert.All(results, Assert.True);
            await WaitUntilAsync(() =>
                Volatile.Read(ref completedCount) == ConcurrentTransfers
                && receiver.ActiveTransfers == 0);
            Assert.Equal(0, Volatile.Read(ref failedCount));

            var expectedTotal = files.Sum(f => (long)f.Data.Length);
            Assert.True(receiver.TotalBytesReceived >= expectedTotal,
                $"TotalBytesReceived={receiver.TotalBytesReceived} 应 >= {expectedTotal}");
            Assert.True(senders.Sum(s => s.TotalBytesSent) >= expectedTotal,
                $"TotalBytesSent={senders.Sum(s => s.TotalBytesSent)} 应 >= {expectedTotal}");

            foreach (var (path, data) in files)
            {
                var saved = Path.Combine(_receiveDir, Path.GetFileName(path));
                Assert.True(File.Exists(saved), $"应收到文件: {saved}");
                Assert.Equal(data, await File.ReadAllBytesAsync(saved, TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            foreach (var sender in senders)
            {
                await sender.StopAsync(TimeSpan.FromSeconds(2));
                sender.Dispose();
            }

            await receiver.StopAsync(TimeSpan.FromSeconds(2));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(timeoutMs);
        while (!condition())
        {
            await Task.Delay(10, cts.Token);
        }
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
