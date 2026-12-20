using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Localization;
using FileShare.Presentation;
using Microsoft.Extensions.Logging;

using DeviceInfo = FileShare.Core.Models.DeviceInfo;
using DeviceType = FileShare.Core.Models.DeviceType;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 首页设备列表：局域网发现、手动直连、网段扫描，以及 LocalSend 设备并入与去重。
/// </summary>
public class DeviceListViewModel : ObservableObject
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly IAppSettingsService _settingsService;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly IMobileShellContext _shell;
    private readonly ILogger _logger;
    private readonly string _localDeviceId;

    /// <summary>已发现的 LocalSend 设备（与自有协议设备共用列表）。</summary>
    private readonly LocalSendPeerRegistry _localSendPeers = new();

    /// <summary>已发起过 LocalSend 探测的 IP，避免每次发现都重复探测。</summary>
    private readonly HashSet<string> _localSendProbedIps = new();

    private string _manualAddress = string.Empty;
    public string ManualAddress
    {
        get => _manualAddress;
        set => SetProperty(ref _manualAddress, value);
    }

    private string _subnetCidr = "192.168.1.0/24";
    public string SubnetCidr
    {
        get => _subnetCidr;
        set => SetProperty(ref _subnetCidr, value);
    }

    private bool _isSubnetScanning;
    public bool IsSubnetScanning
    {
        get => _isSubnetScanning;
        set
        {
            if (SetProperty(ref _isSubnetScanning, value))
            {
                OnPropertyChanged(nameof(IsNotSubnetScanning));
            }
        }
    }

    /// <summary>未在扫描（用于按钮可用状态）。</summary>
    public bool IsNotSubnetScanning => !IsSubnetScanning;

    private double _subnetScanProgress01;
    /// <summary>扫描进度（0~1，供 ProgressBar 绑定）。</summary>
    public double SubnetScanProgress01
    {
        get => _subnetScanProgress01;
        set => SetProperty(ref _subnetScanProgress01, value);
    }

    private bool _isScanning;
    public bool IsScanning
    {
        get => _isScanning;
        set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(IsNotScanning));
            }
        }
    }

    public bool IsNotScanning => !IsScanning;

    private DeviceInfo? _selectedDevice;
    public DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(IsDeviceSelected));
            }
        }
    }

    public bool IsDeviceSelected => SelectedDevice != null;

    /// <summary>下拉刷新状态。</summary>
    private bool _isRefreshing;
    public bool IsRefreshing
    {
        get => _isRefreshing;
        set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>附近设备是否为空（控制空状态提示）。</summary>
    public bool HasDevices => Devices.Count > 0;

    /// <summary>附近设备数量文案。</summary>
    public string DeviceCountText => Devices.Count > 0
        ? L.F("{0} 台设备", Devices.Count)
        : L.Get("等待发现");

    public ObservableCollection<DeviceInfo> Devices { get; }

    public ICommand RefreshDevicesCommand { get; }
    public ICommand ConnectByAddressCommand { get; }
    public ICommand ScanSubnetCommand { get; }

    public DeviceListViewModel(
        IFileShareServiceManager serviceManager,
        IAppSettingsService settingsService,
        ILocalSendInteropHost? localSendHost,
        IMobileShellContext shell,
        string localDeviceId,
        ILogger<DeviceListViewModel> logger)
    {
        _serviceManager = serviceManager;
        _settingsService = settingsService;
        _localSendHost = localSendHost;
        _shell = shell;
        _logger = logger;
        _localDeviceId = localDeviceId;

        Devices = new ObservableCollection<DeviceInfo>();
        Devices.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasDevices));
            OnPropertyChanged(nameof(DeviceCountText));
        };

        _serviceManager.OnDeviceDiscovered += OnDeviceDiscovered;
        _serviceManager.OnDeviceRemoved += OnDeviceRemoved;

        if (_localSendHost is not null)
        {
            _localSendHost.PeerDiscovered += OnLocalSendPeerDiscovered;
            _localSendHost.PeerLost += OnLocalSendPeerLost;
        }

        RefreshDevicesCommand = new AsyncRelayCommand(RefreshDevicesAsync);
        ConnectByAddressCommand = new AsyncRelayCommand(ConnectByAddressAsync);
        ScanSubnetCommand = new AsyncRelayCommand(ScanSubnetAsync);
    }

    internal async Task RefreshDevicesAsync()
    {
        if (IsScanning)
        {
            return;
        }

        try
        {
            IsScanning = true;
            IsRefreshing = true;
            _shell.StatusMessage = L.Get("正在扫描设备...");
            await _serviceManager.RefreshDevicesAsync();
            _shell.StatusMessage = L.Get("扫描完成");
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("扫描设备失败: {0}", ex.Message);
            _logger.LogError(ex, "扫描设备失败");
        }
        finally
        {
            IsScanning = false;
            IsRefreshing = false;
        }
    }

    private async Task ConnectByAddressAsync()
    {
        var input = ManualAddress?.Trim();
        if (string.IsNullOrEmpty(input))
        {
            _shell.StatusMessage = L.Get("请输入设备 IP，例如 192.168.1.20 或 192.168.1.20:5237");
            return;
        }

        if (!FileShare.Core.Network.Discovery.DeviceAddress.TryParse(
                input, AppSettings.DefaultTransferPort, out _, out var error))
        {
            _shell.StatusMessage = error ?? L.Get("地址格式不正确");
            return;
        }

        _shell.StatusMessage = L.F("正在连接 {0} ...", input);
        try
        {
            var device = await _serviceManager.ConnectByAddressAsync(input);
            if (device is null)
            {
                // 兜底：对端可能是官方 LocalSend 客户端（HTTP v2），用 /info 探测
                var localSendPeer = await TryProbeLocalSendAsync(input).ConfigureAwait(false);
                if (localSendPeer is not null)
                {
                    RegisterLocalSendPeer(localSendPeer);
                    _shell.StatusMessage = L.F("已连接 LocalSend 设备 {0}", localSendPeer.Alias);
                    ManualAddress = string.Empty;
                    return;
                }

                _shell.StatusMessage = L.F("无法连接 {0}，请确认对端已启动", input);
                return;
            }

            _shell.StatusMessage = L.F("已连接 {0} ({1}:{2})", device.DeviceName, device.IpAddress, device.Port);
            ManualAddress = string.Empty;

            // 同一台机器可能同时开着 LocalSend，补一次探测便于走官方协议发送
            QueueLocalSendProbe(device.IpAddress);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("连接失败: {0}", ex.Message);
            _logger.LogError(ex, "手动连接失败");
        }
    }

    /// <summary>探测目标是否为官方 LocalSend 设备（输入可带端口，默认 53317）。</summary>
    private Task<LocalSendPeer?> TryProbeLocalSendAsync(string input) =>
        LocalSendProbe.TryProbeAsync(_localSendHost, input, LocalSendDefaults.DefaultPort, _logger);

    /// <summary>扫描一个网段，把发现的设备加入列表。</summary>
    private async Task ScanSubnetAsync()
    {
        if (IsSubnetScanning)
        {
            return;
        }

        if (!FileShare.Core.Network.Discovery.SubnetScanner.TryParseCidr(SubnetCidr, out _, out _, out var error))
        {
            _shell.StatusMessage = error ?? L.Get("网段格式不正确");
            return;
        }

        IsSubnetScanning = true;
        SubnetScanProgress01 = 0;

        var progress = new Progress<FileShare.Core.Network.Discovery.SubnetScanProgress>(item =>
        {
            SubnetScanProgress01 = item.Percent / 100d;
            if (item.CurrentAddress is not null)
            {
                _shell.StatusMessage = L.F("正在扫描 {0} ... ({1}/{2})", item.CurrentAddress, item.Scanned, item.Total);
            }
        });

        try
        {
            var devices = await _serviceManager.ScanSubnetAsync(SubnetCidr, progress);
            _shell.StatusMessage = L.F("扫描完成，网段 {0} 内发现 {1} 台设备", SubnetCidr, devices.Count);
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = L.F("扫描失败: {0}", ex.Message);
            _logger.LogError(ex, "网段扫描失败");
        }
        finally
        {
            IsSubnetScanning = false;
            SubnetScanProgress01 = 0;
        }
    }

    /// <summary>服务启动后对已有设备补一次 LocalSend 探测。</summary>
    internal void ProbeKnownDevices()
    {
        foreach (var device in Devices.ToList())
        {
            QueueLocalSendProbe(device.IpAddress);
        }
    }

    private void OnLocalSendPeerDiscovered(LocalSendPeer peer)
    {
        RegisterLocalSendPeer(peer);
    }

    /// <summary>LocalSend 设备长时间不再宣告，从设备列表移除。</summary>
    private void OnLocalSendPeerLost(string deviceId)
    {
        _localSendPeers.Remove(deviceId);
        _shell.RunOnUiThread(() =>
        {
            var device = Devices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (device is not null)
            {
                Devices.Remove(device);
                _shell.StatusMessage = L.F("设备已离线: {0}", device.DeviceName);
                _logger.LogInformation("LocalSend 设备已离线: {DeviceId}", deviceId);
            }
        });
    }

    /// <summary>
    /// 对自有协议发现的设备补一次 LocalSend 探测：部分网络会拦截 LocalSend 组播，
    /// 但设备通常同时开着 53317 端口，探测成功即可在列表里用 LocalSend 通道发送。
    /// </summary>
    internal void QueueLocalSendProbe(string ipAddress)
    {
        if (_localSendHost is null || !_localSendHost.IsRunning)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ipAddress)
            || !System.Net.IPAddress.TryParse(ipAddress, out var parsedIp)
            || parsedIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || !_localSendProbedIps.Add(ipAddress))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var peer = await _localSendHost
                    .ProbePeerAsync(ipAddress, _settingsService.Current.LocalSendPort)
                    .ConfigureAwait(false);

                if (peer is null)
                {
                    // 允许稍后重试（对端可能刚启动）
                    _localSendProbedIps.Remove(ipAddress);
                    return;
                }

                RegisterLocalSendPeer(peer);
            }
            catch (Exception ex)
            {
                _localSendProbedIps.Remove(ipAddress);
                _logger.LogDebug(ex, "LocalSend 探测失败: {Ip}", ipAddress);
            }
        });
    }

    /// <summary>把 LocalSend 设备并入设备列表（同一设备已通过 FileShare 协议发现时不重复显示）。</summary>
    private void RegisterLocalSendPeer(LocalSendPeer peer)
    {
        _localSendPeers.Set(peer);

        _shell.RunOnUiThread(() =>
        {
            if (Devices.Any(d => d.DeviceId == peer.DeviceId))
            {
                return;
            }

            // 同一台机器通常同时开着 FileShare 与 LocalSend 端口：
            // 已有同 IP 的 FileShare 条目时，保留信息更完整的 FileShare 设备，跳过 LocalSend 条目。
            if (Devices.Any(d => SameIp(d.IpAddress, peer.IpAddress)))
            {
                _logger.LogDebug("IP {Ip} 已由 FileShare 设备呈现，跳过 LocalSend 设备 {Alias}", peer.IpAddress, peer.Alias);
                return;
            }

            var device = LocalSendDeviceMapper.ToDeviceInfo(peer, L.Get("LocalSend 设备"));

            Devices.Add(device);
            _shell.StatusMessage = L.F("发现 LocalSend 设备: {0}", device.DeviceName);
            _logger.LogInformation(
                "发现 LocalSend 设备: {Name} ({Ip}:{Port})", peer.Alias, peer.IpAddress, peer.Port);
        });
    }

    /// <summary>解析发送者显示名：协议声明 &gt; 已发现设备 &gt; 设备 ID。</summary>
    internal string ResolveDeviceName(string senderId, string? protocolName)
    {
        if (!string.IsNullOrWhiteSpace(protocolName))
        {
            return protocolName!;
        }

        var device = Devices.FirstOrDefault(d => d.DeviceId == senderId);
        if (!string.IsNullOrWhiteSpace(device?.DeviceName))
        {
            return device!.DeviceName;
        }

        return string.IsNullOrWhiteSpace(senderId) ? L.Get("未知设备") : senderId;
    }

    /// <summary>按 DeviceId 取已发现的设备（接收确认框展示设备名）。</summary>
    internal DeviceInfo? FindDevice(string deviceId) =>
        Devices.FirstOrDefault(d => d.DeviceId == deviceId);

    /// <summary>当前设备是否为 LocalSend 对端（是则返回对端信息，走官方协议发送）。</summary>
    internal LocalSendPeer? GetLocalSendPeer(DeviceInfo? device)
    {
        return device is not null ? _localSendPeers.Get(device.DeviceId) : null;
    }

    private void OnDeviceDiscovered(DeviceInfo device)
    {
        // 更新设备列表，过滤掉本地设备
        if (device.DeviceId == _localDeviceId)
        {
            return;
        }

        _shell.RunOnUiThread(() =>
        {
            // 检查设备是否已存在
            var existingDevice = Devices.FirstOrDefault(d => d.DeviceId == device.DeviceId);
            if (existingDevice != null)
            {
                return;
            }

            // 同一台设备可能先通过 LocalSend 被发现；FileShare 协议条目信息更完整，替换掉它
            var localSendDuplicate = Devices.FirstOrDefault(d =>
                IsLocalSendDeviceId(d.DeviceId) && SameIp(d.IpAddress, device.IpAddress));
            if (localSendDuplicate != null)
            {
                Devices.Remove(localSendDuplicate);
            }

            Devices.Add(device);
            _shell.StatusMessage = L.F("发现设备: {0}", device.DeviceName);
            _logger.LogInformation("发现设备: {DeviceName} (ID: {DeviceId})", device.DeviceName, device.DeviceId);

            // 同时探测 LocalSend 端口，兼容只运行官方客户端的设备
            QueueLocalSendProbe(device.IpAddress);
        });
    }

    private void OnDeviceRemoved(string deviceId)
    {
        // 更新设备列表，过滤掉本地设备
        if (deviceId == _localDeviceId)
        {
            return;
        }

        _shell.RunOnUiThread(() =>
        {
            // 检查设备是否存在
            var existingDevice = Devices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (existingDevice != null)
            {
                Devices.Remove(existingDevice);
                _shell.StatusMessage = L.F("设备已离线: {0}", existingDevice.DeviceName);
                _logger.LogInformation("设备已离线: {DeviceName} (ID: {DeviceId})", existingDevice.DeviceName, existingDevice.DeviceId);

                // FileShare 条目下线，但同 IP 的 LocalSend 仍然可用时恢复显示，避免设备直接从列表消失
                var localSendPeer = _localSendPeers.FindByIp(existingDevice.IpAddress);
                if (localSendPeer != null)
                {
                    RegisterLocalSendPeer(localSendPeer);
                }
            }
        });
    }

    /// <summary>LocalSend 设备 ID 以固定前缀区分于 FileShare 协议设备。</summary>
    private static bool IsLocalSendDeviceId(string deviceId) => LocalSendDeviceMapper.IsLocalSendDeviceId(deviceId);

    /// <summary>比较两个设备 IP 是否相同（用于同一设备双协议去重）。</summary>
    private static bool SameIp(string? a, string? b) => LocalSendDeviceMapper.SameIp(a, b);

    public void Dispose()
    {
        _serviceManager.OnDeviceDiscovered -= OnDeviceDiscovered;
        _serviceManager.OnDeviceRemoved -= OnDeviceRemoved;
        _localSendHost?.PeerDiscovered -= OnLocalSendPeerDiscovered;
        _localSendHost?.PeerLost -= OnLocalSendPeerLost;
    }
}
