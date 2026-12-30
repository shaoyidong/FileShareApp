using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Services;
using FileShare.Mobile.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using DeviceInfo = FileShare.Core.Models.DeviceInfo;
using DeviceType = FileShare.Core.Models.DeviceType;

namespace FileShare.Mobile.Tests.ViewModels;

public class DeviceListViewModelTests
{
    private const string LocalDeviceId = "local-id";

    private readonly Mock<IFileShareServiceManager> _manager = new();
    private readonly Mock<IAppSettingsService> _settings = new();
    private readonly Mock<ILocalSendInteropHost> _host = new();
    private readonly FakeShellContext _shell = new();
    private readonly DeviceListViewModel _vm;

    public DeviceListViewModelTests()
    {
        _settings.SetupGet(s => s.Current).Returns(new AppSettings());
        _vm = new DeviceListViewModel(
            _manager.Object,
            _settings.Object,
            _host.Object,
            _shell,
            _shell.UiDispatcher,
            LocalDeviceId,
            NullLogger<DeviceListViewModel>.Instance,
            () => new FakeUiTimer());
    }

    private static DeviceInfo Device(string id, string name, string ip) => new()
    {
        DeviceId = id,
        DeviceName = name,
        IpAddress = ip,
        Port = 5330,
        DeviceType = DeviceType.Desktop
    };

    [Fact]
    public void OnDeviceDiscovered_AddsRemoteDevice_AndIgnoresSelf()
    {
        _manager.Raise(m => m.OnDeviceDiscovered += null, Device("peer-1", "PC", "192.168.1.10"));
        _manager.Raise(m => m.OnDeviceDiscovered += null, Device("peer-2", "Other", "192.168.1.11"));
        _manager.Raise(m => m.OnDeviceDiscovered += null, Device(LocalDeviceId, "Me", "192.168.1.1"));

#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(new[] { "peer-1", "peer-2" }, _vm.Devices.Select(d => d.DeviceId));
#pragma warning restore CA1861 // 不要将常量数组作为参数
        Assert.Contains("发现设备", _shell.StatusMessage);
    }

    [Fact]
    public void OnDeviceDiscovered_SameId_DoesNotDuplicate()
    {
        var device = Device("peer-1", "PC", "192.168.1.10");

        _manager.Raise(m => m.OnDeviceDiscovered += null, device);
        _manager.Raise(m => m.OnDeviceDiscovered += null, Device("peer-1", "PC", "192.168.1.10"));

        Assert.Single(_vm.Devices);
    }

    [Fact]
    public void LocalSendPeer_IsMappedIntoDeviceList()
    {
        var peer = LocalSendPeer.Create(
            "localsend:abc", "Phone", "192.168.1.20", 53317, usesHttps: true, "fp", isMobileDevice: true);

        _host.Raise(h => h.PeerDiscovered += null, peer);

        var device = Assert.Single(_vm.Devices);
        Assert.Equal("localsend:abc", device.DeviceId);
        Assert.Equal("Phone", device.DeviceName);
        Assert.Equal(DeviceType.Mobile, device.Device.DeviceType);
        Assert.True(device.Device.SupportsTls);
        Assert.NotNull(_vm.GetLocalSendPeer(device.Device));
    }

    [Fact]
    public void LocalSendPeer_WithBlankAlias_UsesLocalizedFallback()
    {
        var peer = LocalSendPeer.Create(
            "localsend:blank", "  ", "192.168.1.21", 53317, usesHttps: false, "fp");

        _host.Raise(h => h.PeerDiscovered += null, peer);

        var device = Assert.Single(_vm.Devices);
        Assert.Equal("LocalSend 设备", device.DeviceName);
        Assert.False(device.Device.SupportsTls);
    }

    [Fact]
    public void FileShareDevice_WithSameIp_ReplacesLocalSendDuplicate()
    {
        var peer = LocalSendPeer.Create(
            "localsend:abc", "Phone", "192.168.1.20", 53317, usesHttps: true, "fp", isMobileDevice: true);
        _host.Raise(h => h.PeerDiscovered += null, peer);

        _manager.Raise(m => m.OnDeviceDiscovered += null, Device("fs-1", "PC", "192.168.1.20"));

        var device = Assert.Single(_vm.Devices);
        Assert.Equal("fs-1", device.DeviceId);
        Assert.Equal("PC", device.DeviceName);
    }

    [Fact]
    public void FileShareDeviceRemoved_RestoresLocalSendPeerWithSameIp()
    {
        var peer = LocalSendPeer.Create(
            "localsend:abc", "Phone", "192.168.1.20", 53317, usesHttps: true, "fp", isMobileDevice: true);
        _host.Raise(h => h.PeerDiscovered += null, peer);
        _manager.Raise(m => m.OnDeviceDiscovered += null, Device("fs-1", "PC", "192.168.1.20"));

        _manager.Raise(m => m.OnDeviceRemoved += null, "fs-1");

        var device = Assert.Single(_vm.Devices);
        Assert.Equal("localsend:abc", device.DeviceId);
    }

    [Fact]
    public async Task RefreshDevices_RemovesFileShareDeviceMissingFromOnlineSnapshot()
    {
        _manager.Raise(m => m.OnDeviceDiscovered += null, Device("fs-1", "PC", "192.168.1.20"));
        Assert.Single(_vm.Devices);

        _manager.Setup(m => m.RefreshDevicesAsync()).Returns(Task.CompletedTask);
        _manager.Setup(m => m.GetDiscoveredDevices()).Returns(Array.Empty<DeviceInfo>());
        _host.SetupGet(h => h.Peers).Returns(Array.Empty<LocalSendPeer>());

        _vm.RefreshDevicesCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => !_vm.IsScanning && _shell.StatusMessage.Contains("扫描完成"));
        Assert.Empty(_vm.Devices);
    }

    [Fact]
    public async Task RefreshDevices_RemovesLocalSendDeviceMissingFromOnlineSnapshot()
    {
        var peer = LocalSendPeer.Create(
            "localsend:abc", "Phone", "192.168.1.20", 53317, usesHttps: true, "fp", isMobileDevice: true);
        _host.Raise(h => h.PeerDiscovered += null, peer);
        Assert.Single(_vm.Devices);

        _manager.Setup(m => m.RefreshDevicesAsync()).Returns(Task.CompletedTask);
        _manager.Setup(m => m.GetDiscoveredDevices()).Returns(Array.Empty<DeviceInfo>());
        _host.SetupGet(h => h.Peers).Returns(Array.Empty<LocalSendPeer>());

        _vm.RefreshDevicesCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => !_vm.IsScanning && _shell.StatusMessage.Contains("扫描完成"));
        Assert.Empty(_vm.Devices);
    }

    [Fact]
    public async Task ConnectCommand_WithEmptyAddress_ShowsInputHint()
    {
        _vm.ManualAddress = "   ";

        _vm.ConnectByAddressCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => _shell.StatusMessage.Contains("请输入设备 IP"));
    }

    [Fact]
    public async Task ConnectCommand_WithValidAddress_Connects_AndClearsInput()
    {
        var device = Device("fs-1", "PC", "192.168.1.20");
        _manager
            .Setup(m => m.ConnectByAddressAsync("192.168.1.20", It.IsAny<CancellationToken>()))
            .ReturnsAsync(device);
        _vm.ManualAddress = "192.168.1.20";

        _vm.ConnectByAddressCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => _shell.StatusMessage.Contains("已连接"));
        Assert.Equal(string.Empty, _vm.ManualAddress);
        _manager.Verify(m => m.ConnectByAddressAsync("192.168.1.20", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ScanSubnetCommand_ScansSubnet_AndReportsCompletion()
    {
        var scanned = new List<DeviceInfo> { Device("fs-2", "Laptop", "192.168.1.30") };
        _manager
            .Setup(m => m.ScanSubnetAsync(It.IsAny<string>(), It.IsAny<IProgress<SubnetScanProgress>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(scanned);

        _vm.ScanSubnetCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => !_vm.IsSubnetScanning && _shell.StatusMessage.Contains("扫描完成"));
        Assert.Contains("1 台设备", _shell.StatusMessage);
        _manager.Verify(
            m => m.ScanSubnetAsync(It.IsAny<string>(), It.IsAny<IProgress<SubnetScanProgress>?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
