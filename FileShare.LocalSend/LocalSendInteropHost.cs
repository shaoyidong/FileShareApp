using FileShare.Core.Services;
using FileShare.Crypto;
using LocalSend.Core;
using LocalSend.Core.Discovery;
using LocalSend.Core.Http.Client;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Http.Server;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Http.State;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace FileShare.LocalSend;

// 接口定义在 ILocalSendInteropHost.cs；
// 发送路径在 LocalSendInteropHost.Send.cs，接收/事件循环在 LocalSendInteropHost.Receive.cs。

/// <inheritdoc cref="ILocalSendInteropHost"/>
public sealed partial class LocalSendInteropHost : ILocalSendInteropHost
{
    /// <summary>LocalSend 对端多久没再出现就认为离线（官方客户端约每 3.6 秒宣告一次，留足丢包容忍）。</summary>
    private const int PeerExpirySeconds = 60;
    private const int PeerCleanupIntervalMs = 10000;

    private readonly IAppSettingsService _settingsService;
    private readonly IPlatformDirectoryService _directoryService;
    private readonly ILocalSendUiBridge? _uiBridge;
    private readonly ILogger<LocalSendInteropHost> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly LocalSendPeerTracker _peerTracker = new();
    private readonly LocalSendHistoryRecorder _historyRecorder;

    private readonly ConcurrentDictionary<string, PeerSessionInfo> _sessions = new();

    /// <summary>
    /// 文本消息条目的 transferId 集合。prepare-upload 阶段就已展示并入库，
    /// 随后的字节上传只做握手（目标指向临时文件，完成后立即删除，不落盘）。
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _messageTransfers = new();

    private sealed record PendingPrepareItem(string TransferId, string FileName, long Size);

    private sealed class PendingPrepareState
    {
        public string SessionId { get; init; } = string.Empty;
        public string SenderId { get; init; } = string.Empty;
        public List<PendingPrepareItem> Items { get; init; } = new();
        public int Aborted;
    }

    /// <summary>
    /// 正在等待用户确认的 LocalSend prepare-upload 请求（sessionId → 待确认文件项）。
    /// 发送端在确认前取消 / 断开时由 <see cref="ServerEventV2.PrepareUploadAborted"/> 触发撤销。
    /// </summary>
    private readonly ConcurrentDictionary<string, PendingPrepareState> _pendingPrepares = new(StringComparer.Ordinal);

    private LsHttpClientV2? _discoveryClient;
    private LocalSendSender? _sender;
    private LocalSendIdentity? _identity;
    private LocalSendTrustStore? _trustStore;
    private LocalSendServer? _server;
    private MulticastDiscoveryService? _multicast;
    private CancellationTokenSource? _cts;
    private Task? _eventLoop;

    /// <summary>
    /// 上次成功应用的相关配置签名。<see cref="Apply"/> 会被启动流程和「保存设置」
    /// 反复调用；无条件 Stop+Start 会清空已发现的设备、让正在进行的组播监听与
    /// Dispose 竞态（日志里成串的 CancellationTokenSource has been disposed）。
    /// 只有真正影响本服务的配置变化才需要重启。
    /// </summary>
    private string? _appliedSignature;

    public LocalSendInteropHost(
        IAppSettingsService settingsService,
        IPlatformDirectoryService directoryService,
        IDatabaseService databaseService,
        ILoggerFactory loggerFactory,
        ILocalSendUiBridge? uiBridge = null)
    {
        _settingsService = settingsService;
        _directoryService = directoryService;
        _uiBridge = uiBridge;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<LocalSendInteropHost>();
        _historyRecorder = new LocalSendHistoryRecorder(
            databaseService,
            () => _settingsService.Current.DeviceName,
            _logger,
            Text);
    }

    /// <summary>上传会话的对端身份（用于传输列表与接收历史显示真实别名）。</summary>
    private sealed record PeerSessionInfo(string SenderId, string SenderName);

    /// <summary>上传会话内单个文件在 UI 传输列表中的稳定 ID。</summary>
    private static string TransferIdFor(string sessionId, string fileId) => $"ls-recv:{sessionId}:{fileId}";

    /// <summary>
    /// 观察一个后台任务的异常：这些任务生命周期与 InteropHost 一致，不能 await，
    /// 但直接 <c>_ = task</c> 会让异常变成 UnobservedTaskException 冲进全局日志，
    /// 且 Stop()/Dispose() 竞态产生的 ObjectDisposedException 会刷屏。
    /// </summary>
    private Task Observe(Task task, string what) =>
        task.ContinueWith(
            t =>
            {
                if (t.Exception is { } error && !IsExpectedShutdownError(error))
                {
                    _logger.LogWarning(error, "{What} 后台任务异常", what);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

    private static bool IsExpectedShutdownError(AggregateException error) =>
        error.Flatten().InnerExceptions.All(ex =>
            ex is OperationCanceledException or ObjectDisposedException);

    /// <summary>经 UI 桥取本地化文案；宿主未提供实现时回退中文原文。</summary>
    private string Text(string key) => _uiBridge?.GetText(key) ?? key;

    /// <summary>
    /// 把传输状态同步到主界面列表（无 UI 桥时安全忽略）。
    /// UI 回调属于「展示层副作用」，绝不能因为它的异常中断真正的发送 / 收包流程。
    /// </summary>
    private void Report(ExternalTransferUpdate update)
    {
        if (_uiBridge is null)
        {
            return;
        }

        try
        {
            _uiBridge.ReportTransfer(update);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "上报传输状态到界面失败: {TransferId}", update.TransferId);
        }
    }

    /// <inheritdoc />
    public bool IsRunning => _server is not null;

    /// <inheritdoc />
    public string? Endpoint { get; private set; }

    /// <inheritdoc />
    public string? LastError { get; private set; }

    /// <inheritdoc />
    public event Action<string>? FileReceived;

    /// <inheritdoc />
    public event Action<LocalSendPeer>? PeerDiscovered;

    /// <inheritdoc />
    public event Action<string>? PeerLost;

    /// <inheritdoc />
    public IReadOnlyCollection<LocalSendPeer> Peers
    {
        get
        {
            // 读取设备快照时顺便清理过期对端：手动刷新会通过此属性校对在线设备，
            // 应用在后台期间清理循环未跑到的过期项在这里补清。
            CleanupExpiredPeers();
            return _peerTracker.All;
        }
    }

    /// <inheritdoc />
    public void ClearTrustedPeers()
    {
        _trustStore?.Clear();
        _logger.LogInformation("已清除 LocalSend 对端信任记录");
    }

    /// <inheritdoc />
    public void Apply()
    {
        var settings = _settingsService.Current;
        // 只有影响 LocalSend 服务本身的配置变化才重启（设备名会写进组播宣告 / info）
        var signature = string.Join('\u001f',
            settings.LocalSendEnabled,
            settings.LocalSendPort,
            settings.LocalSendPin,
            settings.DeviceName);

        if (_appliedSignature == signature && IsRunning)
        {
            _logger.LogDebug("LocalSend 配置未变化，跳过重启");
            return;
        }

        Stop();

        _appliedSignature = signature;
        if (!settings.LocalSendEnabled)
        {
            return;
        }

        var port = settings.LocalSendPort is >= 1024 and <= 65535 ? settings.LocalSendPort : LocalSendProtocol.DefaultPort;

        try
        {
            var dataDirectory = Path.GetDirectoryName(_settingsService.SettingsFilePath) ?? AppContext.BaseDirectory;
            Directory.CreateDirectory(dataDirectory);
            _identity = LocalSendIdentity.LoadOrCreate(Path.Combine(dataDirectory, "localsend-identity.json"));
            _trustStore = LocalSendTrustStore.LoadOrCreate(Path.Combine(dataDirectory, "localsend-trusted.json"));

            // 官方客户端按该类型显示图标：手机/平板统一报 mobile
            var localSendDeviceType = settings.DeviceType is FileShare.Core.Models.DeviceType.Mobile
                or FileShare.Core.Models.DeviceType.Tablet
                    ? global::LocalSend.Core.Model.DeviceType.Mobile
                    : global::LocalSend.Core.Model.DeviceType.Desktop;

            var clientInfo = new ClientInfo
            {
                Alias = settings.DeviceName,
                Version = LocalSendProtocol.AnnounceVersion,
                DeviceType = localSendDeviceType,

                // 指纹 = 证书 DER 的 SHA-256（与官方一致）；既做设备身份，也用于组播过滤自己的消息
                Token = _identity.Fingerprint
            };

            var v2Config = new ServerConfigV2
            {
                Pin = string.IsNullOrWhiteSpace(settings.LocalSendPin) ? null : settings.LocalSendPin.Trim()
            };

            // 先确认本机证书能否被 Schannel 使用（私钥必须能落到密钥容器）。
            // 不能的话就退化为 HTTP 服务端 + 宣告 http，至少保证互通可用（而不是宣告 https 却握手失败）。
            var useHttps = true;
            try
            {
                // 统一走 FileShare.Crypto 的共享加载器（与 FileShare 自身 TLS 同一条路径）
                using var probeCertificate = TlsCertificateLoader.LoadWithPrivateKey(
                    _identity.CertPem, _identity.PrivateKeyPem, trace: LsLog.Trace);
                useHttps = !TlsCertificateLoader.LastLoadUsedEphemeralKey;
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                useHttps = false;
                _logger.LogWarning(ex, "校验本机 LocalSend 证书失败，退化为 HTTP");
            }

            var tlsConfig = useHttps
                ? new TlsConfig { Cert = _identity.CertPem, PrivateKey = _identity.PrivateKeyPem }
                : null;

            if (!useHttps)
            {
                _logger.LogWarning("本机无法持久化证书私钥，LocalSend 退化为 HTTP（无加密）");
                _uiBridge?.ShowToast(
                    Text("LocalSend HTTPS 不可用"),
                    Text("无法写入证书私钥（权限不足），已退化为 HTTP；可在官方客户端关闭加密后使用"));
            }

            _server = new LocalSendServer(port: (ushort)port, tlsConfig: tlsConfig, info: clientInfo, v2Config: v2Config);
            _cts = new CancellationTokenSource();
            _sender = new LocalSendSender(
                settings.DeviceName,
                _identity,
                _trustStore,
                _loggerFactory.CreateLogger<LocalSendSender>(),
                deviceType: localSendDeviceType);

            // 组播响应走 HTTPS（携带本机证书），否则官方客户端无法回连
            _discoveryClient = new LsHttpClientV2(_identity.PrivateKeyPem, _identity.CertPem);

            Observe(_server.StartAsync(_cts.Token), "LocalSend 服务监听");
            _eventLoop = Observe(Task.Run(() => RunEventLoopAsync(_server, _cts.Token)), "LocalSend 事件循环");
            Observe(Task.Run(() => CleanupPeersLoopAsync(_cts.Token)), "LocalSend 设备过期清理");

            // 组播宣告：让官方 LocalSend 客户端能发现本机
            try
            {
                _multicast = new MulticastDiscoveryService(
                    localInfo: clientInfo,
                    httpPort: (ushort)port,
                    protocol: useHttps ? ProtocolTypeV2.Https : ProtocolTypeV2.Http,
                    multicastGroup: MulticastDiscoveryService.DefaultMulticastGroup,
                    multicastPort: MulticastDiscoveryService.DefaultMulticastPort,
                    serverRunning: true,
                    httpClient: _discoveryClient);

                _multicast.DeviceDiscovered += OnPeerDiscovered;

                Observe(_multicast.StartListeningAsync(_cts.Token), "LocalSend 组播监听");
                Observe(_multicast.SendAnnouncementAsync(_cts.Token), "LocalSend 组播宣告");
            }
            catch (Exception ex)
            {
                // 组播失败不影响接收（用户仍可在官方客户端里手动指定 IP）
                _logger.LogWarning(ex, "LocalSend 组播宣告失败");
            }


            Endpoint = $"{(useHttps ? "https" : "http")}://{LocalAddress() ?? "127.0.0.1"}:{port}";
            LastError = null;
            _logger.LogInformation("LocalSend 互通已启用: {Endpoint}", Endpoint);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "启动 LocalSend 互通失败（端口 {Port} 可能被占用）", port);
            Stop();
            LastError = ex.Message;
            _uiBridge?.ShowToast(Text("LocalSend 互通启动失败"), ex.Message);
        }
    }

    /// <inheritdoc />
    public async Task<LocalSendPeer?> ProbePeerAsync(string ipAddress, int port, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ipAddress) || port is < 1 or > 65535 || _sender is null)
        {
            return null;
        }

        // 先试 HTTPS（mTLS + TOFU），失败再退 HTTP
        var peer = await _sender.ProbeAsync(ipAddress, port, cancellationToken).ConfigureAwait(false);
        if (peer is null)
        {
            return null;
        }

        var key = string.IsNullOrEmpty(peer.Fingerprint) ? $"{ipAddress}:{port}" : peer.Fingerprint;
        _peerTracker.Touch(key);
        if (_peerTracker.Add(key, peer))
        {
            _logger.LogInformation(
                "通过 IP 发现 LocalSend 设备: {Alias} ({Ip}:{Port}, {Protocol})",
                peer.Alias, peer.IpAddress, peer.Port, peer.Protocol);
            PeerDiscovered?.Invoke(peer);
        }

        return peer;
    }

    /// <summary>
    /// 把官方客户端注册信息并入设备列表（去重后触发 <see cref="PeerDiscovered"/>）。
    /// </summary>
    private bool RegisterPeerFromDto(IPAddress? ip, RegisterDtoV2 info, string source)
    {
        if (ip is null || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.None))
        {
            return false;
        }

        var fingerprint = string.IsNullOrWhiteSpace(info.Fingerprint) ? ip.ToString() : info.Fingerprint;
        var key = fingerprint;

        _peerTracker.Touch(key);
        if (_peerTracker.ContainsKey(key))
        {
            return false;
        }


        var peer = CreatePeer(
            key,
            string.IsNullOrWhiteSpace(info.Alias) ? ip.ToString() : info.Alias,
            ip.ToString(),
            info.Port == 0 ? (ushort)LocalSendProtocol.DefaultPort : info.Port,
            info.Protocol,
            fingerprint,
            info.DeviceType);

        if (!_peerTracker.Add(key, peer))
        {
            return false;
        }

        _logger.LogInformation(
            "发现 LocalSend 设备（{Source}）: {Alias} ({Ip}:{Port}, {Protocol})",
            source, peer.Alias, peer.IpAddress, peer.Port, peer.Protocol);
        PeerDiscovered?.Invoke(peer);
        return true;
    }

    /// <summary>统一构造 LocalSend 对端记录，保证设备 ID 前缀 / 默认端口 / 默认设备类型只有一份规则。</summary>
    private static LocalSendPeer CreatePeer(
        string key,
        string alias,
        string ipAddress,
        ushort port,
        ProtocolTypeV2 protocol,
        string fingerprint,
        global::LocalSend.Core.Model.DeviceType? deviceType)
        => new(
            DeviceId: LocalSendDefaults.DeviceIdPrefix + key,
            Alias: alias,
            IpAddress: ipAddress,
            Port: port,
            Protocol: protocol,
            Fingerprint: fingerprint,
            DeviceType: deviceType ?? global::LocalSend.Core.Model.DeviceType.Desktop);

    /// <summary>
    /// 周期性清理长时间不再宣告的 LocalSend 设备（对方下线 / 退出后不会再发包），
    /// 并通过 <see cref="PeerLost"/> 通知界面把设备从列表中移除。
    /// </summary>
    private async Task CleanupPeersLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(PeerCleanupIntervalMs));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                CleanupExpiredPeers();
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (ObjectDisposedException)
        {
            // 取消令牌已释放（宿主关闭竞态）
        }
    }

    private void CleanupExpiredPeers()
    {
        foreach (var peer in _peerTracker.RemoveExpired(TimeSpan.FromSeconds(PeerExpirySeconds)))
        {
            _logger.LogInformation("LocalSend 设备已离线: {Alias} ({Ip})", peer.Alias, peer.IpAddress);
            try
            {
                PeerLost?.Invoke(peer.DeviceId);
            }
            catch (Exception ex)
            {
                // 界面事件回调异常不能终止清理流程
                _logger.LogWarning(ex, "通知界面移除 LocalSend 设备失败");
            }
        }
    }

    private void OnPeerDiscovered(object? sender, MulticastPeerInfo info)
    {
        if (info.IP is null || info.IP.Equals(IPAddress.Any) || info.IP.Equals(IPAddress.None))
        {
            return;
        }

        var key = string.IsNullOrEmpty(info.Fingerprint) ? info.IP.ToString() : info.Fingerprint;
        _peerTracker.Touch(key);
        if (_peerTracker.ContainsKey(key))
        {
            return;
        }


        var peer = CreatePeer(
            key,
            string.IsNullOrWhiteSpace(info.Alias) ? info.IP.ToString() : info.Alias,
            info.IP.ToString(),
            info.Port,
            info.Protocol,
            info.Fingerprint ?? string.Empty,
            info.DeviceType);

        if (_peerTracker.Add(key, peer))
        {
            _logger.LogInformation("发现 LocalSend 设备: {Alias} ({Ip}:{Port})", peer.Alias, peer.IpAddress, peer.Port);
            PeerDiscovered?.Invoke(peer);
        }
    }

    private static string? LocalAddress()
    {
        try
        {
            var addresses = global::FileShare.Core.Network.LocalNetworkHelper.GetLocalIPv4Addresses();
            return addresses.Count > 0 ? addresses[0].ToString() : null;
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private void Stop()
    {
        // 清空签名：启动失败时下一次 Apply 必须能重新尝试
        _appliedSignature = null;

        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 忽略：已释放
        }

        try
        {
            _multicast?.Dispose();
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // 忽略：释放竞态
        }

        _sender = null;
        _discoveryClient?.Dispose();
        _discoveryClient = null;
        _peerTracker.Clear();
        _sessions.Clear();
        _messageTransfers.Clear();

        try
        {
            _server?.Dispose();
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SocketException or InvalidOperationException)
        {
            // 忽略：释放竞态 / 已停止
        }

        _multicast = null;
        _server = null;
        _cts?.Dispose();
        _cts = null;
        _eventLoop = null;
        Endpoint = null;
        LastError = null;
    }

    /// <inheritdoc />
    public void Dispose() => Stop();
}
