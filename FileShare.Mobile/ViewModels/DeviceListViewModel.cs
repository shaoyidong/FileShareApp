using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using FileShare.Presentation.ViewModels;
using Microsoft.Extensions.Logging;
using DeviceInfo = FileShare.Core.Models.DeviceInfo;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 移动端设备列表：发现、手动直连、网段扫描、收藏与 LocalSend 去重复用共享基类，
/// 这里只保留移动端特有的 LocalSend 端口补探与列表项类型。
/// </summary>
public sealed class DeviceListViewModel : DeviceListViewModelBase<DeviceItemViewModel>
{
    private readonly IAppSettingsService _settingsService;
    private readonly ILocalSendInteropHost? _localSendHost;
    private readonly IMobileShellContext _shell;
    private readonly ILogger _logger;
    private readonly Func<IUiTimer> _uiTimerFactory;
    private readonly HashSet<string> _localSendProbedIps = new();
    private readonly Lock _probeGate = new();

    public DeviceListViewModel(
        IFileShareServiceManager serviceManager,
        IAppSettingsService settingsService,
        ILocalSendInteropHost? localSendHost,
        IMobileShellContext shell,
        UiThreadDispatcher uiDispatcher,
        string localDeviceId,
        ILogger<DeviceListViewModel> logger,
        Func<IUiTimer>? uiTimerFactory = null)
        : base(serviceManager, settingsService, localSendHost, shell, uiDispatcher, localDeviceId, logger)
    {
        _settingsService = settingsService;
        _localSendHost = localSendHost;
        _shell = shell;
        _logger = logger;
        _uiTimerFactory = uiTimerFactory ?? (() => new MauiUiTimer());
    }

    
    protected override string LocalSendAliasFallback => L.Get("LocalSend 设备");

    protected override DeviceItemViewModel CreateDeviceItem(DeviceInfo device, bool isFavorite = false, bool isLocalSend = false) =>
        new(device, isFavorite, isLocalSend);

    protected override IUiTimer CreateUiTimer() => _uiTimerFactory();

    protected override void OnDeviceAdded(DeviceInfo device) => QueueLocalSendProbe(device.IpAddress);

    /// <summary>服务启动后对已有设备补一次 LocalSend 探测。</summary>
    internal void ProbeKnownDevices()
    {
        foreach (var device in Devices.ToList())
        {
            QueueLocalSendProbe(device.IpAddress);
        }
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
            || !IPAddress.TryParse(ipAddress, out var parsedIp)
            || parsedIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return;
        }

        lock (_probeGate)
        {
            if (!_localSendProbedIps.Add(ipAddress))
            {
                return;
            }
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
                    RemoveProbedIp(ipAddress);
                    return;
                }

                UiDispatcher.Run(() => RegisterLocalSendPeer(peer));
            }
            catch (Exception ex)
            {
                RemoveProbedIp(ipAddress);
                _logger.LogDebug(ex, "LocalSend 探测失败: {Ip}", ipAddress);
            }
        });
    }

    private void RemoveProbedIp(string ipAddress)
    {
        lock (_probeGate)
        {
            _localSendProbedIps.Remove(ipAddress);
        }
    }

    /// <summary>解析发送者显示名：协议声明 &gt; 已发现设备 &gt; 设备 ID。</summary>
    internal string ResolveDeviceName(string senderId, string? protocolName)
    {
        var name = GetDeviceName(senderId, protocolName);
        return string.IsNullOrWhiteSpace(name) ? L.Get("未知设备") : name;
    }

    /// <summary>当前设备是否为 LocalSend 对端（是则返回对端信息，走官方协议发送）。</summary>
    internal LocalSendPeer? GetLocalSendPeer(DeviceInfo? device) =>
        device is not null && TryGetLocalSendPeer(device.DeviceId, out var peer) ? peer : null;
}