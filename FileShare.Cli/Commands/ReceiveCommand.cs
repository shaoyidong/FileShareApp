using System.Net;
using System.Text.Json;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.LocalSend;

namespace FileShare.Cli.Commands;

/// <summary>receive：启动无界面接收端（FileShare TCP + 可选 LocalSend 互通），输出事件流。</summary>
internal static class ReceiveCommand
{
    public static async Task<int> RunAsync(CliContext ctx)
    {
        ctx.Args.EnsurePositionalCount(
            0,
            "fileshare receive [--port <端口>] [--save-dir <目录>] [--tls|--no-tls] [--localsend|--no-localsend] [--once|--max <数量>] [--timeout <秒>] [--json]");

        var portOverride = ctx.Args.GetInt("--port", 1, 65535);
        var nameOverride = ctx.Args.GetString("--name");
        var saveDirRaw = ctx.Args.GetString("--save-dir");
        var tlsOverride = ctx.Args.GetToggle("--tls", "--no-tls");
        var localSendToggle = ctx.Args.GetToggle("--localsend", "--no-localsend");
        var localSendPortOverride = ctx.Args.GetInt("--localsend-port", 1, 65535);
        var localSendPinOverride = ctx.Parsed.GetValue("--localsend-pin");
        var noDiscovery = ctx.Args.HasFlag("--no-discovery");
        var reject = ctx.Args.HasFlag("--reject");
        var progress = ctx.Args.HasFlag("--progress");
        var once = ctx.Args.HasFlag("--once");
        var maxCount = ctx.Args.GetInt("--max", 1, 1_000_000);
        var readyFile = ctx.Args.GetString("--ready-file");
        var timeoutSeconds = ctx.Args.GetDouble("--timeout", 0, 24 * 3600);

        if (nameOverride is { Length: 0 })
        {
            throw new CliUsageException("--name 不能为空");
        }

        if (saveDirRaw is { Length: 0 })
        {
            throw new CliUsageException("--save-dir 不能为空");
        }

        if (once && maxCount is not null)
        {
            throw new CliUsageException("--once 与 --max 不能同时使用");
        }

        if (readyFile is { Length: 0 })
        {
            throw new CliUsageException("--ready-file 不能为空");
        }

        var target = once ? 1 : maxCount;
        var effectiveTimeout = timeoutSeconds ?? (target is not null ? 60 : 0);
        var saveDir = saveDirRaw is null ? null : Path.GetFullPath(saveDirRaw);
        if (saveDir is not null)
        {
            Directory.CreateDirectory(saveDir);
        }

        var effective = CliSettings.Load(ctx, settings =>
        {
            if (portOverride is not null)
            {
                settings.TransferPort = portOverride.Value;
            }

            if (nameOverride is not null)
            {
                settings.DeviceName = nameOverride;
            }

            if (tlsOverride is not null)
            {
                settings.TlsEnabled = tlsOverride.Value;
            }

            if (localSendToggle is not null)
            {
                settings.LocalSendEnabled = localSendToggle.Value;
            }

            if (localSendPortOverride is not null)
            {
                settings.LocalSendPort = localSendPortOverride.Value;
            }

            if (localSendPinOverride is not null)
            {
                settings.LocalSendPin = localSendPinOverride.Trim();
            }

            if (saveDir is not null)
            {
                settings.SaveDirectory = saveDir;
            }

            if (noDiscovery)
            {
                settings.EnableMdns = false;
                settings.EnableMulticast = false;
                settings.EnableBroadcast = false;
            }
        });
        var settings = effective.Settings;
        var localSendEnabled = settings.LocalSendEnabled;

        var events = new EventStream(ctx.Json);
        var sink = new ReceiveEventSink(events);
        var waiter = new CompletionWaiter(target);

        FileShareServiceManager? manager = null;
        LocalSendInteropHost? host = null;
        CliLocalSendBridge? bridge = null;

        try
        {
            var directoryService = new DesktopDirectoryService();
            var database = new DatabaseService(Path.Combine(ctx.DataDir, "fileshare.db"), ctx.LoggerFactory);
            manager = CliServices.CreateManager(
                ctx.DataDir,
                settings,
                ctx.LoggerFactory,
                discoveryEnabled: !noDiscovery,
                database: database,
                directoryService: directoryService);

            manager.OnTransferRequestSendAndReceive += info =>
            {
                if (info.Direction != TransferDirection.Receive || info.IsMessage)
                {
                    return;
                }

                var accepted = !reject;
                sink.Request(info, accepted);
                try
                {
                    manager.HandleTransferRequest(info.TransferId, accepted, saveDir);
                }
                catch (Exception ex)
                {
                    ctx.WriteError($"处理接收请求失败: {ex.Message}");
                }
            };

            manager.OnTransferProgressUpdated += info =>
            {
                if (!progress || info.Direction != TransferDirection.Receive)
                {
                    return;
                }

                sink.Progress(info);
            };

            manager.OnTransferCompleted += (info, message) =>
            {
                if (info.Direction != TransferDirection.Receive)
                {
                    return;
                }

                sink.Completed(info, message);
                if (info.Status == TransferStatus.Completed)
                {
                    waiter.Record();
                }
            };

            manager.OnFirstUseTrusted += sink.TrustFirstUse;
            manager.OnFingerprintMismatch += sink.TrustMismatch;

            try
            {
                await manager.StartServicesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                sink.Error($"启动 FileShare 服务失败（端口 {settings.TransferPort}）: {ex.Message}");
                return 1;
            }

            if (localSendEnabled)
            {
                var (lsPortOk, lsPortError) = CliServices.CheckTcpPortAvailable(settings.LocalSendPort);
                if (!lsPortOk)
                {
                    sink.Error($"LocalSend 端口 {settings.LocalSendPort} 不可用: {lsPortError}");
                    return 1;
                }

                bridge = new CliLocalSendBridge(sink.Emit, () => !reject, waiter.Record, progress);
                host = new LocalSendInteropHost(effective.Service, directoryService, database, ctx.LoggerFactory, bridge);
                host.PeerDiscovered += sink.PeerDiscovered;
                host.PeerLost += sink.PeerLost;
                host.FileReceived += path => bridge.HandleFileReceived(path);
                host.Apply();

                if (!host.IsRunning || !string.IsNullOrEmpty(host.LastError))
                {
                    sink.Error($"启动 LocalSend 服务失败: {host.LastError ?? "未知原因"}");
                    return 1;
                }

                var listening = await CliServices
                    .WaitForTcpListenerAsync(IPAddress.Loopback, settings.LocalSendPort, 4000, ctx.CancellationToken)
                    .ConfigureAwait(false);
                if (!listening)
                {
                    sink.Error($"LocalSend 服务未能在端口 {settings.LocalSendPort} 监听");
                    return 1;
                }
            }

            var localDevice = manager.GetLocalDeviceInfo();
            var readyEvent = new CliEvent
            {
                Event = "ready",
                Source = "fileshare",
                DeviceId = localDevice.DeviceId,
                DeviceName = settings.DeviceName,
                IpAddress = localDevice.IpAddress,
                Port = settings.TransferPort,
                Tls = settings.TlsEnabled,
                SupportsTls = settings.TlsEnabled,
                SaveDirectory = saveDir ?? settings.SaveDirectory,
                DataDir = ctx.DataDir,
                LocalSendEndpoint = host?.Endpoint,
                LocalSendPort = localSendEnabled ? settings.LocalSendPort : null,
                Pid = Environment.ProcessId
            };

            if (readyFile is not null)
            {
                try
                {
                    WriteReadyFile(readyFile, readyEvent);
                }
                catch (Exception ex)
                {
                    sink.Error($"写入 --ready-file 失败: {ex.Message}");
                    return 1;
                }
            }

            sink.Ready(readyEvent);

            var reason = "cancelled";
            var exitCode = 0;

            if (target is not null)
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken);
                if (effectiveTimeout > 0)
                {
                    waitCts.CancelAfter(TimeSpan.FromSeconds(effectiveTimeout));
                }

                var cancelTask = Task.Delay(Timeout.Infinite, waitCts.Token);
                var finished = await Task.WhenAny(waiter.Completed, cancelTask).ConfigureAwait(false);
                if (finished == waiter.Completed)
                {
                    reason = "max_reached";
                    exitCode = 0;
                    await Task.Delay(300, CancellationToken.None).ConfigureAwait(false);
                }
                else if (ctx.CancellationToken.IsCancellationRequested)
                {
                    reason = "cancelled";
                    exitCode = 0;
                }
                else if (waiter.Count >= target.Value)
                {
                    reason = "max_reached";
                    exitCode = 0;
                }
                else
                {
                    reason = "timeout";
                    exitCode = 3;
                }
            }
            else
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken);
                if (effectiveTimeout > 0)
                {
                    waitCts.CancelAfter(TimeSpan.FromSeconds(effectiveTimeout));
                }

                try
                {
                    await Task.Delay(Timeout.Infinite, waitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 正常停止路径
                }

                reason = ctx.CancellationToken.IsCancellationRequested ? "cancelled" : "timeout";
                exitCode = 0;
            }

            sink.Stopped(reason, waiter.Count);
            return exitCode;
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
                    ctx.WriteError($"停止 FileShare 服务失败: {ex.Message}");
                }
            }
        }
    }

    private static void WriteReadyFile(string path, CliEvent readyEvent)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tempPath = fullPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(readyEvent, CliJsonContext.Default.CliEvent));
        File.Move(tempPath, fullPath, overwrite: true);
    }
}
