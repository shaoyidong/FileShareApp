using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Services;
using Moq;
using Xunit;

namespace FileShare.Core.Tests.Network;

/// <summary>
/// 发送端在接收方做出「接收 / 拒绝」选择前取消时，接收端应立即收到取消通知并退出待确认状态。
/// </summary>
public class SenderCancelBeforeAcceptTests
{
    private readonly Mock<IPlatformDirectoryService> _mockDirectoryService;
    private readonly string _tempRoot;

    public SenderCancelBeforeAcceptTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FileShareCancelTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _mockDirectoryService = new Mock<IPlatformDirectoryService>();
        _mockDirectoryService.Setup(d => d.GetDownloadsDirectory()).Returns(_tempRoot);
        _mockDirectoryService.Setup(d => d.GetPicturesDirectory()).Returns(_tempRoot);
        _mockDirectoryService.Setup(d => d.GetVideosDirectory()).Returns(_tempRoot);
        _mockDirectoryService.Setup(d => d.GetMusicDirectory()).Returns(_tempRoot);
        _mockDirectoryService.Setup(d => d.GetDocumentsDirectory()).Returns(_tempRoot);
    }

    [Fact]
    public async Task SendFileAsync_SenderCancelsWhileReceiverPending_ReceiverGetsCancelledNotification()
    {
        var ct = TestContext.Current.CancellationToken;
        var receiverPort = GetFreePort();
        using var sender = new TcpFileTransferService(_mockDirectoryService.Object, GetFreePort());
        using var receiver = new TcpFileTransferService(_mockDirectoryService.Object, receiverPort);

        var sourceDirectory = Path.Combine(_tempRoot, "src");
        Directory.CreateDirectory(sourceDirectory);
        var sourceFile = Path.Combine(sourceDirectory, "cancel_" + Guid.NewGuid().ToString("N") + ".bin");
        await File.WriteAllBytesAsync(sourceFile, new byte[4096], ct);

        var requestTcs = new TaskCompletionSource<FileTransferInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedTcs = new TaskCompletionSource<(TransferStatus Status, string? Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completedCount = 0;

        // 接收方：不自动接受，模拟用户正看着确认提示（列表卡片）
        receiver.OnTransferRequestSendAndReceive += info => requestTcs.TrySetResult(info);
        receiver.OnTransferCompleted += (info, message) =>
        {
            if (info.Direction == TransferDirection.Receive)
            {
                Interlocked.Increment(ref completedCount);
                completedTcs.TrySetResult((info.Status, message));
            }
        };

        await receiver.StartAsync();
        await sender.StartAsync();
        try
        {
            var target = new DeviceInfo
            {
                DeviceId = "receiver-device",
                DeviceName = "Receiver",
                DeviceType = DeviceType.Desktop,
                IpAddress = "127.0.0.1",
                Port = receiverPort
            };

            using var sendCts = new CancellationTokenSource();
            var sendTask = sender.SendFileAsync(sourceFile, target, "sender-device", cancellationToken: sendCts.Token);

            var request = await requestTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(TransferStatus.Pending, request.Status);

            // 接收方尚未选择：发送方点「移除」取消（等价于取消发送令牌）
            sendCts.Cancel();
            var sent = await sendTask.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.False(sent);

            // 接收方应很快收到「发送方已取消」，而不是等 60 秒确认超时
            var (status, message) = await completedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(TransferStatus.Cancelled, status);
            Assert.Equal(TransferCancelReasons.SenderCancelled, message);

            // 取消后再点「接收」不得再触发任何传输或二次完成事件
            receiver.HandleTransferRequest(request.TransferId, true, _tempRoot);
            await Task.Delay(300, ct);
            Assert.Equal(1, Volatile.Read(ref completedCount));
            Assert.False(File.Exists(Path.Combine(_tempRoot, Path.GetFileName(sourceFile))));
        }
        finally
        {
            await sender.StopAsync();
            await receiver.StopAsync();
            TryDelete(_tempRoot);
        }
    }

    private static int GetFreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 测试清理失败可忽略
        }
    }
}
