using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using FileShare.LocalSend;

namespace FileShare.Cli.Commands;

/// <summary>
/// smoke：一键端到端自检。在隔离数据目录内启动真实服务（FileShare 明文 / TLS / 文件夹 / 文本，
/// 以及 LocalSend 本机回环），逐项校验落盘字节、事件与历史记录。
/// </summary>
internal static class SmokeCommand
{
    private const int StepTimeoutSeconds = 30;

    public static async Task<int> RunAsync(CliContext ctx)
    {
        ctx.Args.EnsurePositionalCount(0, "fileshare smoke [--keep] [--json]");
        var keep = ctx.Args.HasFlag("--keep");
        var persistent = keep || !string.IsNullOrWhiteSpace(ctx.Parsed.GetValue("--data-dir"));
        var root = ctx.DataDir;
        var stopwatch = Stopwatch.StartNew();
        var steps = new List<SmokeStepResult>();

        var runners = new (string Name, Func<CancellationToken, Task<string>> Run)[]
        {
            ("fileshare-plain-file", ct => RunFileShareFileStepAsync(ctx, root, "plain", tls: false, ct)),
            ("fileshare-folder", ct => RunFileShareFolderStepAsync(ctx, root, ct)),
            ("fileshare-tls-file", ct => RunFileShareFileStepAsync(ctx, root, "tls", tls: true, ct)),
            ("fileshare-text", ct => RunFileShareTextStepAsync(ctx, root, ct)),
            ("localsend-loopback", ct => RunLocalSendLoopbackStepAsync(ctx, root, ct))
        };

        foreach (var (name, run) in runners)
        {
            var stepWatch = Stopwatch.StartNew();
            using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken);
            stepCts.CancelAfter(TimeSpan.FromSeconds(StepTimeoutSeconds));
            try
            {
                var detail = await run(stepCts.Token).ConfigureAwait(false);
                steps.Add(new SmokeStepResult
                {
                    Name = name,
                    Status = "pass",
                    DurationMs = stepWatch.ElapsedMilliseconds,
                    Detail = detail
                });
            }
            catch (OperationCanceledException) when (!ctx.CancellationToken.IsCancellationRequested)
            {
                steps.Add(new SmokeStepResult
                {
                    Name = name,
                    Status = "fail",
                    DurationMs = stepWatch.ElapsedMilliseconds,
                    Error = $"步骤超时（{StepTimeoutSeconds}s）"
                });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                steps.Add(new SmokeStepResult
                {
                    Name = name,
                    Status = "fail",
                    DurationMs = stepWatch.ElapsedMilliseconds,
                    Error = ex.Message
                });
            }
        }

        stopwatch.Stop();
        var passed = steps.Count(step => step.Status == "pass");
        var failed = steps.Count - passed;
        var result = new SmokeResult
        {
            Ok = failed == 0,
            DurationMs = stopwatch.ElapsedMilliseconds,
            DataDir = root,
            Kept = persistent,
            Total = steps.Count,
            Passed = passed,
            Failed = failed,
            Steps = steps
        };

        ctx.WriteResult(result, CliJsonContext.Default.SmokeResult, RenderHuman);
        return result.Ok ? 0 : 1;
    }

    private static async Task<string> RunFileShareFileStepAsync(
        CliContext ctx,
        string root,
        string tag,
        bool tls,
        CancellationToken cancellationToken)
    {
        var stepRoot = PrepareStepDirectories(root, "step-fileshare-" + tag);
        var recvDir = Path.Combine(stepRoot, "recv");
        var sendDir = Path.Combine(stepRoot, "send");
        var recvDb = new DatabaseService(Path.Combine(recvDir, "db.sqlite"), ctx.LoggerFactory);
        var sendDb = new DatabaseService(Path.Combine(sendDir, "db.sqlite"), ctx.LoggerFactory);
        var recvDirs = new TempDirectoryService(Path.Combine(recvDir, "dirs"));
        var sendDirs = new TempDirectoryService(Path.Combine(sendDir, "dirs"));
        var recvPort = CliServices.GetFreeTcpPort();
        var sendPort = CliServices.GetFreeTcpPort();

        var recvCompletions = new ConcurrentQueue<(FileTransferInfo Info, string? Message)>();
        var recvManager = await StartNodeAsync(
            ctx,
            recvDir,
            "smoke-recv-" + tag,
            recvPort,
            tls,
            recvDb,
            recvDirs,
            _ => (true, null),
            (info, message) =>
            {
                if (info.Direction == TransferDirection.Receive)
                {
                    recvCompletions.Enqueue((info, message));
                }
            }).ConfigureAwait(false);

        FileShareServiceManager? sendManager = null;
        try
        {
            var sendCompletions = new ConcurrentQueue<(FileTransferInfo Info, string? Message)>();
            sendManager = await StartNodeAsync(
                ctx,
                sendDir,
                "smoke-send-" + tag,
                sendPort,
                tls,
                sendDb,
                sendDirs,
                _ => (false, null),
                (info, message) =>
                {
                    if (info.Direction == TransferDirection.Send)
                    {
                        sendCompletions.Enqueue((info, message));
                    }
                }).ConfigureAwait(false);

            var fileName = $"smoke-{tag}.txt";
            var sourcePath = Path.Combine(sendDir, fileName);
            var payload = new byte[64 * 1024];
            new Random(tls ? 2 : 1).NextBytes(payload);
            var originalHash = SHA256.HashData(payload);
            await File.WriteAllBytesAsync(sourcePath, payload, cancellationToken).ConfigureAwait(false);

            var target = new DeviceInfo
            {
                DeviceId = recvManager.GetLocalDeviceInfo().DeviceId,
                DeviceName = "smoke-recv-" + tag,
                IpAddress = "127.0.0.1",
                Port = recvPort,
                DeviceType = DeviceType.Desktop,
                SupportsTls = tls,
                LastSeen = DateTime.Now
            };

            var sent = await sendManager.SendSingleAsync(sourcePath, target, null, null, cancellationToken).ConfigureAwait(false);
            if (!sent)
            {
                throw new InvalidOperationException("发送返回 false" + FormatCompletionErrors(sendCompletions));
            }

            var expectedPath = Path.Combine(recvDirs.GetDocumentsDirectory(), fileName);
            var savedPath = await WaitForFileAsync(expectedPath, 4000, cancellationToken).ConfigureAwait(false);
            var savedBytes = await File.ReadAllBytesAsync(savedPath, cancellationToken).ConfigureAwait(false);
            if (!SHA256.HashData(savedBytes).AsSpan().SequenceEqual(originalHash))
            {
                throw new InvalidOperationException("接收文件内容与源文件不一致");
            }

            await WaitForHistoryAsync(
                recvDb,
                list => list.Any(entity =>
                    entity.Direction == TransferDirection.Receive &&
                    entity.FileName == fileName &&
                    entity.Status == TransferStatus.Completed),
                cancellationToken).ConfigureAwait(false);
            await WaitForHistoryAsync(
                sendDb,
                list => list.Any(entity =>
                    entity.Direction == TransferDirection.Send &&
                    entity.FileName == fileName &&
                    entity.Status == TransferStatus.Completed),
                cancellationToken).ConfigureAwait(false);

            if (tls)
            {
                var senderId = sendManager.GetLocalDeviceInfo().DeviceId;
                if (!sendManager.GetTrustedDevices().Any(item => item.DeviceId == target.DeviceId))
                {
                    throw new InvalidOperationException("发送端未记录接收端指纹");
                }

                if (!recvManager.GetTrustedDevices().Any(item => item.DeviceId == senderId))
                {
                    throw new InvalidOperationException("接收端未记录发送端指纹");
                }
            }

            return tls
                ? "TLS 双向认证传输 64KB 文件：字节校验一致，收发历史与双向指纹已记录"
                : "明文传输 64KB 文件：字节校验一致，收发历史已记录";
        }
        finally
        {
            if (sendManager is not null)
            {
                await DisposeQuietlyAsync(sendManager).ConfigureAwait(false);
            }

            await DisposeQuietlyAsync(recvManager).ConfigureAwait(false);
        }
    }

    private static async Task<string> RunFileShareFolderStepAsync(
        CliContext ctx,
        string root,
        CancellationToken cancellationToken)
    {
        var stepRoot = PrepareStepDirectories(root, "step-fileshare-folder");
        var recvDir = Path.Combine(stepRoot, "recv");
        var sendDir = Path.Combine(stepRoot, "send");
        var recvFilesDir = Path.Combine(recvDir, "recv-files");
        Directory.CreateDirectory(recvFilesDir);

        var recvDb = new DatabaseService(Path.Combine(recvDir, "db.sqlite"), ctx.LoggerFactory);
        var sendDb = new DatabaseService(Path.Combine(sendDir, "db.sqlite"), ctx.LoggerFactory);
        var recvDirs = new TempDirectoryService(Path.Combine(recvDir, "dirs"));
        var sendDirs = new TempDirectoryService(Path.Combine(sendDir, "dirs"));
        var recvPort = CliServices.GetFreeTcpPort();
        var sendPort = CliServices.GetFreeTcpPort();

        var recvManager = await StartNodeAsync(
            ctx,
            recvDir,
            "smoke-folder-recv",
            recvPort,
            tls: false,
            recvDb,
            recvDirs,
            _ => (true, recvFilesDir),
            (_, _) => { }).ConfigureAwait(false);

        FileShareServiceManager? sendManager = null;
        try
        {
            sendManager = await StartNodeAsync(
                ctx,
                sendDir,
                "smoke-folder-send",
                sendPort,
                tls: false,
                sendDb,
                sendDirs,
                _ => (false, null),
                (_, _) => { }).ConfigureAwait(false);

            var sourceFolder = Path.Combine(sendDir, "smoke-folder");
            var nested = Path.Combine(sourceFolder, "sub");
            Directory.CreateDirectory(nested);
            await File.WriteAllTextAsync(Path.Combine(sourceFolder, "a.txt"), "hello folder", cancellationToken).ConfigureAwait(false);
            var binary = new byte[4096];
            new Random(7).NextBytes(binary);
            var binaryPath = Path.Combine(nested, "b.bin");
            await File.WriteAllBytesAsync(binaryPath, binary, cancellationToken).ConfigureAwait(false);
            var binaryHash = SHA256.HashData(binary);

            var target = new DeviceInfo
            {
                DeviceId = recvManager.GetLocalDeviceInfo().DeviceId,
                DeviceName = "smoke-folder-recv",
                IpAddress = "127.0.0.1",
                Port = recvPort,
                DeviceType = DeviceType.Desktop,
                SupportsTls = false,
                LastSeen = DateTime.Now
            };

            var sent = await sendManager
                .SendFolderAsync(sourceFolder, target, null, 1, null, cancellationToken)
                .ConfigureAwait(false);
            if (!sent)
            {
                throw new InvalidOperationException("文件夹发送返回 false");
            }

            var savedText = Path.Combine(recvFilesDir, "smoke-folder", "a.txt");
            var savedBinary = Path.Combine(recvFilesDir, "smoke-folder", "sub", "b.bin");
            await WaitForFileAsync(savedText, 4000, cancellationToken).ConfigureAwait(false);
            await WaitForFileAsync(savedBinary, 4000, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(await File.ReadAllTextAsync(savedText, cancellationToken).ConfigureAwait(false), "hello folder", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("文件夹内文本文件内容不一致");
            }

            var savedBinaryBytes = await File.ReadAllBytesAsync(savedBinary, cancellationToken).ConfigureAwait(false);
            if (!SHA256.HashData(savedBinaryBytes).AsSpan().SequenceEqual(binaryHash))
            {
                throw new InvalidOperationException("文件夹内二进制文件内容不一致");
            }

            await WaitForHistoryAsync(
                recvDb,
                list => list.Count(entity =>
                    entity.Direction == TransferDirection.Receive &&
                    entity.Status == TransferStatus.Completed) >= 2,
                cancellationToken).ConfigureAwait(false);

            return "嵌套文件夹 2 个文件按相对路径落盘，内容校验一致，历史已记录";
        }
        finally
        {
            if (sendManager is not null)
            {
                await DisposeQuietlyAsync(sendManager).ConfigureAwait(false);
            }

            await DisposeQuietlyAsync(recvManager).ConfigureAwait(false);
        }
    }

    private static async Task<string> RunFileShareTextStepAsync(
        CliContext ctx,
        string root,
        CancellationToken cancellationToken)
    {
        var stepRoot = PrepareStepDirectories(root, "step-fileshare-text");
        var recvDir = Path.Combine(stepRoot, "recv");
        var sendDir = Path.Combine(stepRoot, "send");
        var recvDb = new DatabaseService(Path.Combine(recvDir, "db.sqlite"), ctx.LoggerFactory);
        var sendDb = new DatabaseService(Path.Combine(sendDir, "db.sqlite"), ctx.LoggerFactory);
        var recvDirs = new TempDirectoryService(Path.Combine(recvDir, "dirs"));
        var sendDirs = new TempDirectoryService(Path.Combine(sendDir, "dirs"));
        var recvPort = CliServices.GetFreeTcpPort();
        var sendPort = CliServices.GetFreeTcpPort();

        var recvCompletions = new ConcurrentQueue<(FileTransferInfo Info, string? Message)>();
        var recvManager = await StartNodeAsync(
            ctx,
            recvDir,
            "smoke-text-recv",
            recvPort,
            tls: true,
            recvDb,
            recvDirs,
            _ => (true, null),
            (info, message) =>
            {
                if (info.Direction == TransferDirection.Receive)
                {
                    recvCompletions.Enqueue((info, message));
                }
            }).ConfigureAwait(false);

        FileShareServiceManager? sendManager = null;
        try
        {
            sendManager = await StartNodeAsync(
                ctx,
                sendDir,
                "smoke-text-send",
                sendPort,
                tls: true,
                sendDb,
                sendDirs,
                _ => (false, null),
                (_, _) => { }).ConfigureAwait(false);

            var target = new DeviceInfo
            {
                DeviceId = recvManager.GetLocalDeviceInfo().DeviceId,
                DeviceName = "smoke-text-recv",
                IpAddress = "127.0.0.1",
                Port = recvPort,
                DeviceType = DeviceType.Desktop,
                SupportsTls = true,
                LastSeen = DateTime.Now
            };

            var text = "smoke-text-" + Guid.NewGuid().ToString("N")[..12];
            var sent = await sendManager.SendTextMessageAsync(text, target, cancellationToken).ConfigureAwait(false);
            if (!sent)
            {
                throw new InvalidOperationException("文本消息发送返回 false");
            }

            await WaitUntilAsync(
                () => recvCompletions.Any(item => item.Info.IsMessage && item.Info.MessageText == text),                
                4000,
                "接收端未收到文本消息完成事件",
                cancellationToken).ConfigureAwait(false);

            await WaitForHistoryAsync(
                recvDb,
                list => list.Any(entity =>
                    entity.Direction == TransferDirection.Receive &&
                    entity.Status == TransferStatus.Completed &&
                    entity.Message == text),
                cancellationToken).ConfigureAwait(false);
            await WaitForHistoryAsync(
                sendDb,
                list => list.Any(entity =>
                    entity.Direction == TransferDirection.Send &&
                    entity.Status == TransferStatus.Completed &&
                    entity.Message == text),
                cancellationToken).ConfigureAwait(false);

            return "TLS 文本消息往返一致，收发历史已记录";
        }
        finally
        {
            if (sendManager is not null)
            {
                await DisposeQuietlyAsync(sendManager).ConfigureAwait(false);
            }

            await DisposeQuietlyAsync(recvManager).ConfigureAwait(false);
        }
    }

    private static async Task<string> RunLocalSendLoopbackStepAsync(
        CliContext ctx,
        string root,
        CancellationToken cancellationToken)
    {
        var stepRoot = PrepareStepDirectories(root, "step-localsend");
        var recvDir = Path.Combine(stepRoot, "recv");
        var sendDir = Path.Combine(stepRoot, "send");
        var filesDir = Path.Combine(recvDir, "files");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(sendDir);

        var port = CliServices.GetFreeTcpPort();
        var recvSettings = new JsonAppSettingsService(Path.Combine(recvDir, "settings.json"), ctx.LoggerFactory);
        recvSettings.Update(settings =>
        {
            settings.DeviceName = "smoke-ls-recv";
            settings.DeviceType = DeviceType.Desktop;
            settings.LocalSendEnabled = true;
            settings.LocalSendPort = port;
            settings.LocalSendPin = string.Empty;
            settings.SaveDirectory = filesDir;
        });

        var recvDb = new DatabaseService(Path.Combine(recvDir, "db.sqlite"), ctx.LoggerFactory);
        var recvDirs = new TempDirectoryService(Path.Combine(recvDir, "dirs"));
        var bridge = new CliLocalSendBridge((_, _) => { }, () => true, () => { }, emitProgress: false);

        using var host = new LocalSendInteropHost(recvSettings, recvDirs, recvDb, ctx.LoggerFactory, bridge);
        host.FileReceived += path => bridge.HandleFileReceived(path);
        host.Apply();
        if (!host.IsRunning || !string.IsNullOrEmpty(host.LastError))
        {
            throw new InvalidOperationException($"LocalSend 宿主启动失败: {host.LastError ?? "未知原因"}");
        }

        // 发送端同样走 LocalSendInteropHost（覆盖宿主发送路径与发送历史），
        // 使用临时空闲端口作为自身 LocalSend 端口避免与本机接收端冲突。
        var sendSettings = new JsonAppSettingsService(Path.Combine(sendDir, "settings.json"), ctx.LoggerFactory);
        sendSettings.Update(settings =>
        {
            settings.DeviceName = "smoke-ls-send";
            settings.DeviceType = DeviceType.Desktop;
            settings.LocalSendEnabled = true;
            settings.LocalSendPort = CliServices.GetFreeTcpPort();
        });
        var sendDb = new DatabaseService(Path.Combine(sendDir, "db.sqlite"), ctx.LoggerFactory);
        var sendDirs = new TempDirectoryService(Path.Combine(sendDir, "dirs"));
        using var senderHost = new LocalSendInteropHost(sendSettings, sendDirs, sendDb, ctx.LoggerFactory, uiBridge: null);
        senderHost.Apply();
        if (!senderHost.IsRunning || !string.IsNullOrEmpty(senderHost.LastError))
        {
            throw new InvalidOperationException($"LocalSend 发送宿主启动失败: {senderHost.LastError ?? "未知原因"}");
        }

        LocalSendPeer? peer = null;
        var probeDeadline = Environment.TickCount64 + 8000;
        Exception? lastProbeError = null;
        while (peer is null && Environment.TickCount64 < probeDeadline && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                peer = await senderHost.ProbePeerAsync("127.0.0.1", port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastProbeError = ex;
            }

            if (peer is null)
            {
                await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }
        }

        if (peer is null)
        {
            throw new InvalidOperationException(
                "等待 LocalSend 服务就绪超时" + (lastProbeError is null ? string.Empty : $": {lastProbeError.Message}"));
        }

        var fileName = "smoke-localsend.bin";
        var sourcePath = Path.Combine(sendDir, fileName);
        var payload = new byte[16 * 1024];
        new Random(3).NextBytes(payload);
        var originalHash = SHA256.HashData(payload);
        await File.WriteAllBytesAsync(sourcePath, payload, cancellationToken).ConfigureAwait(false);

        var fileResult = await senderHost.SendFileAsync(peer, sourcePath, null, null, cancellationToken).ConfigureAwait(false);
        if (!fileResult.Success)
        {
            throw new InvalidOperationException($"LocalSend 发送文件失败: {fileResult.Error}");
        }

        var expectedPath = Path.Combine(filesDir, fileName);
        var savedPath = await WaitForFileAsync(expectedPath, 5000, cancellationToken).ConfigureAwait(false);
        var savedBytes = await File.ReadAllBytesAsync(savedPath, cancellationToken).ConfigureAwait(false);
        if (!SHA256.HashData(savedBytes).AsSpan().SequenceEqual(originalHash))
        {
            throw new InvalidOperationException("LocalSend 接收文件内容不一致");
        }

        var message = "smoke-localsend-" + Guid.NewGuid().ToString("N")[..10];
        var messageResult = await senderHost.SendMessageAsync(peer, message, cancellationToken).ConfigureAwait(false);
        if (!messageResult.Success)
        {
            throw new InvalidOperationException($"LocalSend 发送文本失败: {messageResult.Error}");
        }

        await WaitUntilAsync(
            () => bridge.Messages.Any(item => item.Message == message),            
            5000,
            "接收端未捕获 LocalSend 文本消息",
            cancellationToken).ConfigureAwait(false);

        await WaitForHistoryAsync(
            recvDb,
            list => list.Any(entity =>
                        entity.Direction == TransferDirection.Receive &&
                        entity.FileName == fileName &&
                        entity.Status == TransferStatus.Completed) &&
                    list.Any(entity =>
                        entity.Direction == TransferDirection.Receive &&
                        entity.Status == TransferStatus.Completed &&
                        entity.Message == message),
            cancellationToken,
            5000).ConfigureAwait(false);

        await WaitForHistoryAsync(
            sendDb,
            list => list.Any(entity =>
                        entity.Direction == TransferDirection.Send &&
                        entity.FileName == fileName &&
                        entity.Status == TransferStatus.Completed) &&
                    list.Any(entity =>
                        entity.Direction == TransferDirection.Send &&
                        entity.Status == TransferStatus.Completed &&
                        entity.Message == message),
            cancellationToken,
            5000).ConfigureAwait(false);

        return $"协议={peer.Protocol} 宿主发送/接收双向回环成功（文件 + 文本），收发历史已记录";
    }

    private static async Task<FileShareServiceManager> StartNodeAsync(
        CliContext ctx,
        string dataDir,
        string deviceName,
        int port,
        bool tls,
        IDatabaseService database,
        IPlatformDirectoryService directories,
        Func<FileTransferInfo, (bool Accept, string? SavePath)> requestDecision,
        Action<FileTransferInfo, string?> onCompleted)
    {
        var settings = new AppSettings
        {
            DeviceName = deviceName,
            DeviceType = DeviceType.Desktop,
            TransferPort = port,
            TlsEnabled = tls
        };
        var manager = CliServices.CreateManager(
            dataDir,
            settings,
            ctx.LoggerFactory,
            discoveryEnabled: false,
            database: database,
            directoryService: directories);

        manager.OnTransferRequestSendAndReceive += info =>
        {
            if (info.Direction != TransferDirection.Receive || info.IsMessage)
            {
                return;
            }

            var (accept, savePath) = requestDecision(info);
            manager.HandleTransferRequest(info.TransferId, accept, savePath);
        };
        manager.OnTransferCompleted += (info, message) => onCompleted(info, message);
        await manager.StartServicesAsync().ConfigureAwait(false);
        return manager;
    }

    private static string PrepareStepDirectories(string root, string stepName)
    {
        var stepRoot = Path.Combine(root, stepName);
        Directory.CreateDirectory(Path.Combine(stepRoot, "recv"));
        Directory.CreateDirectory(Path.Combine(stepRoot, "send"));
        return stepRoot;
    }

    private static async Task DisposeQuietlyAsync(FileShareServiceManager manager)
    {
        try
        {
            await manager.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 清理异常不应覆盖步骤结果
        }
    }

    private static string FormatCompletionErrors(ConcurrentQueue<(FileTransferInfo Info, string? Message)> completions)
    {
        var messages = completions
            .Where(item => !string.IsNullOrEmpty(item.Message))
            .Select(item => $"{item.Info.FileName}: {item.Message}");
        var joined = string.Join("; ", messages);
        return joined.Length == 0 ? string.Empty : $"（{joined}）";
    }

    private static async Task<string> WaitForFileAsync(string path, int timeoutMs, CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (File.Exists(path))
            {
                return path;
            }

            await Task.Delay(30, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"等待文件落盘超时: {path}");
    }

    private static async Task WaitForHistoryAsync(
        DatabaseService database,
        Func<IReadOnlyList<ReceiveHistoryEntity>, bool> predicate,
        CancellationToken cancellationToken,
        int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var page = await database.GetReceiveHistoryPageAsync(200, null, null).ConfigureAwait(false);
            if (predicate(page))
            {
                return;
            }

            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException($"等待历史记录超时（当前 {page.Count} 条）");
            }

            await Task.Delay(40, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WaitUntilAsync(
        Func<bool> predicate,        
        int timeoutMs,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!predicate())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException(timeoutMessage);
            }

            await Task.Delay(30, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void RenderHuman(SmokeResult result)
    {
        Console.WriteLine(
            $"端到端自检{(result.Ok ? "通过" : "失败")}: {result.Passed}/{result.Total} 通过，耗时 {result.DurationMs}ms");
        foreach (var step in result.Steps)
        {
            var mark = step.Status == "pass" ? "PASS" : "FAIL";
            var detail = step.Status == "pass" ? step.Detail : step.Error;
            Console.WriteLine($"  [{mark}] {step.Name} ({step.DurationMs}ms) {detail}");
        }

        Console.WriteLine(result.Kept
            ? $"数据目录（已保留）: {result.DataDir}"
            : $"数据目录（已清理）: {result.DataDir}");
    }

    /// <summary>把各类系统目录映射到临时根目录下，避免 smoke 写入真实用户目录。</summary>
    private sealed class TempDirectoryService : IPlatformDirectoryService
    {
        private readonly string _root;

        public TempDirectoryService(string root)
        {
            _root = root;
        }

        public string GetDownloadsDirectory() => Path.Combine(_root, "Downloads");

        public string GetPicturesDirectory() => Path.Combine(_root, "Pictures");

        public string GetVideosDirectory() => Path.Combine(_root, "Videos");

        public string GetMusicDirectory() => Path.Combine(_root, "Music");

        public string GetDocumentsDirectory() => Path.Combine(_root, "Documents");
    }
}
