using System.Net;
using System.Net.Sockets;
using FileShare.Core.Crypto;
using FileShare.Core.Models;
using FileShare.Core.Network;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using FileShare.LocalSend;
using Microsoft.Extensions.Logging;

namespace FileShare.Cli;

/// <summary>CLI 复用 Core 服务时的公共工厂与网络辅助。</summary>
internal static class CliServices
{
    public static DiscoveryOptions DisabledDiscovery() => new()
    {
        EnableMdns = false,
        EnableUdpMulticast = false,
        EnableUdpBroadcast = false
    };

    public static FileShareServiceManager CreateManager(
        string dataDir,
        AppSettings settings,
        ILoggerFactory loggerFactory,
        bool discoveryEnabled,
        bool noopTransfer = false,
        IDatabaseService? database = null,
        IPlatformDirectoryService? directoryService = null)
    {
        var db = database ?? new DatabaseService(Path.Combine(dataDir, "fileshare.db"), loggerFactory);
        var dirs = directoryService ?? new DesktopDirectoryService();
        var options = new FileShareServiceManagerOptions
        {
            DeviceName = settings.DeviceName,
            DeviceType = settings.DeviceType,
            TransferPort = settings.TransferPort,
            TlsEnabled = settings.TlsEnabled,
            ConflictPolicy = settings.ConflictPolicy,
            UploadLimitKBps = settings.UploadLimitKBps,
            DiscoveryOptions = discoveryEnabled ? DiscoveryOptions.FromSettings(settings) : DisabledDiscovery()
        };

        var dependencies = new FileShareServiceDependencies
        {
            Discovery = discoveryEnabled ? null : new NoopDiscoveryCoordinator(),
            FileTransfer = noopTransfer ? new NoopFileTransferService() : null
        };

        return new FileShareServiceManager(options, dirs, db, loggerFactory, dependencies);
    }

    public static LocalSendSender CreateLocalSendSender(
        string dataDir,
        AppSettings settings,
        ILoggerFactory loggerFactory,
        TimeSpan? timeout = null)
    {
        var identity = LocalSendIdentity.LoadOrCreate(Path.Combine(dataDir, "localsend-identity.json"));
        var trustStore = LocalSendTrustStore.LoadOrCreate(Path.Combine(dataDir, "localsend-trusted.json"));
        var deviceType = settings.DeviceType is DeviceType.Mobile or DeviceType.Tablet
            ? global::LocalSend.Core.Model.DeviceType.Mobile
            : global::LocalSend.Core.Model.DeviceType.Desktop;

        return new LocalSendSender(
            settings.DeviceName,
            identity,
            trustStore,
            loggerFactory.CreateLogger<LocalSendSender>(),
            timeout ?? TimeSpan.FromSeconds(30),
            deviceType);
    }

    public static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public static (bool Ok, string? Error) CheckTcpPortAvailable(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            listener.Stop();
            return (true, null);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<(bool Reachable, string? Error)> CheckTcpReachableAsync(
        string host,
        int port,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(timeoutMs);
            await client.ConnectAsync(host, port, cts.Token).ConfigureAwait(false);
            return (true, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, "连接超时");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static async Task<bool> WaitForTcpListenerAsync(
        IPAddress address,
        int port,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(400);
                await client.ConnectAsync(address, port, cts.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 继续重试
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // 服务尚未监听，继续重试
            }

            try
            {
                await Task.Delay(80, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>判断用户输入的目标地址是否显式包含了端口。</summary>
    public static bool HasExplicitPort(string input)
    {
        var text = input.Trim();
        if (text.StartsWith('['))
        {
            var end = text.IndexOf(']');
            return end >= 0 && end + 1 < text.Length && text[end + 1] == ':';
        }

        return text.Count(ch => ch == ':') == 1;
    }

    public static DeviceDto ToDto(DeviceInfo device) => new()
    {
        DeviceId = device.DeviceId,
        DeviceName = device.DeviceName,
        IpAddress = device.IpAddress,
        Port = device.Port,
        DeviceType = device.DeviceType.ToString().ToLowerInvariant(),
        SupportsTls = device.SupportsTls,
        LastSeen = device.LastSeen
    };

    public static PeerDto ToDto(LocalSendPeer peer) => new()
    {
        DeviceId = peer.DeviceId,
        Alias = peer.Alias,
        IpAddress = peer.IpAddress,
        Port = peer.Port,
        Protocol = peer.UsesHttps ? "https" : "http",
        Fingerprint = peer.Fingerprint,
        DeviceType = peer.DeviceType.ToString().ToLowerInvariant(),
        UsesHttps = peer.UsesHttps,
        IsMobile = peer.IsMobileDevice
    };

    public static string ToStatusText(TransferStatus status) => status.ToString().ToLowerInvariant();
}

/// <summary>
/// 不执行实际发现的 IDeviceDiscoveryCoordinator 替身：发送 / 回环场景不需要自动发现，
/// 避免创建 UDP 套接字与产生无意义的告警日志。
/// </summary>
internal sealed class NoopDiscoveryCoordinator : IDeviceDiscoveryCoordinator
{
    public event Action<DeviceInfo>? OnDeviceDiscovered
    {
        add
        {
        }
        remove
        {
        }
    }

    public event Action<string>? OnDeviceRemoved
    {
        add
        {
        }
        remove
        {
        }
    }

    public Task<bool> StartAsync() => Task.FromResult(true);

    public Task StopAsync() => Task.CompletedTask;

    public Task SendServiceQueryAsync() => Task.CompletedTask;

    public Task StartAnnounceLoopAsync() => Task.CompletedTask;

    public bool InjectDevice(DeviceInfo device) => false;

    public IReadOnlyCollection<DeviceInfo>? GetDiscoveredDevices() => null;

    public void Dispose()
    {
    }
}

/// <summary>
/// 不执行实际传输的 IFileTransferService 替身：仅用于发现 / 探测命令，
/// 避免在桌面端已运行时抢占 TCP 传输端口。
/// </summary>
internal sealed class NoopFileTransferService : IFileTransferService
{
    public event Action<FileTransferInfo>? OnTransferRequestSendAndReceive
    {
        add
        {
        }
        remove
        {
        }
    }

    public event Action<FileTransferInfo>? OnTransferProgressUpdated
    {
        add
        {
        }
        remove
        {
        }
    }

    public event Action<FileTransferInfo, string?>? OnTransferCompleted
    {
        add
        {
        }
        remove
        {
        }
    }

    public bool TlsEnabled => false;

    public FingerprintStore? FingerprintStore => null;

    public Task StartAsync() => Task.CompletedTask;

    public Task StopAsync() => Task.CompletedTask;

    public Task StopAsync(TimeSpan gracefulTimeout) => Task.CompletedTask;

    public void Stop()
    {
    }

    public Task<bool> SendFileAsync(
        string filePath,
        DeviceInfo targetDevice,
        string senderId,
        string? relativePath = null,
        string? fileNameOverride = null,
        CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task<bool> SendTextMessageAsync(
        string text,
        DeviceInfo targetDevice,
        string senderId,
        string? senderDeviceName = null) => Task.FromResult(false);

    public void HandleTransferRequest(string transferId, bool accept, string? savePath = null)
    {
    }

    public void CancelTransfer(string transferId)
    {
    }

    public void Dispose()
    {
    }
}
