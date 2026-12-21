using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FileShare.Core.Common;
using FileShare.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FileShare.Core.Network.Discovery;

/// <summary>
/// UDP 发现通道。
/// </summary>
public enum UdpDiscoveryMode
{
    /// <summary>加入组播组，公告发往组播组地址（仅同组成员可见）。</summary>
    Multicast,

    /// <summary>子网定向广播 + 有限广播兜底（同网段可见，不依赖组播）。</summary>
    Broadcast,
}

/// <summary>
/// UDP 设备发现：定时公告本机、响应查询、带节流地回应对端，并处理下线公告。
/// </summary>
/// <remarks>
/// 组播与广播原本是两份近乎逐行相同的实现（各自约 500 行），差异只有报文前缀、目的端点与套接字设置。
/// 这里合并为一份实现，由 <see cref="UdpDiscoveryMode"/> 选择通道，行为保持不变：
/// 出站沿用各自通道的历史前缀（<c>FSDISCOVER</c> / <c>FileShareDiscovery</c>），
/// 入站两套前缀都识别，因此新旧版本、组播与广播通道可以互相发现。
/// </remarks>
public sealed class UdpDiscoveryService : IDeviceDiscoveryService
{
    /// <summary>组播通道使用的报文前缀（历史格式，保持线缆兼容）。</summary>
    private static readonly (string Announce, string Goodbye) MulticastProtocol = ("FSDISCOVER", "FSGOODBYE");

    /// <summary>广播通道使用的报文前缀（历史格式，保持线缆兼容）。</summary>
    private static readonly (string Announce, string Goodbye) BroadcastProtocol = ("FileShareDiscovery", "FileShareGoodbye");

    private const int MaxAnnounceIntervalMs = 15000; // 最大公告间隔
    private const int StableAnnounceIntervalMs = 10000; // 稳定状态公告间隔
    private const int DeviceExpirySeconds = 45; // 设备过期时间
    private const int MinResponseIntervalMs = 500; // 回应节流
    private const int MaxFailedAnnouncements = 3; // 连续失败多少次后拉长间隔

    private readonly DeviceInfo _localDevice;
    private readonly ILogger<UdpDiscoveryService> _logger;
    private readonly UdpDiscoveryMode _mode;
    private readonly string _multicastAddress;
    private readonly int _port;
    private readonly string? _networkWhitelist;
    private readonly string? _networkBlacklist;
    private readonly IPEndPoint _announceEndPoint;
    private readonly IPAddress _localIp;
    private readonly string _announcePrefix;
    private readonly string _goodbyePrefix;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, DateTime> _lastResponseTimes = new();

    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private Task? _announceLoopTask;
    private int _failedAnnouncements;
    private volatile bool _isRunning;
    private volatile bool _isDisposed;

    public event Action<DeviceInfo>? OnDeviceDiscovered;

    public event Action<string>? OnDeviceRemoved;

    /// <summary>创建组播通道的发现服务。</summary>
    /// <param name="localDevice">本机设备信息，随公告一起发送。</param>
    /// <param name="udpMulticastAddress">组播地址，默认 <c>224.0.0.167</c>（与 LocalSend 一致）。</param>
    /// <param name="udpMulticastPort">组播端口。</param>
    public UdpDiscoveryService(
        DeviceInfo localDevice,
        string? udpMulticastAddress,
        int udpMulticastPort,
        ILoggerFactory? loggerFactory = null,
        string? networkWhitelist = null,
        string? networkBlacklist = null)
        : this(localDevice, UdpDiscoveryMode.Multicast, udpMulticastAddress, udpMulticastPort, loggerFactory, networkWhitelist, networkBlacklist)
    {
    }

    /// <summary>创建广播通道的发现服务。</summary>
    /// <param name="localDevice">本机设备信息，随公告一起发送。</param>
    /// <param name="udpBroadcastPort">广播端口。</param>
    public UdpDiscoveryService(
        DeviceInfo localDevice,
        int udpBroadcastPort,
        ILoggerFactory? loggerFactory = null,
        string? networkWhitelist = null,
        string? networkBlacklist = null)
        : this(localDevice, UdpDiscoveryMode.Broadcast, null, udpBroadcastPort, loggerFactory, networkWhitelist, networkBlacklist)
    {
    }

    private UdpDiscoveryService(
        DeviceInfo localDevice,
        UdpDiscoveryMode mode,
        string? multicastAddress,
        int port,
        ILoggerFactory? loggerFactory,
        string? networkWhitelist,
        string? networkBlacklist)
    {
        _mode = mode;
        _localDevice = localDevice;
        _networkWhitelist = networkWhitelist;
        _networkBlacklist = networkBlacklist;
        _logger = loggerFactory?.CreateLogger<UdpDiscoveryService>() ?? NullLogger<UdpDiscoveryService>.Instance;
        _localIp = IPAddress.TryParse(localDevice.IpAddress, out var ip) ? ip : IPAddress.None;
        _multicastAddress = multicastAddress ?? "224.0.0.167";
        _port = port;
        _announceEndPoint = mode == UdpDiscoveryMode.Multicast
            ? new IPEndPoint(IPAddress.Parse(_multicastAddress), port)
            : new IPEndPoint(IPAddress.Broadcast, port);
        (_announcePrefix, _goodbyePrefix) = mode == UdpDiscoveryMode.Multicast ? MulticastProtocol : BroadcastProtocol;
    }

    /// <summary>
    /// 启动服务：绑定端口、开始监听，并发送一次初始公告。
    /// </summary>
    public async Task<bool> StartAsync()
    {
        if (_isDisposed)
        {
            return false;
        }

        // 幂等：已在运行视为成功，避免上层 CompositeDiscoveryService 把"重复启动"误判为失败
        if (_isRunning)
        {
            return true;
        }

        try
        {
            _udpClient = new UdpClient();
            _udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

            if (_mode == UdpDiscoveryMode.Broadcast)
            {
                _udpClient.EnableBroadcast = true;
            }

            _udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, _port));

            if (_mode == UdpDiscoveryMode.Multicast)
            {
                JoinMulticastGroups(_udpClient);
                try { _udpClient.Ttl = 1; }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException
                                               or PlatformNotSupportedException or NotSupportedException)
                {
                    _logger.LogDebug(ex, "设置组播 TTL 失败（部分平台不支持）");
                }
            }
        }
        catch (Exception ex) when (ex is SocketException or UnauthorizedAccessException or InvalidOperationException
                                       or PlatformNotSupportedException or ObjectDisposedException or IOException)
        {
            _logger.LogError(ex, "绑定 UDP 发现端口 {Port} 失败，发现服务不可用", _port);
            _udpClient?.Dispose();
            _udpClient = null;
            return false;
        }

        _cts = new CancellationTokenSource();

        // 先置位再公告：公告方法自身有 _isRunning 守卫，顺序反了会静默丢掉初始公告
        _isRunning = true;

        _ = Task.Run(() => ListenAsync(_cts.Token), CancellationToken.None);
        await SendAnnouncementAsync(_cts.Token).ConfigureAwait(false);

        _logger.LogInformation(
            "UDP发现服务已启动（{Mode}），端口 {Port}",
            _mode == UdpDiscoveryMode.Multicast ? $"组播 {_multicastAddress}" : "广播",
            _port);
        return true;
    }

    /// <summary>
    /// 停止服务：发送下线公告并释放资源。
    /// </summary>
    public async Task StopAsync()
    {
        if (!_isRunning || _isDisposed)
        {
            return;
        }

        _isRunning = false;
        _cts?.Cancel();

        try
        {
            await SendGoodbyeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "发送下线公告失败（对端可能延迟移除本设备）");
        }

        if (_announceLoopTask != null)
        {
            try { await _announceLoopTask.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { _logger.LogDebug(ex, "等待公告循环结束时出错"); }
            _announceLoopTask = null;
        }

        ReleaseResources();
        _logger.LogInformation("UDP发现服务已停止（{Mode}）", _mode);
    }

    public async Task SendServiceQueryAsync()
    {
        await SendAnnouncementAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public Task StartAnnounceLoopAsync()
    {
        if (!_isRunning || _isDisposed)
        {
            return Task.CompletedTask;
        }

        // 如果已有周期性任务则无需重复启动
        if (_announceLoopTask != null && !_announceLoopTask.IsCompleted)
        {
            return Task.CompletedTask;
        }

        var token = _cts?.Token ?? CancellationToken.None;
        _announceLoopTask = Task.Run(() => AnnounceLoopAsync(token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <summary>监听端口并处理收到的公告 / 下线报文。</summary>
    private async Task ListenAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && !_isDisposed && _udpClient != null)
        {
            UdpReceiveResult result;
            try
            {
                result = await _udpClient.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException)
            {
                if (!cancellationToken.IsCancellationRequested && !_isDisposed)
                {
                    _logger.LogWarning(ex, "接收发现报文失败");
                }

                try
                {
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            if (result.RemoteEndPoint.Address.Equals(_localIp))
            {
                continue;
            }

            var message = Encoding.UTF8.GetString(result.Buffer);
            if (string.IsNullOrEmpty(message))
            {
                continue;
            }

            await SafeHandleMessageAsync(message, result.RemoteEndPoint).ConfigureAwait(false);
        }
    }

    /// <summary>后台周期性公告：间隔随已发现设备数自适应，连续失败时退避。</summary>
    private async Task AnnounceLoopAsync(CancellationToken cancellationToken)
    {
        var interval = StableAnnounceIntervalMs;
        _failedAnnouncements = 0;

        while (!cancellationToken.IsCancellationRequested && !_isDisposed && _udpClient != null)
        {
            try
            {
                await SendAnnouncementAsync(cancellationToken).ConfigureAwait(false);
                _failedAnnouncements = 0;

                int deviceCount = _lastResponseTimes.Count;
                if (deviceCount == 0)
                {
                    interval = Math.Min(StableAnnounceIntervalMs, interval);
                }
                else if (deviceCount <= 1)
                {
                    interval = StableAnnounceIntervalMs;
                }
                else
                {
                    interval = Math.Min(StableAnnounceIntervalMs * 2, MaxAnnounceIntervalMs);
                }

                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                if (!cancellationToken.IsCancellationRequested && !_isDisposed)
                {
                    _logger.LogWarning(ex, "周期性公告失败");
                    _failedAnnouncements++;

                    // 网络拥塞检测：连续失败后拉长间隔，降低对网络的冲击
                    if (_failedAnnouncements >= MaxFailedAnnouncements)
                    {
                        interval = Math.Min(interval * 2, MaxAnnounceIntervalMs);
                        _logger.LogWarning("公告连续失败，增加间隔至 {Interval}ms", interval);
                        _failedAnnouncements = 0;
                    }
                }

                try
                {
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// 安全处理单条报文：异常必须在这里收敛，否则会变成未观察的任务异常（原实现是 async void，异常会直接打崩进程）。
    /// </summary>
    private async Task SafeHandleMessageAsync(string message, IPEndPoint remoteEndPoint)
    {
        try
        {
            await HandleMessageAsync(message, remoteEndPoint).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "处理发现报文失败");
        }
    }

    private async Task HandleMessageAsync(string message, IPEndPoint remoteIp)
    {
        // 两代前缀都识别：组播通道（FS*）与广播通道（FileShare*）可以互相发现
        if (TryStripPrefix(message, _goodbyePrefix, out var goodbyeJson) ||
            TryStripPrefix(message, OtherProtocol(_goodbyePrefix), out goodbyeJson))
        {
            HandleGoodbye(goodbyeJson);
            return;
        }

        if (TryStripPrefix(message, _announcePrefix, out var announceJson) ||
            TryStripPrefix(message, OtherProtocol(_announcePrefix), out announceJson))
        {
            await HandleAnnounceAsync(announceJson, remoteIp).ConfigureAwait(false);
        }
    }

    private void HandleGoodbye(string json)
    {
        var deviceInfo = JsonSerializer.Deserialize<DeviceInfo>(json, SourceGenerationContext.Default.DeviceInfo);
        if (deviceInfo != null &&
            !string.IsNullOrEmpty(deviceInfo.DeviceId) &&
            deviceInfo.DeviceId != _localDevice.DeviceId)
        {
            OnDeviceRemoved?.Invoke(deviceInfo.DeviceId);
        }
    }

    private async Task HandleAnnounceAsync(string json, IPEndPoint remoteIp)
    {
        var deviceInfo = JsonSerializer.Deserialize<DeviceInfo>(json, SourceGenerationContext.Default.DeviceInfo);

        if (deviceInfo == null ||
            string.IsNullOrEmpty(deviceInfo.DeviceId) ||
            deviceInfo.DeviceId == _localDevice.DeviceId ||
            string.IsNullOrEmpty(deviceInfo.DeviceName))
        {
            return;
        }

        deviceInfo.IpAddress = remoteIp.Address.ToString();
        deviceInfo.LastSeen = DateTime.Now;

        OnDeviceDiscovered?.Invoke(deviceInfo);

        await SendResponseWithThrottlingAsync(remoteIp).ConfigureAwait(false);
    }

    /// <summary>带节流的单播回应：同一地址 500ms 内只回一次，避免双方互相触发刷屏。</summary>
    private async Task SendResponseWithThrottlingAsync(IPEndPoint remoteEndPoint)
    {
        var deviceKey = remoteEndPoint.Address.ToString();
        var now = DateTime.Now;

        if (_lastResponseTimes.TryGetValue(deviceKey, out var last) &&
            (now - last).TotalMilliseconds < MinResponseIntervalMs)
        {
            return;
        }

        _lastResponseTimes[deviceKey] = now;
        await SendResponseAsync(remoteEndPoint).ConfigureAwait(false);
        CleanupExpiredResponseTimes();
    }

    private async Task SendAnnouncementAsync(CancellationToken cancellationToken)
    {
        if (!_isRunning || _isDisposed || _udpClient == null)
        {
            return;
        }

        try
        {
            var data = BuildAnnouncePacket();
            await SendAsync(data, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is SocketException socketEx &&
            socketEx.SocketErrorCode is SocketError.AccessDenied
                or SocketError.NetworkUnreachable
                or SocketError.HostUnreachable)
        {
            // Android/iOS 进入后台后会限制组播发送（EACCES / ENETUNREACH），
            // 这是系统省电策略的预期行为，不该每次公告都刷 Warning 掩盖真正的网络故障。
            _logger.LogDebug(ex, "发送发现数据包失败（后台网络受限，忽略）");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 服务停止时取消公告循环属于正常流程
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "发送发现数据包失败");
        }
    }

    /// <summary>
    /// 发送下线通知（Goodbye），告知其他设备本机即将离线。
    /// </summary>
    private async Task SendGoodbyeAsync()
    {
        if (!_isRunning || _isDisposed || _udpClient == null)
        {
            return;
        }

        var data = BuildGoodbyePacket();
        await SendAsync(data, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>单播回应：告诉对端「我在这里」。</summary>
    private async Task SendResponseAsync(IPEndPoint remoteEndPoint)
    {
        if (_isDisposed || _udpClient == null)
        {
            return;
        }

        try
        {
            var data = BuildAnnouncePacket();
            await SendLockedAsync(data, remoteEndPoint, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "发送回应失败");
        }
    }

    private byte[] BuildAnnouncePacket() => BuildPacket(_announcePrefix);

    private byte[] BuildGoodbyePacket() => BuildPacket(_goodbyePrefix);

    private byte[] BuildPacket(string prefix)
    {
        var deviceJson = JsonSerializer.Serialize(_localDevice, SourceGenerationContext.Default.DeviceInfo);
        return Encoding.UTF8.GetBytes(prefix + deviceJson);
    }

    /// <summary>按通道发送：组播发往组地址，广播发往各网卡定向广播地址 + 有限广播兜底。</summary>
    private async Task SendAsync(byte[] data, CancellationToken cancellationToken)
    {
        if (_mode == UdpDiscoveryMode.Multicast)
        {
            await SendLockedAsync(data, _announceEndPoint, cancellationToken).ConfigureAwait(false);
            return;
        }

        foreach (var endpoint in GetBroadcastEndPoints())
        {
            await SendLockedAsync(data, endpoint, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SendLockedAsync(byte[] data, IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        if (_isDisposed || _udpClient == null)
        {
            return;
        }

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 发送串行化：UdpClient 并发发送在部分平台会交错或抛异常
            if (!_isDisposed && _udpClient != null)
            {
                await _udpClient.SendAsync(data, data.Length, endpoint).ConfigureAwait(false);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <summary>在所有允许的网卡上加入组播组；没有可用网卡时退回系统默认路由。</summary>
    private void JoinMulticastGroups(UdpClient client)
    {
        var group = IPAddress.Parse(_multicastAddress);
        var interfaces = LocalNetworkHelper.GetLocalIPv4Addresses()
            .Where(address => NetworkFilter.IsAllowed(address, _networkWhitelist, _networkBlacklist))
            .ToList();

        if (interfaces.Count == 0)
        {
            client.JoinMulticastGroup(group);
            return;
        }

        foreach (var localAddress in interfaces)
        {
            try
            {
                client.JoinMulticastGroup(group, localAddress);
            }
            catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException)
            {
                _logger.LogDebug(ex, "在 {Address} 上加入组播组失败", localAddress);
            }
        }
    }

    /// <summary>枚举所有活跃网卡的子网定向广播地址，并附加有限广播作为兜底。</summary>
    private List<IPEndPoint> GetBroadcastEndPoints()
    {
        var endpoints = new List<IPEndPoint>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                var props = nic.GetIPProperties();
                foreach (var addr in props.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    var mask = addr.IPv4Mask;
                    if (mask == null) continue;

                    var broadcast = GetDirectedBroadcast(addr.Address, mask);
                    if (broadcast != null)
                        endpoints.Add(new IPEndPoint(broadcast, _port));
                }
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            _logger.LogWarning(ex, "枚举网卡广播地址失败");
        }

        // 始终包含有限广播作为兜底（部分平台/驱动不发送定向广播）
        endpoints.Add(_announceEndPoint);
        return endpoints.Distinct().ToList();
    }

    /// <summary>根据IP和子网掩码计算定向广播地址 (ip | ~mask)</summary>
    private static IPAddress? GetDirectedBroadcast(IPAddress address, IPAddress mask)
    {
        var addrBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        if (addrBytes.Length != 4 || maskBytes.Length != 4) return null;
        var broadcast = new byte[4];
        for (int i = 0; i < 4; i++)
            broadcast[i] = (byte)(addrBytes[i] | (byte)~maskBytes[i]);
        return new IPAddress(broadcast);
    }

    /// <summary>清理过期的回应时间记录，避免按对端数量无限增长。</summary>
    private void CleanupExpiredResponseTimes()
    {
        var now = DateTime.Now;
        foreach (var kvp in _lastResponseTimes)
        {
            if ((now - kvp.Value).TotalSeconds > DeviceExpirySeconds)
            {
                _lastResponseTimes.TryRemove(kvp.Key, out _);
            }
        }
    }

    /// <summary>取出另一套协议前缀，用于入站识别跨通道报文。</summary>
    private static string OtherProtocol(string prefix) =>
        prefix == MulticastProtocol.Announce ? BroadcastProtocol.Announce
        : prefix == MulticastProtocol.Goodbye ? BroadcastProtocol.Goodbye
        : prefix == BroadcastProtocol.Announce ? MulticastProtocol.Announce
        : MulticastProtocol.Goodbye;

    private static bool TryStripPrefix(string message, string prefix, out string payload)
    {
        if (message.StartsWith(prefix, StringComparison.Ordinal))
        {
            payload = message[prefix.Length..];
            return true;
        }

        payload = string.Empty;
        return false;
    }

    private void ReleaseResources()
    {
        if (_udpClient == null)
        {
            return;
        }

        try
        {
            _udpClient.Close();
            _udpClient.Dispose();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            _logger.LogDebug(ex, "关闭 UDP 发现套接字失败");
        }

        _udpClient = null;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _cts?.Cancel();
        ReleaseResources();
        _cts?.Dispose();
        _cts = null;
        _sendLock.Dispose();
    }
}
