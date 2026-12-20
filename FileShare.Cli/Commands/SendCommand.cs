using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using FileShare.Core.Models;
using FileShare.Core.Network.Discovery;
using FileShare.Core.Services;
using FileShare.LocalSend;

namespace FileShare.Cli.Commands;

/// <summary>send：向目标设备发送文件、文件夹或文本消息（FileShare 协议或 LocalSend 协议）。</summary>
internal static class SendCommand
{
    public static async Task<int> RunAsync(CliContext ctx)
    {
        ctx.Args.EnsurePositionalCount(
            1,
            "fileshare send <目标地址> (--file <路径>... | --folder <目录>... | --text <文本> | --text-file <文件>) [--json]");

        var target = ctx.Parsed.Positionals[0].Trim();
        var protocol = ctx.Args.GetChoice("--protocol", "fileshare", "localsend") ?? "fileshare";
        var tlsOverride = ctx.Args.GetToggle("--tls", "--no-tls");
        var nameOverride = ctx.Args.GetString("--name");
        var portOverride = ctx.Args.GetInt("--port", 0, 65535);
        var parallelOverride = ctx.Args.GetInt("--parallel", 1, 4);
        var timeoutSeconds = ctx.Args.GetDouble("--timeout", 0.1, 3600) ?? 60;

        var filePaths = ctx.Args.GetStrings("--file").Select(path => path.Trim()).ToArray();
        var folderPaths = ctx.Args.GetStrings("--folder").Select(path => path.Trim()).ToArray();
        var text = ctx.Parsed.GetValue("--text");
        var textFile = ctx.Args.GetString("--text-file");

        if (text is not null && textFile is not null)
        {
            throw new CliUsageException("--text 与 --text-file 不能同时使用");
        }

        if (textFile is not null)
        {
            text = await ReadTextAsync(textFile, ctx.CancellationToken).ConfigureAwait(false);
        }

        if (filePaths.Length == 0 && folderPaths.Length == 0 && text is null)
        {
            throw new CliUsageException("至少需要指定 --file、--folder、--text 或 --text-file 之一");
        }

        foreach (var file in filePaths)
        {
            if (file.Length == 0)
            {
                throw new CliUsageException("--file 路径不能为空");
            }

            if (!File.Exists(file))
            {
                throw new CliUsageException($"文件不存在: {file}");
            }
        }

        foreach (var folder in folderPaths)
        {
            if (folder.Length == 0)
            {
                throw new CliUsageException("--folder 路径不能为空");
            }

            if (!Directory.Exists(folder))
            {
                throw new CliUsageException($"文件夹不存在: {folder}");
            }
        }

        if (nameOverride is { Length: 0 })
        {
            throw new CliUsageException("--name 不能为空");
        }

        if (protocol == "localsend" && portOverride is not null)
        {
            throw new CliUsageException("--port 仅适用于 fileshare 协议（LocalSend 发送会自动选择临时端口）");
        }

        var effective = CliSettings.Load(ctx, settings =>
        {
            if (nameOverride is not null)
            {
                settings.DeviceName = nameOverride;
            }

            if (tlsOverride is not null)
            {
                settings.TlsEnabled = tlsOverride.Value;
            }
        });
        var settings = effective.Settings;

        var stopwatch = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        SendResult result;
        var timedOut = false;
        try
        {
            if (protocol == "localsend")
            {
                result = await SendViaLocalSendAsync(
                    ctx, target, settings, filePaths, folderPaths, text, timeoutCts.Token).ConfigureAwait(false);
            }
            else
            {
                result = await SendViaFileShareAsync(
                    ctx, target, settings, portOverride, parallelOverride, filePaths, folderPaths, text, timeoutCts.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ctx.CancellationToken.IsCancellationRequested)
        {
            timedOut = true;
            result = new SendResult
            {
                Ok = false,
                Protocol = protocol,
                Target = target,
                Error = $"发送超时（{timeoutSeconds:0.##}s）",
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CliUsageException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = new SendResult
            {
                Ok = false,
                Protocol = protocol,
                Target = target,
                Error = ex.Message,
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }

        result = new SendResult
        {
            Ok = result.Ok,
            Protocol = result.Protocol,
            Target = result.Target,
            TargetIp = result.TargetIp,
            TargetPort = result.TargetPort,
            UsedTls = result.UsedTls,
            DurationMs = stopwatch.ElapsedMilliseconds,
            Error = result.Error,
            Items = result.Items,
            Transfers = result.Transfers
        };

        ctx.WriteResult(result, CliJsonContext.Default.SendResult, RenderHuman);
        if (timedOut)
        {
            return 3;
        }

        return result.Ok ? 0 : 1;
    }

    private static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (path == "-")
            {
                return await Console.In.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!File.Exists(path))
            {
                throw new CliUsageException($"文本文件不存在: {path}");
            }

            return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (CliUsageException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new CliUsageException($"读取文本文件失败: {ex.Message}");
        }
    }

    private static async Task<SendResult> SendViaFileShareAsync(
        CliContext ctx,
        string target,
        AppSettings settings,
        int? localPortOverride,
        int? parallelOverride,
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string> folderPaths,
        string? text,
        CancellationToken cancellationToken)
    {
        var defaultTargetPort = settings.TransferPort;
        if (!DeviceAddress.TryParse(target, defaultTargetPort, out var address, out var parseError))
        {
            throw new CliUsageException($"无法解析目标地址 '{target}': {parseError}");
        }

        if (localPortOverride is not null && localPortOverride != 0 && localPortOverride < 1024)
        {
            throw new CliUsageException("--port 只能是 0（临时端口）或 1024~65535");
        }

        // 发送端本身不需要固定监听端口：默认 0 由系统分配临时端口，避免与正在运行的应用冲突
        var senderSettings = settings.Clone();
        senderSettings.TransferPort = localPortOverride ?? 0;

        var manager = CliServices.CreateManager(
            ctx.DataDir,
            senderSettings,
            ctx.LoggerFactory,
            discoveryEnabled: false,
            noopTransfer: false);

        var completions = new List<(FileTransferInfo Info, string? Message)>();
        var completionGate = new object();
        manager.OnTransferCompleted += (info, message) =>
        {
            if (info.Direction != TransferDirection.Send)
            {
                return;
            }

            lock (completionGate)
            {
                completions.Add((info, message));
            }
        };

        try
        {
            await manager.StartServicesAsync().ConfigureAwait(false);

            var explicitPort = CliServices.HasExplicitPort(target);
            DeviceInfo? probed = null;
            try
            {
                var localDevice = manager.GetLocalDeviceInfo();
                var probeService = new DeviceProbeService(localDevice, address.Port, ctx.LoggerFactory);
                probed = await probeService.ProbeAsync(target, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ctx.WriteError($"探测目标失败（将按直连处理）: {ex.Message}");
            }

            var targetPort = explicitPort
                ? address.Port
                : probed is { Port: > 0 } ? probed.Port : address.Port;
            var targetDevice = new DeviceInfo
            {
                DeviceId = probed?.DeviceId ?? $"manual:{address.Host}-{targetPort}",
                DeviceName = probed?.DeviceName ?? address.Host,
                IpAddress = probed?.IpAddress ?? address.Host,
                Port = targetPort,
                DeviceType = probed?.DeviceType ?? DeviceType.Desktop,
                SupportsTls = probed?.SupportsTls ?? senderSettings.TlsEnabled,
                LastSeen = DateTime.Now
            };

            var usedTls = senderSettings.TlsEnabled && targetDevice.SupportsTls;
            var items = new List<SendItemResult>();
            var overallOk = true;

            if (filePaths.Count > 0)
            {
                var before = SnapshotCompletions(completions, completionGate);
                var filesOk = await manager
                    .SendFilesAsync(
                        filePaths,
                        targetDevice,
                        null,
                        parallelOverride ?? senderSettings.ParallelTransfers,
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
                var newCompletions = NewCompletions(completions, completionGate, before);
                foreach (var filePath in filePaths)
                {
                    var name = Path.GetFileName(filePath);
                    var record = newCompletions.LastOrDefault(item =>
                        !item.Info.IsMessage && string.Equals(item.Info.FileName, name, StringComparison.Ordinal));
                    var success = record.Info is not null
                        ? record.Info.Status == TransferStatus.Completed
                        : filePaths.Count == 1 && filesOk;
                    items.Add(new SendItemResult
                    {
                        Kind = "file",
                        Name = name,
                        Path = Path.GetFullPath(filePath),
                        Size = new FileInfo(filePath).Length,
                        Success = success,
                        Error = success ? null : record.Message ?? "发送失败"
                    });
                }

                if (!filesOk)
                {
                    overallOk = false;
                }
            }

            foreach (var folderPath in folderPaths)
            {
                var before = SnapshotCompletions(completions, completionGate);
                var folderOk = await manager
                    .SendFolderAsync(
                        folderPath,
                        targetDevice,
                        null,
                        parallelOverride ?? senderSettings.ParallelTransfers,
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
                var newCompletions = NewCompletions(completions, completionGate, before);
                var error = newCompletions
                    .FirstOrDefault(item => item.Info.Status != TransferStatus.Completed).Message;
                items.Add(new SendItemResult
                {
                    Kind = "folder",
                    Name = new DirectoryInfo(folderPath).Name,
                    Path = Path.GetFullPath(folderPath),
                    Success = folderOk,
                    Error = folderOk ? null : error ?? "发送失败"
                });

                if (!folderOk)
                {
                    overallOk = false;
                }
            }

            if (text is not null)
            {
                var before = SnapshotCompletions(completions, completionGate);
                var textOk = await manager
                    .SendTextMessageAsync(text, targetDevice, cancellationToken)
                    .ConfigureAwait(false);
                var newCompletions = NewCompletions(completions, completionGate, before);
                var record = newCompletions.LastOrDefault(item => item.Info.IsMessage);
                var success = textOk && (record.Info is null || record.Info.Status == TransferStatus.Completed);
                items.Add(new SendItemResult
                {
                    Kind = "text",
                    Name = SummarizeText(text),
                    Size = Encoding.UTF8.GetByteCount(text),
                    Success = success,
                    Error = success ? null : record.Message ?? "发送失败"
                });

                if (!success)
                {
                    overallOk = false;
                }
            }

            List<SendTransferDto> transfers;
            lock (completionGate)
            {
                transfers = completions
                    .Select(item => new SendTransferDto
                    {
                        TransferId = item.Info.TransferId,
                        FileName = item.Info.FileName,
                        FileSize = item.Info.FileSize,
                        TransferredSize = item.Info.TransferredSize,
                        Status = CliServices.ToStatusText(item.Info.Status),
                        Error = item.Message,
                        IsMessage = item.Info.IsMessage,
                        Message = item.Info.MessageText
                    })
                    .ToList();
            }

            return new SendResult
            {
                Ok = overallOk && items.Count > 0 && items.All(item => item.Success),
                Protocol = "fileshare",
                Target = target,
                TargetIp = targetDevice.IpAddress,
                TargetPort = targetDevice.Port,
                UsedTls = usedTls,
                Error = overallOk ? null : items.FirstOrDefault(item => !item.Success)?.Error ?? "发送失败",
                Items = items,
                Transfers = transfers
            };
        }
        catch (SocketException ex)
        {
            return new SendResult
            {
                Ok = false,
                Protocol = "fileshare",
                Target = target,
                Error = $"网络错误: {ex.Message}"
            };
        }
        finally
        {
            try
            {
                await manager.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ctx.WriteError($"停止发送端服务失败: {ex.Message}");
            }
        }
    }

    private static async Task<SendResult> SendViaLocalSendAsync(
        CliContext ctx,
        string target,
        AppSettings settings,
        IReadOnlyList<string> filePaths,
        IReadOnlyList<string> folderPaths,
        string? text,
        CancellationToken cancellationToken)
    {
        if (!DeviceAddress.TryParse(target, LocalSendDefaults.DefaultPort, out var address, out var parseError))
        {
            throw new CliUsageException($"无法解析目标地址 '{target}': {parseError}");
        }

        // 走完整的 LocalSendInteropHost 发送路径（与桌面端一致，含发送历史记录）；
        // 本机监听端口使用临时空闲端口，避免与正在运行的接收端 / 桌面端冲突。
        var runSettings = settings.Clone();
        runSettings.LocalSendEnabled = true;
        runSettings.LocalSendPort = CliServices.GetFreeTcpPort();
        var settingsService = new OverlaySettingsService(runSettings, Path.Combine(ctx.DataDir, "settings.json"));
        var database = new DatabaseService(Path.Combine(ctx.DataDir, "fileshare.db"), ctx.LoggerFactory);
        var host = new LocalSendInteropHost(
            settingsService,
            new DesktopDirectoryService(),
            database,
            ctx.LoggerFactory,
            uiBridge: null);

        try
        {
            host.Apply();
            if (!host.IsRunning || !string.IsNullOrEmpty(host.LastError))
            {
                return new SendResult
                {
                    Ok = false,
                    Protocol = "localsend",
                    Target = target,
                    Error = $"LocalSend 互通启动失败: {host.LastError ?? "未知原因"}"
                };
            }

            LocalSendPeer? peer;
            try
            {
                peer = await host.ProbePeerAsync(address.Host, address.Port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new SendResult
                {
                    Ok = false,
                    Protocol = "localsend",
                    Target = target,
                    Error = $"探测 LocalSend 设备失败: {ex.Message}"
                };
            }

            if (peer is null)
            {
                return new SendResult
                {
                    Ok = false,
                    Protocol = "localsend",
                    Target = target,
                    TargetIp = address.Host,
                    TargetPort = address.Port,
                    Error = $"未找到 LocalSend 设备（{address}）"
                };
            }

            var items = new List<SendItemResult>();
            var overallOk = true;

            foreach (var filePath in filePaths)
            {
                var result = await host.SendFileAsync(peer, filePath, null, null, cancellationToken).ConfigureAwait(false);
                items.Add(new SendItemResult
                {
                    Kind = "file",
                    Name = Path.GetFileName(filePath),
                    Path = Path.GetFullPath(filePath),
                    Size = new FileInfo(filePath).Length,
                    Success = result.Success,
                    Error = result.Success ? null : result.Error ?? "发送失败"
                });
                if (!result.Success)
                {
                    overallOk = false;
                }
            }

            foreach (var folderPath in folderPaths)
            {
                var root = new DirectoryInfo(folderPath);
                var folderName = root.Name;
                var folderOk = true;
                string? firstError = null;
                foreach (var file in root.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relative = Path.Combine(folderName, Path.GetRelativePath(folderPath, file.FullName));
                    var result = await host.SendFileAsync(peer, file.FullName, relative, null, cancellationToken).ConfigureAwait(false);
                    if (!result.Success)
                    {
                        folderOk = false;
                        firstError ??= result.Error ?? "发送失败";
                    }
                }

                items.Add(new SendItemResult
                {
                    Kind = "folder",
                    Name = folderName,
                    Path = Path.GetFullPath(folderPath),
                    Success = folderOk,
                    Error = folderOk ? null : firstError ?? "发送失败"
                });
                if (!folderOk)
                {
                    overallOk = false;
                }
            }

            if (text is not null)
            {
                var result = await host.SendMessageAsync(peer, text, cancellationToken).ConfigureAwait(false);
                items.Add(new SendItemResult
                {
                    Kind = "text",
                    Name = SummarizeText(text),
                    Size = Encoding.UTF8.GetByteCount(text),
                    Success = result.Success,
                    Error = result.Success ? null : result.Error ?? "发送失败"
                });
                if (!result.Success)
                {
                    overallOk = false;
                }
            }

            return new SendResult
            {
                Ok = overallOk && items.Count > 0 && items.All(item => item.Success),
                Protocol = "localsend",
                Target = target,
                TargetIp = peer.IpAddress,
                TargetPort = peer.Port,
                UsedTls = peer.UsesHttps,
                Error = overallOk ? null : items.FirstOrDefault(item => !item.Success)?.Error ?? "发送失败",
                Items = items
            };
        }
        finally
        {
            host.Dispose();
        }
    }

    private static int SnapshotCompletions(
        List<(FileTransferInfo Info, string? Message)> completions,
        object gate)
    {
        lock (gate)
        {
            return completions.Count;
        }
    }

    private static List<(FileTransferInfo Info, string? Message)> NewCompletions(
        List<(FileTransferInfo Info, string? Message)> completions,
        object gate,
        int startIndex)
    {
        lock (gate)
        {
            return startIndex >= completions.Count
                ? new List<(FileTransferInfo, string?)>()
                : completions.GetRange(startIndex, completions.Count - startIndex);
        }
    }

    private static string SummarizeText(string text)
    {
        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 40 ? singleLine : singleLine[..40] + "…";
    }

    private static void RenderHuman(SendResult result)
    {
        var status = result.Ok ? "成功" : "失败";
        var tls = result.Protocol == "fileshare" ? (result.UsedTls ? "TLS" : "明文") : (result.UsedTls ? "HTTPS" : "HTTP");
        Console.WriteLine(
            $"发送{status}: 协议={result.Protocol} 目标={result.TargetIp}:{result.TargetPort} 传输={tls} 耗时={result.DurationMs}ms");
        foreach (var item in result.Items)
        {
            var mark = item.Success ? "✓" : "✗";
            var error = string.IsNullOrEmpty(item.Error) ? string.Empty : $"  错误: {item.Error}";
            Console.WriteLine($"  {mark} [{item.Kind}] {item.Name}{error}");
        }

        if (!result.Ok && !string.IsNullOrEmpty(result.Error))
        {
            Console.WriteLine($"  失败原因: {result.Error}");
        }
    }
}
