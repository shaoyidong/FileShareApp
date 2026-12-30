using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using FileShare.Core.Models;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 接收链路：接收请求确认、文件数据落盘、校验和提交与取消响应。
/// </summary>
public partial class TcpFileTransferService
{
    /// <summary>
    /// 处理发送文件请求。等待用户确认期间同时监听发送端是否断开（发送端取消/退出），
    /// 断开时立即以「发送方已取消」收尾并释放待确认状态，接收端不再停留在可接受状态。
    /// </summary>
    private async Task HandleSendFileRequest(Stream stream, TransferRequest request, Socket? peerSocket = null, CancellationToken cancellationToken = default)
    {
        var transferInfo = new FileTransferInfo
        {
            TransferId = request.TransferId,
            FileName = request.FileName,
            FileSize = request.FileSize,
            SenderId = request.SenderId,
            // 对端在请求里声明的设备名：未发现该设备时仍能显示「来自 xxx」并写入历史
            SenderDeviceName = string.IsNullOrWhiteSpace(request.SenderDeviceName) ? null : request.SenderDeviceName,
            ReceiverId = request.ReceiverId,
            Status = TransferStatus.Pending,
            Direction = TransferDirection.Receive,
            RelativePath = string.IsNullOrWhiteSpace(request.RelativePath) ? null : request.RelativePath,
        };

        // 创建TaskCompletionSource来等待用户选择
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _registry.SetPending(transferInfo.TransferId, tcs);
        var notified = false;
        void NotifyCompleted(TransferStatus status, string message)
        {
            if (notified)
            {
                return;
            }

            notified = true;
            transferInfo.Status = status;
            OnTransferCompleted?.Invoke(transferInfo, message);
        }

        try
        {
            _registry.Add(transferInfo);
            // 触发传输请求事件
            OnTransferRequestSendAndReceive?.Invoke(transferInfo);

            // 等待用户选择，同时监听：等待超时、发送端在确认前断开（取消）
            bool accepted = false;
            bool senderCancelled = false;
            bool timedOut = false;
            using (var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                var timeoutTask = Task.Delay(REQUEST_TIMEOUT_MS, waitCts.Token);
                var disconnectTask = WaitForPeerDisconnectAsync(peerSocket, waitCts.Token);
                var completed = await Task.WhenAny(tcs.Task, timeoutTask, disconnectTask).ConfigureAwait(false);

                if (completed == tcs.Task)
                {
                    accepted = await tcs.Task.ConfigureAwait(false);
                }
                else if (completed == timeoutTask)
                {
                    timedOut = true;
                }
                else
                {
                    senderCancelled = await disconnectTask.ConfigureAwait(false);
                    if (!senderCancelled)
                    {
                        timedOut = true;
                    }
                }

                waitCts.Cancel();
                try { await timeoutTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
                try { await disconnectTask.ConfigureAwait(false); } catch (OperationCanceledException) { }
            }

            if (senderCancelled)
            {
                // 发送端已断开：清理待确认请求与状态并通知界面；连接已不可用，不再回写响应
                _registry.RemovePending(transferInfo.TransferId);
                _registry.Remove(transferInfo.TransferId);
                NotifyCompleted(TransferStatus.Cancelled, TransferCancelReasons.SenderCancelled);
                _logger.LogInformation("发送方在接收确认前取消传输: {FileName} ({TransferId})", transferInfo.FileName, transferInfo.TransferId);
                return;
            }

            if (timedOut)
            {
                accepted = false;
                NotifyCompleted(TransferStatus.Cancelled, TransferCancelReasons.Timeout);
            }
            else if (!accepted)
            {
                NotifyCompleted(TransferStatus.Cancelled, TransferCancelReasons.ReceiverRejected);
                _logger.LogDebug("拒绝文件");
            }
            // 接受请求时保持Pending状态，实际传输开始时会在HandleFileData中设置为Transferring

            if (!accepted)
            {
                _registry.Remove(transferInfo.TransferId);
                _logger.LogDebug("从传输注册表移除被拒绝的请求");
            }

            // 断点续传：存在未完成的 .part 且长度合理时，告诉发送端从这里继续
            long resumeOffset = 0;
            if (accepted)
            {
                try
                {
                    var planned = _fileStore.ResolveTargets(request, transferInfo);
                    _registry.PlanTarget(transferInfo.TransferId, planned);
                    transferInfo.SavePath = planned.Directory;
                    transferInfo.SavedFileName = Path.GetFileName(planned.FinalPath);
                    transferInfo.FilePath = planned.FinalPath;

                    resumeOffset = _fileStore.DetectResumeOffset(planned.PartPath, request.FileSize);
                    if (resumeOffset > 0)
                    {
                        transferInfo.TransferredSize = resumeOffset;
                        _registry.SetPartPath(transferInfo.TransferId, planned.PartPath);
                        _logger.LogInformation("发现未完成的接收文件，可续传 {Offset} 字节: {Path}", resumeOffset, planned.PartPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "计算断点续传偏移失败，按从头传输处理");
                }
            }

            // 发送响应
            var response = new TransferResponse
            {
                TransferId = transferInfo.TransferId,
                Accepted = accepted,
                Message = accepted ? (resumeOffset > 0 ? "断点续传" : "准备接收文件") : "文件传输请求已被拒绝",
                ResumeOffset = resumeOffset
            };

            await TransferFrameCodec.SendResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("send response: {Response}", response);
        }
        catch (Exception ex)
        {
            // 发送响应时对端刚好断开属于发送端取消的预期路径；已通知过取消/拒绝的不要覆盖成 Failed
            if (!notified)
            {
                _logger.LogError(ex, "HandleSendFileRequest");
                NotifyCompleted(TransferStatus.Failed, $"异常: {ex.Message}");
            }
            else
            {
                _logger.LogDebug(ex, "发送文件请求响应失败（对端可能已断开）");
            }
        }
        finally
        {
            // 清理等待任务
            _registry.RemovePending(transferInfo.TransferId);
            _logger.LogDebug("清理等待任务");
        }
    }

    /// <summary>
    /// 等待发送端在接收方确认前断开连接。使用 <see cref="SocketFlags.Peek"/> 不消费任何字节：
    /// 等待确认期间发送端本不应再发送数据，一旦套接字可读（FIN 返回 0、TLS close_notify 有数据、
    /// 或 RST 异常）即视为发送端已取消 / 退出。
    /// </summary>
    private static async Task<bool> WaitForPeerDisconnectAsync(Socket? socket, CancellationToken cancellationToken)
    {
        if (socket is null)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 用户已做出选择或超时，停止等待
            }

            return false;
        }

        var probe = new byte[1];
        try
        {
            _ = await socket.ReceiveAsync(probe.AsMemory(), SocketFlags.Peek, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.ConnectionAborted
                                           or SocketError.Shutdown or SocketError.NotConnected)
        {
            return true;
        }
        catch (ObjectDisposedException)
        {
            return true;
        }
    }

    /// <summary>
    /// 处理文件数据。返回 <c>true</c> 表示已收到完整数据并进入等待校验阶段（同一连接可继续读后续帧）；
    /// 返回 <c>false</c> 表示本连接已不可继续复用（失败/取消后发送端可能仍在写文件原始字节，继续按帧读取会读到失步数据）。
    /// </summary>
    private async Task<bool> HandleFileData(Stream stream, TransferRequest request, CancellationToken cancellationToken = default)
    {
        if (!_registry.TryGet(request.TransferId, out var transferInfo))
        {
            await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "传输不存在", cancellationToken).ConfigureAwait(false);
            return false;
        }

        // 目标路径：优先复用请求阶段算好的结果（续传要求两边指向同一个 .part）
        if (!_registry.TryTakeTarget(request.TransferId, out var plannedPaths))
        {
            plannedPaths = _fileStore.ResolveTargets(request, transferInfo);
        }

        var (targetDirectory, finalFilePath, partFilePath) = plannedPaths;

        // 断点续传：发送端声明从 StartOffset 开始；不合法则按 0 处理（并丢弃旧 .part）
        var startOffset = request.StartOffset > 0 && request.StartOffset <= request.FileSize
            ? request.StartOffset
            : 0;

        if (startOffset == 0)
        {
            _fileStore.DeleteQuietly(partFilePath);
        }

        // 磁盘空间预检：空间不足时直接拒绝，避免写一半才失败（对大文件尤其重要）
        if (!_fileStore.HasEnoughFreeSpace(targetDirectory, request.FileSize))
        {
            _logger.LogWarning("磁盘空间预检未通过: 目录={Dir}, 需要={Required}字节", targetDirectory, request.FileSize);
            transferInfo.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(transferInfo, "磁盘空间不足");
            try
            {
                await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "接收方磁盘空间不足", cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "发送磁盘空间不足响应失败");
            }

            _registry.Release(request.TransferId);
            return false;
        }

        transferInfo.SavePath = targetDirectory;
        transferInfo.SavedFileName = Path.GetFileName(finalFilePath);
        transferInfo.FilePath = finalFilePath;
        _registry.SetPartPath(request.TransferId, partFilePath);

        // 这个操作创建了一个新的 CancellationTokenSource，
        // 它会在两个条件之一发生时取消：
        // 1. 外部 cancellationToken 被取消时
        // 2. 自己调用 cts.Cancel() 时
        bool isFailedOrCancelled = true;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            _registry.SetCancellation(request.TransferId, cts);

            transferInfo.Status = TransferStatus.Transferring;
            OnTransferProgressUpdated?.Invoke(transferInfo);

            Directory.CreateDirectory(targetDirectory);

            using var sha256 = SHA256.Create();
            var totalBytesRead = startOffset;

            // 续传：先对已存在的 .part 前缀重算哈希，保证最终校验和覆盖整个文件
            if (startOffset > 0 && File.Exists(partFilePath))
            {
                using var existing = new FileStream(partFilePath, FileMode.Open, FileAccess.Read, System.IO.FileShare.Read, BUFFER_SIZE, useAsync: false);
                var existingBuffer = new byte[BUFFER_SIZE];
                int existingRead;
                while ((existingRead = existing.Read(existingBuffer, 0, existingBuffer.Length)) > 0)
                {
                    sha256.TransformBlock(existingBuffer, 0, existingRead, null, 0);
                }

                transferInfo.TransferredSize = startOffset;
                _logger.LogInformation("断点续传：已有 {Offset} 字节，从该处继续接收", startOffset);
            }
            else if (startOffset > 0)
            {
                // 声明了续传但 .part 不见了：只能从头开始
                startOffset = 0;
                totalBytesRead = 0;
            }

            var fileStream = startOffset > 0
                ? new FileStream(partFilePath, FileMode.Append, FileAccess.Write, System.IO.FileShare.None, BUFFER_SIZE, useAsync: true)
                : new FileStream(partFilePath, FileMode.Create, FileAccess.Write, System.IO.FileShare.None, BUFFER_SIZE, useAsync: true);

            await using var fileStreamScope = fileStream;

            var buffer = new byte[BUFFER_SIZE];

            while (totalBytesRead < request.FileSize && !cts.Token.IsCancellationRequested)
            {
                int bytesToRead = (int)Math.Min(buffer.Length, request.FileSize - totalBytesRead);
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, bytesToRead), cts.Token).ConfigureAwait(false);
                if (bytesRead == 0)
                    break;

                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cts.Token).ConfigureAwait(false);
                totalBytesRead += bytesRead;

                Interlocked.Add(ref _totalBytesReceived, bytesRead);

                sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
                _progress.Report(transferInfo, totalBytesRead, OnTransferProgressUpdated, RequestTimeout);
            }

            await fileStream.FlushAsync(cts.Token).ConfigureAwait(false);

            if (cts.Token.IsCancellationRequested)
            {
                await OnReceiverCancelled(stream, transferInfo).ConfigureAwait(false);
                return false;
            }

            // 检查传输进度是否达到100%
            if (totalBytesRead >= request.FileSize)
            {
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                byte[] localHash = sha256.Hash!;

                transferInfo.ReceivedHash = localHash;
                transferInfo.Status = TransferStatus.WaitingChecksum;
                isFailedOrCancelled = false;

                // 启动超时监控（见下文）
                _ = MonitorChecksumTimeout(transferInfo, cts.Token);
                return true;
            }
            else
            {
                // 传输中断，没到100%
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "传输中断");

                try
                {
                    await TransferFrameCodec.SendErrorResponseAsync(transferInfo.TransferId, stream, "文件接收失败: 传输中断", cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "发送传输中断响应失败");
                }

                return false;
            }
        }
        catch (OperationCanceledException)
        {
            await OnReceiverCancelled(stream, transferInfo).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex)
        {
            transferInfo.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(transferInfo, $"异常: {ex.Message}");
            _logger.LogError(ex, "接收文件数据失败: {FileName}", request.FileName);

            try
            {
                await TransferFrameCodec.SendErrorResponseAsync(transferInfo.TransferId, stream, "文件接收失败: " + ex.Message, cts.Token).ConfigureAwait(false);
            }
            catch (Exception sendEx)
            {
                _logger.LogDebug(sendEx, "发送接收失败响应失败");
            }

            return false;
        }
        finally
        {
            _progress.Remove(transferInfo.TransferId);

            if (isFailedOrCancelled)
            {
                // 中断/取消时保留 .part：下次重试同一文件可直接续传
                _registry.Release(request.TransferId);
            }
        }
    }

    private async Task MonitorChecksumTimeout(FileTransferInfo transferInfo, CancellationToken cancellationToken)
    {
        bool isFailedOrCancelled = true;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(WAIT_CHECKSUM_TIMEOUT_MS), cancellationToken);
            // 超时且状态仍为 WaitingChecksum 时，自动取消
            if (transferInfo.Status == TransferStatus.WaitingChecksum)
            {
                _logger.LogWarning("传输 {TransferId} 等待校验和超时，自动取消", transferInfo.TransferId);
                // 触发失败事件
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "等待校验和超时");
            }
            else if (transferInfo.Status == TransferStatus.Completed)
            {
                isFailedOrCancelled = false;
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消（收到校验和后会取消此监控）
        }
        finally
        {
            // 清理（避免内存泄漏）；未完成时连同临时文件一起丢弃
            var partPath = _registry.Release(transferInfo.TransferId);
            if (isFailedOrCancelled)
            {
                _fileStore.DeleteQuietly(partPath);
            }

            _progress.Remove(transferInfo.TransferId);
        }
    }

    private async Task HandleFileChecksumRequest(Stream stream, TransferRequest request, CancellationToken cancellationToken)
    {
        if (!_registry.TryGet(request.TransferId, out var transferInfo))
        {
            await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "传输不存在", cancellationToken).ConfigureAwait(false);
            return;
        }

        bool isFailedOrCancelled = true;
        try
        {
            if (transferInfo.Status != TransferStatus.WaitingChecksum || transferInfo.ReceivedHash == null)
            {
                await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "传输未处于等待校验状态", cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!_registry.TryGetCancellation(request.TransferId, out var cts) || cts.IsCancellationRequested)
            {
                await TransferFrameCodec.SendErrorResponseAsync(request.TransferId, stream, "传输已取消", cancellationToken).ConfigureAwait(false);
                return;
            }

            bool valid = string.Equals(Convert.ToHexString(transferInfo.ReceivedHash), request.Checksum, StringComparison.OrdinalIgnoreCase);

            // 校验通过后先把 .part 提交为正式文件，**再**回复 Accepted：
            // 这样发送方拿到「成功」时，文件一定已经落在磁盘上（避免「回复成功但落盘失败」的不一致）。
            if (valid)
            {
                if (_registry.TryTakePartPath(request.TransferId, out var partPath) &&
                    transferInfo.SavedFileName is { } savedName &&
                    transferInfo.SavePath is { } savedDirectory)
                {
                    valid = _fileStore.Commit(
                        partPath,
                        Path.Combine(savedDirectory, savedName),
                        out var committedPath);
                    if (valid)
                    {
                        transferInfo.FilePath = committedPath;
                        transferInfo.SavePath = Path.GetDirectoryName(committedPath) ?? savedDirectory;
                        transferInfo.SavedFileName = Path.GetFileName(committedPath);
                    }
                }
                else
                {
                    valid = false;
                }
            }

            var response = new TransferResponse
            {
                TransferId = request.TransferId,
                Accepted = valid,
                Message = valid ? "校验通过" : "校验失败"
            };
            await TransferFrameCodec.SendResponseAsync(stream, response, cancellationToken).ConfigureAwait(false);

            if (valid)
            {
                isFailedOrCancelled = false;
                transferInfo.Status = TransferStatus.Completed;
                OnTransferCompleted?.Invoke(transferInfo, null);
            }
            else
            {
                transferInfo.Status = TransferStatus.Failed;
                _logger.LogError("'{RequestFileName}'文件校验或落盘失败", request.FileName);
                OnTransferCompleted?.Invoke(transferInfo, "校验或落盘失败");
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "处理文件校验请求时发生错误: {TransferId}", request.TransferId);
        }
        finally
        {
            // 清理（避免内存泄漏）；失败时连临时文件一起删掉
            var partPath = _registry.Release(request.TransferId);
            if (isFailedOrCancelled)
            {
                _fileStore.DeleteQuietly(partPath);
            }

            _progress.Remove(request.TransferId);
        }
    }

    private async Task OnReceiverCancelled(Stream stream, FileTransferInfo transferInfo)
    {
        // 传输被取消
        transferInfo.Status = TransferStatus.Cancelled;
        OnTransferCompleted?.Invoke(transferInfo, "传输被接收方取消");

        // 发送取消响应给发送方
        try
        {
            await TransferFrameCodec.SendErrorResponseAsync(transferInfo.TransferId, stream, "传输被接收方取消", _cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "发送取消响应失败");
        }
    }
}
