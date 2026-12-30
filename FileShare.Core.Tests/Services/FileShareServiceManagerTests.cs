using FileShare.Core.Crypto;
using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Network;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using Moq;
using Xunit;

namespace FileShare.Core.Tests.Services;

/// <summary>
/// 测试 FileShareServiceManager 的编排逻辑。
/// <para>
/// 通过 <see cref="FileShareServiceDependencies"/> 注入替身协作者，
/// 验证事件转发、历史落库、探测/扫描结果合并与命令委托，不绑定真实端口。
/// </para>
/// </summary>
public class FileShareServiceManagerTests
{
    private const string LocalDeviceId = "local-device-id";

    private readonly Mock<IPlatformDirectoryService> _directoryService = new();
    private readonly Mock<IDatabaseService> _databaseService = new();
    private readonly FakeDiscoveryCoordinator _discovery = new();
    private readonly FakeFileTransferService _transfer = new();
    private readonly FakeProbeService _probe = new();
    private readonly FakeSubnetScanner _scanner = new();

    public FileShareServiceManagerTests()
    {
        _databaseService.Setup(db => db.GetOrCreateDeviceId()).Returns(LocalDeviceId);
        _databaseService
            .Setup(db => db.AddSingleReceiveHistoryAsync(It.IsAny<ReceiveHistoryEntity>()))
            .ReturnsAsync(true);
    }

    private FileShareServiceManager CreateManager(
        string deviceName = "Test Device",
        DeviceType deviceType = DeviceType.Desktop,
        int transferPort = AppSettings.DefaultTransferPort,
        bool tlsEnabled = false)
    {
        var options = new FileShareServiceManagerOptions
        {
            DeviceName = deviceName,
            DeviceType = deviceType,
            TransferPort = transferPort,
            TlsEnabled = tlsEnabled
        };

        var dependencies = new FileShareServiceDependencies
        {
            Discovery = _discovery,
            FileTransfer = _transfer,
            Probe = _probe,
            SubnetScanner = _scanner
        };

        return new FileShareServiceManager(options, _directoryService.Object, _databaseService.Object, dependencies: dependencies);
    }

    [Fact]
    public void Constructor_InitializesLocalDeviceInfoFromOptions()
    {
        var manager = CreateManager("My Device", DeviceType.Mobile, 5400, tlsEnabled: true);

        var local = manager.GetLocalDeviceInfo();

        Assert.Equal(LocalDeviceId, local.DeviceId);
        Assert.Equal("My Device", local.DeviceName);
        Assert.Equal(DeviceType.Mobile, local.DeviceType);
        Assert.Equal(5400, local.Port);
        Assert.True(local.SupportsTls);
    }

    [Theory]
    [InlineData(DeviceType.Desktop)]
    [InlineData(DeviceType.Mobile)]
    [InlineData(DeviceType.Tablet)]
    public void Constructor_SupportsDifferentDeviceTypes(DeviceType deviceType)
    {
        var manager = CreateManager(deviceType: deviceType);

        Assert.Equal(deviceType, manager.GetLocalDeviceInfo().DeviceType);
    }

    [Fact]
    public async Task StartServicesAsync_StartsDiscovery_Announces_AndStartsTransfer()
    {
        var manager = CreateManager();

        await manager.StartServicesAsync();

        Assert.True(_discovery.StartCalled);
        Assert.True(_discovery.AnnounceCalled);
        Assert.True(_transfer.StartCalled);
    }

    [Fact]
    public async Task StopServicesAsync_StopsDiscoveryAndTransfer()
    {
        var manager = CreateManager();

        await manager.StopServicesAsync();

        Assert.True(_discovery.StopCalled);
        Assert.True(_transfer.StopCalled);
    }

    [Fact]
    public async Task RefreshDevicesAsync_SendsServiceQuery()
    {
        var manager = CreateManager();

        await manager.RefreshDevicesAsync();

        Assert.True(_discovery.QueryCalled);
    }

    [Fact]
    public void HandleTransferRequest_ForwardsToTransferService()
    {
        var manager = CreateManager();

        manager.HandleTransferRequest("t-1", true, "/save/here");

        Assert.Equal(("t-1", true, "/save/here"), _transfer.LastHandleRequest);
    }

    [Fact]
    public void CancelTransfer_ForwardsToTransferService()
    {
        var manager = CreateManager();

        manager.CancelTransfer("t-1");

        Assert.Equal("t-1", _transfer.LastCancelledTransferId);
    }

    [Fact]
    public void DiscoveryEvents_AreForwarded()
    {
        var manager = CreateManager();
        var discovered = new List<DeviceInfo>();
        var removed = new List<string>();
        manager.OnDeviceDiscovered += discovered.Add;
        manager.OnDeviceRemoved += removed.Add;
        var device = new DeviceInfo { DeviceId = "peer-1", DeviceName = "Peer", IpAddress = "192.168.1.2" };

        _discovery.RaiseDiscovered(device);
        _discovery.RaiseRemoved("peer-1");

        Assert.Same(device, Assert.Single(discovered));
        Assert.Equal("peer-1", Assert.Single(removed));
    }

    [Fact]
    public void TransferEvents_AreForwarded()
    {
        var manager = CreateManager();
        var requestEvents = 0;
        var progressEvents = 0;
        var completedEvents = 0;
        manager.OnTransferRequestSendAndReceive += _ => requestEvents++;
        manager.OnTransferProgressUpdated += _ => progressEvents++;
        manager.OnTransferCompleted += (_, _) => completedEvents++;
        var info = NewTransferInfo(TransferStatus.Transferring);

        _transfer.RaiseRequest(info);
        _transfer.RaiseProgress(info);
        _transfer.RaiseCompleted(info, null);

        Assert.Equal(1, requestEvents);
        Assert.Equal(1, progressEvents);
        Assert.Equal(1, completedEvents);
    }

    [Fact]
    public void TransferCompleted_RecordsReceiveHistory_WithSavedNameAndPeerInfo()
    {
        var manager = CreateManager();
        ReceiveHistoryEntity? recorded = null;
        _databaseService
            .Setup(db => db.AddSingleReceiveHistoryAsync(It.IsAny<ReceiveHistoryEntity>()))
            .Callback<ReceiveHistoryEntity>(entity => recorded = entity)
            .ReturnsAsync(true);
        var info = NewTransferInfo(TransferStatus.Completed);
        info.FileName = "report.pdf";
        info.SavedFileName = "report (1).pdf";
        info.SavePath = "/tmp/downloads";
        info.SenderId = "peer-1";
        info.SenderDeviceName = "Peer Device";

        _transfer.RaiseCompleted(info, null);

        Assert.NotNull(recorded);
        Assert.Equal("peer-1", recorded!.PeerId);
        Assert.Equal("Peer Device", recorded.PeerName);
        Assert.Equal("report (1).pdf", recorded.FileName);
        Assert.Equal(TransferStatus.Completed, recorded.Status);
        Assert.Equal(TransferDirection.Receive, recorded.Direction);
        Assert.Equal("/tmp/downloads", recorded.SavePath);
    }

    [Fact]
    public void TransferCompleted_FailedSend_KeepsSourcePathInHistory()
    {
        var manager = CreateManager();
        ReceiveHistoryEntity? recorded = null;
        _databaseService
            .Setup(db => db.AddSingleReceiveHistoryAsync(It.IsAny<ReceiveHistoryEntity>()))
            .Callback<ReceiveHistoryEntity>(entity => recorded = entity)
            .ReturnsAsync(true);
        var info = NewTransferInfo(TransferStatus.Failed);
        info.Direction = TransferDirection.Send;
        info.ReceiverId = "peer-1";
        info.FilePath = "/src/photo.jpg";

        _transfer.RaiseCompleted(info, "连接超时");

        Assert.NotNull(recorded);
        Assert.Equal("peer-1", recorded!.PeerId);
        Assert.Equal("/src/photo.jpg", recorded.FilePath);
        Assert.Equal("连接超时", recorded.ErrorMessage);
    }

    [Fact]
    public async Task ConnectByAddressAsync_InjectsProbedDevice_AndFillsDefaultPort()
    {
        _probe.Result = new DeviceInfo { DeviceId = "peer-1", DeviceName = "Peer", IpAddress = "192.168.1.20", Port = 0 };
        var manager = CreateManager(transferPort: 5400);

        var device = await manager.ConnectByAddressAsync("192.168.1.20", TestContext.Current.CancellationToken);

        Assert.NotNull(device);
        Assert.Equal(5400, device!.Port);
        Assert.Same(device, _discovery.InjectedDevice);
    }

    [Fact]
    public async Task ConnectByAddressAsync_WhenUnreachable_ReturnsNull_AndDoesNotInject()
    {
        _probe.Result = null;
        var manager = CreateManager();

        var device = await manager.ConnectByAddressAsync("192.168.1.99", TestContext.Current.CancellationToken);

        Assert.Null(device);
        Assert.Null(_discovery.InjectedDevice);
    }

    [Fact]
    public async Task ScanSubnetAsync_InjectsEveryDevice_WithDefaultPort()
    {
        _scanner.Devices = new List<DeviceInfo>
        {
            new() { DeviceId = "p1", DeviceName = "P1", IpAddress = "192.168.1.10", Port = 0 },
            new() { DeviceId = "p2", DeviceName = "P2", IpAddress = "192.168.1.11", Port = 6000 }
        };
        var manager = CreateManager(transferPort: 5400);

        var devices = await manager.ScanSubnetAsync("192.168.1.0/24", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, devices.Count);
#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(new[] { "p1", "p2" }, _discovery.InjectedDevices.Select(d => d.DeviceId));
#pragma warning restore CA1861 // 不要将常量数组作为参数
        Assert.Equal(5400, devices[0].Port);
        Assert.Equal(6000, devices[1].Port);
    }

    [Fact]
    public async Task SendFileAsync_DelegatesWithLocalDeviceId()
    {
        var manager = CreateManager();
        var target = new DeviceInfo { DeviceId = "peer-1", DeviceName = "Peer", IpAddress = "192.168.1.2" };

        var result = await manager.SendFileAsync("/tmp/a.txt", target);

        Assert.True(result);
        Assert.Equal(("/tmp/a.txt", "peer-1", LocalDeviceId), _transfer.LastSendFile);
    }

    [Fact]
    public async Task SendTextMessageAsync_DelegatesWithLocalIdentity()
    {
        var manager = CreateManager("Sender Name");
        var target = new DeviceInfo { DeviceId = "peer-1", DeviceName = "Peer", IpAddress = "192.168.1.2" };

        var result = await manager.SendTextMessageAsync("hello", target, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result);
        Assert.Equal(("hello", "peer-1", LocalDeviceId, "Sender Name"), _transfer.LastSendTextMessage);
    }

    [Fact]
    public async Task SendFilesAsync_ReportsProgress_ForEachFile()
    {
        var manager = CreateManager();
        var target = new DeviceInfo { DeviceId = "peer-1", DeviceName = "Peer", IpAddress = "192.168.1.2" };
        var progress = new CollectingProgress();
        var tempDir = Path.Combine(Path.GetTempPath(), "fileshare-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var first = Path.Combine(tempDir, "a.txt");
        var second = Path.Combine(tempDir, "b.txt");
        await File.WriteAllTextAsync(first, "a", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(second, "b", TestContext.Current.CancellationToken);

        try
        {
            var ok = await manager.SendFilesAsync(new[] { first, second }, target, progress, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(ok);
            Assert.Equal(2, progress.Items.Count);
#pragma warning disable CA1861 // 不要将常量数组作为参数
            Assert.Equal(new[] { 1, 2 }, progress.Items.Select(item => item.Index).OrderBy(x => x));
#pragma warning restore CA1861 // 不要将常量数组作为参数
            Assert.All(progress.Items, item => Assert.True(item.Success));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TrustedDevices_AreEmpty_WhenNoFingerprintStore()
    {
        var manager = CreateManager();

        Assert.Empty(manager.GetTrustedDevices());
        Assert.False(manager.ForgetTrustedDevice("peer-1"));
        manager.ClearTrustedDevices();
    }

    [Fact]
    public async Task Dispose_DoesNotDisposeInjectedCollaborators()
    {
        var manager = CreateManager();

        await manager.DisposeAsync();
        manager.Dispose();

        Assert.False(_discovery.Disposed);
        Assert.False(_transfer.Disposed);
    }

    private static FileTransferInfo NewTransferInfo(TransferStatus status) => new()
    {
        TransferId = "t-1",
        FileName = "file.bin",
        FileSize = 100,
        TransferredSize = 0,
        Status = status,
        SenderId = "peer-1",
        ReceiverId = LocalDeviceId,
        Direction = TransferDirection.Receive
    };

    private sealed class CollectingProgress : IProgress<FileSendProgress>
    {
        public List<FileSendProgress> Items { get; } = new();

        public void Report(FileSendProgress value) => Items.Add(value);
    }

    private sealed class FakeDiscoveryCoordinator : IDeviceDiscoveryCoordinator
    {
        public bool StartCalled { get; private set; }
        public bool StopCalled { get; private set; }
        public bool AnnounceCalled { get; private set; }
        public bool QueryCalled { get; private set; }
        public bool Disposed { get; private set; }
        public DeviceInfo? InjectedDevice { get; private set; }
        public List<DeviceInfo> InjectedDevices { get; } = new();

        public event Action<DeviceInfo>? OnDeviceDiscovered;
        public event Action<string>? OnDeviceRemoved;

        public Task<bool> StartAsync()
        {
            StartCalled = true;
            return Task.FromResult(true);
        }

        public Task StopAsync()
        {
            StopCalled = true;
            return Task.CompletedTask;
        }

        public Task SendServiceQueryAsync()
        {
            QueryCalled = true;
            return Task.CompletedTask;
        }

        public Task StartAnnounceLoopAsync()
        {
            AnnounceCalled = true;
            return Task.CompletedTask;
        }

        public bool InjectDevice(DeviceInfo device)
        {
            InjectedDevice = device;
            InjectedDevices.Add(device);
            return true;
        }

        public IReadOnlyCollection<DeviceInfo>? GetDiscoveredDevices() => Array.Empty<DeviceInfo>();

        
        public void RaiseDiscovered(DeviceInfo device) => OnDeviceDiscovered?.Invoke(device);

        public void RaiseRemoved(string deviceId) => OnDeviceRemoved?.Invoke(deviceId);

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeFileTransferService : IFileTransferService
    {
        public event Action<FileTransferInfo>? OnTransferRequestSendAndReceive;
        public event Action<FileTransferInfo>? OnTransferProgressUpdated;
        public event Action<FileTransferInfo, string?>? OnTransferCompleted;

        public bool TlsEnabled => false;
        public FingerprintStore? FingerprintStore => null;

        public bool StartCalled { get; private set; }
        public bool StopCalled { get; private set; }
        public bool Disposed { get; private set; }
        public (string TransferId, bool Accept, string? SavePath)? LastHandleRequest { get; private set; }
        public string? LastCancelledTransferId { get; private set; }
        public (string FilePath, string TargetId, string SenderId)? LastSendFile { get; private set; }
        public (string Text, string TargetId, string SenderId, string? SenderName)? LastSendTextMessage { get; private set; }

        public Task StartAsync()
        {
            StartCalled = true;
            return Task.CompletedTask;
        }

        public Task StopAsync()
        {
            StopCalled = true;
            return Task.CompletedTask;
        }

        public Task StopAsync(TimeSpan gracefulTimeout)
        {
            StopCalled = true;
            return Task.CompletedTask;
        }

        public void Stop() => StopCalled = true;

        public Task<bool> SendFileAsync(
            string filePath,
            DeviceInfo targetDevice,
            string senderId,
            string? relativePath = null,
            string? fileNameOverride = null,
            string? senderDeviceName = null,
            CancellationToken cancellationToken = default)
        {
            LastSendFile = (filePath, targetDevice.DeviceId, senderId);
            return Task.FromResult(true);
        }

        public Task<bool> SendTextMessageAsync(
            string text,
            DeviceInfo targetDevice,
            string senderId,
            string? senderDeviceName = null)
        {
            LastSendTextMessage = (text, targetDevice.DeviceId, senderId, senderDeviceName);
            return Task.FromResult(true);
        }

        public void HandleTransferRequest(string transferId, bool accept, string? savePath = null) =>
            LastHandleRequest = (transferId, accept, savePath);

        public void CancelTransfer(string transferId) => LastCancelledTransferId = transferId;

        public void RaiseRequest(FileTransferInfo info) => OnTransferRequestSendAndReceive?.Invoke(info);

        public void RaiseProgress(FileTransferInfo info) => OnTransferProgressUpdated?.Invoke(info);

        public void RaiseCompleted(FileTransferInfo info, string? message) =>
            OnTransferCompleted?.Invoke(info, message);

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeProbeService : IDeviceProbeService
    {
        public DeviceInfo? Result { get; set; }

        public Task<DeviceInfo?> ProbeAsync(string address, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);

        public Task<DeviceInfo?> ProbeAsync(System.Net.IPAddress address, int port, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result);
    }

    private sealed class FakeSubnetScanner : ISubnetScanner
    {
        public IReadOnlyList<DeviceInfo> Devices { get; set; } = Array.Empty<DeviceInfo>();

        public Task<IReadOnlyList<DeviceInfo>> ScanAsync(
            string cidr,
            IProgress<SubnetScanProgress>? progress = null,
            CancellationToken cancellationToken = default) => Task.FromResult(Devices);
    }
}
