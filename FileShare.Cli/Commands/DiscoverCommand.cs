using System.Collections.Concurrent;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;

namespace FileShare.Cli.Commands;

/// <summary>discover：在局域网中发现 FileShare 与 LocalSend 设备。</summary>
internal static class DiscoverCommand
{
    public static async Task<int> RunAsync(CliContext ctx)
    {
        ctx.Args.EnsurePositionalCount(
            0,
            "fileshare discover [--duration <秒>] [--protocol all|fileshare|localsend] [--cidr <网段>] [--json]");

        var duration = ctx.Args.GetDouble("--duration", 0, 600) ?? 3;
        var protocol = ctx.Args.GetChoice("--protocol", "all", "fileshare", "localsend") ?? "all";
        var cidr = ctx.Args.GetString("--cidr");
        var includeFileShare = protocol is "all" or "fileshare";
        var includeLocalSend = protocol is "all" or "localsend";

        if (!string.IsNullOrEmpty(cidr) && !includeFileShare)
        {
            throw new CliUsageException("--cidr 网段扫描仅适用于 fileshare 协议（--protocol fileshare 或 all）");
        }

        var tlsOverride = ctx.Args.GetToggle("--tls", "--no-tls");
        var nameOverride = ctx.Args.GetString("--name");
        var portOverride = ctx.Args.GetInt("--port", 1, 65535);
        var localSendPortOverride = ctx.Args.GetInt("--localsend-port", 1, 65535);

        if (nameOverride is { Length: 0 })
        {
            throw new CliUsageException("--name 不能为空");
        }

        var effective = CliSettings.Load(ctx, settings =>
        {
            if (nameOverride is not null)
            {
                settings.DeviceName = nameOverride;
            }

            if (portOverride is not null)
            {
                settings.TransferPort = portOverride.Value;
            }

            if (tlsOverride is not null)
            {
                settings.TlsEnabled = tlsOverride.Value;
            }

            if (localSendPortOverride is not null)
            {
                settings.LocalSendPort = localSendPortOverride.Value;
            }

            if (includeLocalSend)
            {
                settings.LocalSendEnabled = true;
            }
        });
        var settings = effective.Settings;
        var warnings = new List<string>();
        if (includeLocalSend)
        {
            var (lsPortOk, _) = CliServices.CheckTcpPortAvailable(settings.LocalSendPort);
            if (!lsPortOk)
            {
                if (localSendPortOverride is not null)
                {
                    warnings.Add($"LocalSend 端口 {settings.LocalSendPort} 已被占用，服务端监听可能失败（发现仍可能通过组播工作）");
                }
                else
                {
                    settings.LocalSendPort = CliServices.GetFreeTcpPort();
                }
            }
        }
        var fileShareDevices = new ConcurrentDictionary<string, DeviceInfo>(StringComparer.Ordinal);
        var localSendPeers = new ConcurrentDictionary<string, LocalSendPeer>(StringComparer.Ordinal);
        int? scannedCount = null;

        FileShareServiceManager? manager = null;
        LocalSendInteropHost? host = null;
        try
        {
            if (includeFileShare)
            {
                manager = CliServices.CreateManager(
                    ctx.DataDir,
                    settings,
                    ctx.LoggerFactory,
                    discoveryEnabled: true,
                    noopTransfer: true);
                manager.OnDeviceDiscovered += device => fileShareDevices[device.DeviceId] = device;
                manager.OnDeviceRemoved += id => fileShareDevices.TryRemove(id, out _);
                await manager.StartServicesAsync().ConfigureAwait(false);
                await manager.RefreshDevicesAsync().ConfigureAwait(false);

                if (!string.IsNullOrEmpty(cidr))
                {
                    try
                    {
                        var scanned = await manager
                            .ScanSubnetAsync(cidr, null, ctx.CancellationToken)
                            .ConfigureAwait(false);
                        scannedCount = scanned.Count;
                        foreach (var device in scanned)
                        {
                            fileShareDevices[device.DeviceId] = device;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"网段扫描失败: {ex.Message}");
                    }
                }
            }

            if (includeLocalSend)
            {
                var directoryService = new DesktopDirectoryService();
                var database = new DatabaseService(Path.Combine(ctx.DataDir, "fileshare.db"), ctx.LoggerFactory);
                host = new LocalSendInteropHost(effective.Service, directoryService, database, ctx.LoggerFactory, uiBridge: null);
                host.PeerDiscovered += peer => localSendPeers[peer.DeviceId] = peer;
                host.PeerLost += id => localSendPeers.TryRemove(id, out _);
                host.Apply();

                if (!string.IsNullOrEmpty(host.LastError))
                {
                    warnings.Add($"LocalSend 服务启动失败: {host.LastError}");
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(duration), ctx.CancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (host is not null)
            {
                try
                {
                    host.Dispose();
                }
                catch (Exception ex)
                {
                    ctx.WriteError($"停止 LocalSend 服务失败: {ex.Message}");
                }
            }

            if (manager is not null)
            {
                try
                {
                    await manager.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ctx.WriteError($"停止发现服务失败: {ex.Message}");
                }
            }
        }

        var result = new DiscoverResult
        {
            Ok = true,
            Protocol = protocol,
            DurationSeconds = duration,
            ScannedCidrCount = scannedCount,
            FileShareDevices = fileShareDevices.Values
                .OrderBy(device => device.DeviceName, StringComparer.OrdinalIgnoreCase)
                .Select(CliServices.ToDto)
                .ToList(),
            LocalSendPeers = localSendPeers.Values
                .OrderBy(peer => peer.Alias, StringComparer.OrdinalIgnoreCase)
                .Select(CliServices.ToDto)
                .ToList(),
            Warnings = warnings
        };

        ctx.WriteResult(result, CliJsonContext.Default.DiscoverResult, RenderHuman);
        return 0;
    }

    private static void RenderHuman(DiscoverResult result)
    {
        Console.WriteLine($"发现完成（{result.DurationSeconds:0.##}s，协议 {result.Protocol}）");
        Console.WriteLine($"FileShare 设备（{result.FileShareDevices.Count} 台）:");
        if (result.FileShareDevices.Count == 0)
        {
            Console.WriteLine("  （无）");
        }

        foreach (var device in result.FileShareDevices)
        {
            Console.WriteLine(
                $"  - {device.DeviceName} [{device.DeviceType}] {device.IpAddress}:{device.Port} " +
                $"TLS={(device.SupportsTls ? "是" : "否")} id={device.DeviceId}");
        }

        Console.WriteLine($"LocalSend 设备（{result.LocalSendPeers.Count} 台）:");
        if (result.LocalSendPeers.Count == 0)
        {
            Console.WriteLine("  （无）");
        }

        foreach (var peer in result.LocalSendPeers)
        {
            Console.WriteLine(
                $"  - {peer.Alias} [{peer.DeviceType}/{peer.Protocol}] {peer.IpAddress}:{peer.Port} " +
                $"指纹={(peer.Fingerprint.Length > 16 ? peer.Fingerprint[..16] + "…" : peer.Fingerprint)}");
        }

        if (result.ScannedCidrCount is not null)
        {
            Console.WriteLine($"网段扫描命中 {result.ScannedCidrCount} 台");
        }

        foreach (var warning in result.Warnings)
        {
            Console.WriteLine($"[警告] {warning}");
        }
    }
}
