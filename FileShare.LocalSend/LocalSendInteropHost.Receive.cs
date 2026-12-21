using FileShare.Core.Common;
using FileShare.Core.Models;
using LocalSend.Core;
using LocalSend.Core.Http.DtoV2;
using LocalSend.Core.Http.Server;
using LocalSend.Core.Http.Server.Common;
using LocalSend.Core.Http.Server.V2;
using LocalSend.Core.Model;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FileShare.LocalSend;

public sealed partial class LocalSendInteropHost
{
    /// <summary>
    /// 处理 prepare-upload：登记传输项 → 请求用户确认（收藏设备可免确认）→ 回传决策。
    /// 独立任务执行，避免 60 秒确认窗口阻塞服务端事件循环；任何异常都必须回一个决策，
    /// 否则 HTTP 请求会一直挂起。
    /// </summary>
    private async Task HandlePrepareUploadAsync(ServerEventV2.PrepareUpload prepare)
    {
        try
        {
            // 发送方本身也是可回连的设备
            RegisterPeerFromDto(prepare.Ip, prepare.Info, "上传请求");

            var senderId = LocalSendDefaults.DeviceIdPrefix +
                           (string.IsNullOrWhiteSpace(prepare.Info.Fingerprint)
                               ? prepare.Ip.ToString()
                               : prepare.Info.Fingerprint);
            var senderName = string.IsNullOrWhiteSpace(prepare.Info.Alias)
                ? prepare.Ip.ToString()
                : prepare.Info.Alias;
            _sessions[prepare.SessionId] = new PeerSessionInfo(senderId, senderName);

            // 留空表示「按文件类型自动归类」，确认窗与自研 TCP 接收路径展示一致
            var saveDirectory = string.IsNullOrWhiteSpace(_settingsService.Current.SaveDirectory)
                ? null
                : _settingsService.Current.SaveDirectory;

            // 1) 文本消息：跳过确认流程，立即显示为「已完成」并写历史（不落盘）
            var messageIds = new HashSet<string>();
            foreach (var (fileId, file) in prepare.Files)
            {
                if (!LocalSendMessageCodec.IsTextMessage(file.FileType, file.Preview))
                {
                    continue;
                }

                messageIds.Add(fileId);
                await HandleIncomingMessageAsync(prepare.SessionId, fileId, file, senderId, senderName)
                    .ConfigureAwait(false);
            }

            var fileItems = prepare.Files
                .Where(pair => !LocalSendMessageCodec.IsTextMessage(pair.Value.FileType, pair.Value.Preview))
                .ToList();

            // 纯文本消息：直接 Accept（含该 fileId），官方客户端随后照常上传字节
            if (fileItems.Count == 0)
            {
                prepare.DecisionTx.TrySetResult(
                    new PrepareUploadDecisionV2.Accept(prepare.Files.Keys.ToHashSet()));
                _logger.LogInformation("LocalSend 文本消息已接收: {Alias}（{Count} 条）",
                    senderName, messageIds.Count);
                return;
            }

            // 2) 文件项：先在传输列表里显示「等待确认」，并登记待确认会话供发送端取消时撤销
            var pendingState = new PendingPrepareState
            {
                SessionId = prepare.SessionId,
                SenderId = senderId
            };
            foreach (var (fileId, file) in fileItems)
            {
                var pendingTransferId = TransferIdFor(prepare.SessionId, fileId);
                pendingState.Items.Add(new PendingPrepareItem(pendingTransferId, file.FileName, (long)file.Size));
                Report(ExternalTransferUpdate.For(
                    pendingTransferId, file.FileName, (long)file.Size,
                    TransferDirection.Receive, TransferStatus.Pending, senderId: senderId));
            }
            _pendingPrepares[prepare.SessionId] = pendingState;

            var totalSize = fileItems.Sum(pair => (long)pair.Value.Size);
            var description = fileItems.Count > 1
                ? $"共 {fileItems.Count} 个文件：" +
                  string.Join("、", fileItems.Take(3).Select(pair => pair.Value.FileName)) +
                  (fileItems.Count > 3 ? "…" : "")
                : fileItems[0].Value.FileName;

            // 与 FileShare 自有协议一致：非收藏设备需用户确认，收藏设备可免确认
            ExternalReceiveDecision decision;
            try
            {
                decision = _uiBridge is null
                    ? ExternalReceiveDecision.AcceptOnce // 无界面宿主（测试）保持原行为
                    : await _uiBridge.ConfirmReceiveAsync(new ExternalReceiveRequest(
                        senderId, senderName, description, totalSize, saveDirectory)
                    {
                        RequestId = prepare.SessionId,
                        TransferIds = pendingState.Items.Select(item => item.TransferId).ToList()
                    }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LocalSend 接收确认失败，拒绝本次上传");
                decision = ExternalReceiveDecision.Declined;
            }

            // 等待确认期间发送端已取消/断开：取消事件已上报终态并撤销界面等待，这里不再重复处理
            if (Volatile.Read(ref pendingState.Aborted) != 0)
            {
                _pendingPrepares.TryRemove(prepare.SessionId, out _);
                prepare.DecisionTx.TrySetResult(new PrepareUploadDecisionV2.Decline());
                return;
            }

            _pendingPrepares.TryRemove(prepare.SessionId, out _);

            if (!decision.Accept)
            {
                foreach (var (fileId, file) in fileItems)
                {
                    Report(ExternalTransferUpdate.For(
                        TransferIdFor(prepare.SessionId, fileId), file.FileName, (long)file.Size,
                        TransferDirection.Receive, TransferStatus.Cancelled, senderId: senderId));
                }

                // 混合会话里消息已经接收，仍要接受这些 fileId 让对端完成握手；否则整单拒绝
                prepare.DecisionTx.TrySetResult(messageIds.Count > 0
                    ? new PrepareUploadDecisionV2.Accept(messageIds)
                    : new PrepareUploadDecisionV2.Decline());
                _logger.LogInformation("LocalSend 上传请求被拒绝: {Alias}", senderName);
                return;
            }

            prepare.DecisionTx.TrySetResult(new PrepareUploadDecisionV2.Accept(prepare.Files.Keys.ToHashSet()));
            _logger.LogInformation(
                "LocalSend 上传请求已接受: {Alias}（{Count} 个文件，{MessageCount} 条消息）",
                senderName, fileItems.Count, messageIds.Count);
        }
        catch (Exception ex)
        {
            _pendingPrepares.TryRemove(prepare.SessionId, out _);
            _logger.LogError(ex, "处理 LocalSend 上传请求失败");
            prepare.DecisionTx.TrySetResult(new PrepareUploadDecisionV2.Decline());
        }
    }

    /// <summary>
    /// 发送端在接收端做出选择前取消 / 断开：撤销界面上的待确认等待，并把该会话的文件项标记为已取消。
    /// </summary>
    private void HandlePrepareUploadAborted(string sessionId)
    {
        if (!_pendingPrepares.TryRemove(sessionId, out var state))
        {
            _sessions.TryRemove(sessionId, out _);
            return;
        }

        if (Interlocked.Exchange(ref state.Aborted, 1) != 0)
        {
            return;
        }

        _uiBridge?.CancelReceiveRequest(sessionId);

        foreach (var item in state.Items)
        {
            Report(ExternalTransferUpdate.For(
                item.TransferId, item.FileName, item.Size,
                TransferDirection.Receive, TransferStatus.Cancelled,
                senderId: state.SenderId, errorMessage: TransferCancelReasons.SenderCancelled));
        }

        _sessions.TryRemove(sessionId, out _);
        _logger.LogInformation("LocalSend 发送端在接收确认前取消: {SessionId}", sessionId);
    }

    /// <summary>
    /// 文本消息在 prepare-upload 阶段就已完整到达：直接进传输列表、写接收历史、弹通知。
    /// 随后的 /upload 只是协议握手，字节会写到临时文件并立即删除。
    /// </summary>
    private async Task HandleIncomingMessageAsync(
        string sessionId, string fileId, FileDto file,
        string senderId, string senderName)
    {
        var text = LocalSendMessageCodec.DecodeMessagePreview(file.Preview);
        var transferId = TransferIdFor(sessionId, fileId);
        _messageTransfers[transferId] = 0;

        var size = Encoding.UTF8.GetByteCount(text);
        var summary = LocalSendMessageCodec.MessageSummary(text);

        Report(ExternalTransferUpdate.ForMessage(transferId, summary, text, size,
            TransferDirection.Receive, TransferStatus.Completed, senderId));

        await _historyRecorder.RecordIncomingMessageAsync(senderId, senderName, text, summary, size)
            .ConfigureAwait(false);

        // 弹窗展示全文 + 复制（替代原来只在传输列表里显示的 Toast）
        _uiBridge?.ShowTextMessage(senderName, text);
    }

    private async Task RunEventLoopAsync(LocalSendServer server, CancellationToken cancellationToken)
    {
        var v2 = server.State.V2;
        if (v2 is null)
        {
            return;
        }

        try
        {
            await foreach (var evt in v2.EventTx.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (evt)
                {
                    case ServerEventV2.Register register:
                        // 官方客户端主动注册到我们这里 —— 这是最可靠的发现来源，直接并入设备列表
                        if (RegisterPeerFromDto(register.Ip, register.Info, "注册"))
                        {
                            _logger.LogInformation("LocalSend 设备注册并加入列表: {Alias} ({Ip})", register.Info.Alias, register.Ip);
                        }
                        else
                        {
                            // 已知设备会周期性重复注册，降为 Debug，避免刷日志
                            _logger.LogDebug("LocalSend 设备重复注册: {Alias} ({Ip})", register.Info.Alias, register.Ip);
                        }

                        break;

                    case ServerEventV2.PrepareUpload prepare:
                        // 确认弹窗可能等待 60 秒，放到独立任务里，避免阻塞事件循环
                        _ = HandlePrepareUploadAsync(prepare);
                        break;

                    case ServerEventV2.PrepareUploadAborted aborted:
                        // 发送端在接收确认前取消 / 断开：撤销界面等待并上报已取消
                        HandlePrepareUploadAborted(aborted.SessionId);
                        break;

                    case ServerEventV2.FileUpload upload:
                        HandleFileUpload(upload);
                        break;

                    case ServerEventV2.SessionEnd ended:
                        _sessions.TryRemove(ended.SessionId, out _);
                        var prefix = $"ls-recv:{ended.SessionId}:";
                        foreach (var key in _messageTransfers.Keys
                                     .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
                                     .ToArray())
                        {
                            _messageTransfers.TryRemove(key, out _);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理 LocalSend 事件失败");
        }
    }

    private void HandleFileUpload(ServerEventV2.FileUpload upload)
    {
        var transferId = TransferIdFor(upload.SessionId, upload.FileId);
        var peer = _sessions.TryGetValue(upload.SessionId, out var info)
            ? info
            : new PeerSessionInfo("localsend", "LocalSend");
        var fileSize = (long)upload.File.Size;

        // 文本消息：正文已在 prepare-upload 阶段拿到，这里只完成官方客户端的上传握手，
        // 字节写到临时文件后立刻删除，绝不落到用户的保存目录
        if (_messageTransfers.ContainsKey(transferId) || LocalSendMessageCodec.IsTextMessage(upload.File.FileType, upload.File.Preview))
        {
            HandleMessageUpload(upload, transferId);
            return;
        }

        try
        {
            // 与自研 TCP 接收路径保持一致：未固定保存目录时按文件类型归类（图片/视频/音乐/文档/下载）
            var directory = string.IsNullOrWhiteSpace(_settingsService.Current.SaveDirectory)
                ? FileTypeHelper.GetDirectoryByFileType(upload.File.FileName, _directoryService)
                : _settingsService.Current.SaveDirectory!;

            Directory.CreateDirectory(directory);

            var fileName = FileNameHelper.SanitizeFileName(upload.File.FileName);
            var targetPath = FileNameHelper.ResolveTargetPath(directory, fileName, FileNameConflictPolicy.Rename);

            var resultTx = new TaskCompletionSource<Result<Unit, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            // 写入端每落盘一块就上报累计字节数；通道只保留最近值（DropOldest），界面刷新慢不会反压传输。
            var progressChannel = Channel.CreateBounded<ulong>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            });
            upload.TargetTx.TrySetResult(new FileUploadTarget.PathTarget(targetPath, resultTx, progressChannel));

            Report(ExternalTransferUpdate.For(transferId, fileName, fileSize,
                TransferDirection.Receive, TransferStatus.Transferring,
                senderId: peer.SenderId, savePath: targetPath));

            _ = WatchProgressAsync(transferId, fileName, targetPath, fileSize, peer, progressChannel.Reader, resultTx.Task);
            _ = WatchAsync(resultTx, targetPath, directory, fileName, transferId, fileSize, peer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "准备保存 LocalSend 文件失败");
            Report(ExternalTransferUpdate.For(transferId, upload.File.FileName, fileSize,
                TransferDirection.Receive, TransferStatus.Failed, senderId: peer.SenderId));
            upload.TargetTx.TrySetResult(new FileUploadTarget.PathTarget(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
                new TaskCompletionSource<Result<Unit, string>>()));
        }
    }

    /// <summary>文本消息的上传握手：返回一个临时路径，写入完成后删除。</summary>
    private void HandleMessageUpload(ServerEventV2.FileUpload upload, string transferId)
    {
        try
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "FileShare.LocalSend.Messages");
            Directory.CreateDirectory(tempDirectory);
            var tempPath = Path.Combine(tempDirectory, Guid.NewGuid().ToString("N") + ".tmp");

            var resultTx = new TaskCompletionSource<Result<Unit, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            upload.TargetTx.TrySetResult(new FileUploadTarget.PathTarget(tempPath, resultTx));

            _ = WatchMessageUploadAsync(resultTx.Task, tempPath, transferId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "准备文本消息上传握手失败");
            upload.TargetTx.TrySetResult(new FileUploadTarget.PathTarget(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")),
                new TaskCompletionSource<Result<Unit, string>>()));
        }
    }

    private async Task WatchMessageUploadAsync(Task completion, string tempPath, string transferId)
    {
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 握手失败也要清理；结果类型是 Result，不会以异常结束，这里仅作任务边界兜底
        }
        finally
        {
            _messageTransfers.TryRemove(transferId, out _);
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 临时文件清理失败不影响消息本身
            }
        }
    }

    /// <summary>消费写入端上报的累计字节数，把接收进度刷到传输列表；通道关闭即结束。</summary>
    private async Task WatchProgressAsync(
        string transferId, string fileName, string targetPath,
        long fileSize, PeerSessionInfo peer, ChannelReader<ulong> progressReader, Task completion)
    {
        try
        {
            await foreach (var written in progressReader.ReadAllAsync().ConfigureAwait(false))
            {
                Report(ExternalTransferUpdate.For(transferId, fileName, fileSize,
                    TransferDirection.Receive, TransferStatus.Transferring,
                    (long)Math.Min(written, (ulong)fileSize), peer.SenderId, targetPath));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "上报 LocalSend 接收进度失败: {TransferId}", transferId);
        }

        // 兜底：写入端异常退出时通道也会关闭；若结果已就绪但通道未上报完成态，由 WatchAsync 负责收尾。
        await completion.ConfigureAwait(false);
    }

    private async Task WatchAsync(
        TaskCompletionSource<Result<Unit, string>> resultTx,
        string targetPath,
        string directory,
        string fileName,
        string transferId,
        long fileSize,
        PeerSessionInfo peer)
    {
        try
        {
            var result = await resultTx.Task.ConfigureAwait(false);
            if (!result.IsOk)
            {
                _logger.LogWarning("LocalSend 文件保存失败: {Path} ({Error})", targetPath, result.Error);
                Report(ExternalTransferUpdate.For(transferId, fileName, fileSize,
                    TransferDirection.Receive, TransferStatus.Failed, senderId: peer.SenderId));
                return;
            }

            _logger.LogInformation("LocalSend 收到文件: {Path}", targetPath);
            Report(ExternalTransferUpdate.For(transferId, fileName, fileSize,
                TransferDirection.Receive, TransferStatus.Completed, fileSize,
                peer.SenderId, targetPath));

            await _historyRecorder.RecordReceivedFileAsync(peer.SenderId, peer.SenderName, directory, targetPath)
                .ConfigureAwait(false);

            FileReceived?.Invoke(targetPath);
            _uiBridge?.ShowToast(Text("收到 LocalSend 文件"), $"{fileName}（已保存到 {directory}）");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "等待 LocalSend 文件写入结果失败");
        }
    }
}
