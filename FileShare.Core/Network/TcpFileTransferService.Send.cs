using System;
using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FileShare.Core.Common;
using FileShare.Core.Models;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 发送链路：请求协商、断点续传发送、有界 Channel 背压与响应监听。
/// </summary>
public partial class TcpFileTransferService
{
    /// <summary>
    /// 发送文件到指定设备。
    /// </summary>
    /// <param name="filePath">本地文件路径。</param>
    /// <param name="targetDevice">目标设备。</param>
    /// <param name="senderId">发送方设备 ID。</param>
    /// <param name="relativePath">文件夹传输时的相对路径（如 <c>相册/2024/a.jpg</c>），单文件传 null。</param>
    /// <param name="fileNameOverride">对端看到的文件名（用于文本消息这类本地临时文件名不同的场景）。</param>
    public async Task<bool> SendFileAsync(
        string filePath,
        DeviceInfo targetDevice,
        string senderId,
        string? relativePath = null,
        string? fileNameOverride = null,
        CancellationToken cancellationToken = default)
    {
        string? transferId = null;
        CancellationTokenSource? userCts = null;
        CancellationTokenSource? timeoutCts = null;
        FileTransferInfo? transferInfo = null;
        Stream? stream = null;
        try
        {
            if (!File.Exists(filePath))
            {
                _logger.LogWarning("文件不存在: {Path}", filePath);
                return false;
            }

            var fileInfo = new FileInfo(filePath);
            var displayName = string.IsNullOrWhiteSpace(fileNameOverride)
                ? fileInfo.Name
                : FileNameHelper.SanitizeFileName(fileNameOverride);

            transferId = Guid.NewGuid().ToString();

            transferInfo = new FileTransferInfo
            {
                TransferId = transferId,
                FileName = displayName,
                FileSize = fileInfo.Length,
                SenderId = senderId,
                ReceiverId = targetDevice.DeviceId,
                Status = TransferStatus.Pending,
                Direction = TransferDirection.Send,
                RelativePath = string.IsNullOrWhiteSpace(relativePath) ? null : relativePath,
                // 发送侧记住源文件绝对路径，供「发送历史」打开文件/定位使用
                FilePath = fileNameOverride is null ? filePath : null,
            };

            OnTransferRequestSendAndReceive?.Invoke(transferInfo);

            userCts = new CancellationTokenSource();
            _registry.SetCancellation(transferId, userCts);
            timeoutCts = new CancellationTokenSource(RequestTimeout);
            // 把调用方（发送队列 / 用户取消）的令牌并入：此前 queue.Cancel() 只能阻止
            // 「还没开始」的文件，正在等待对端响应的传输完全感知不到取消，任务会一直挂到
            // 超时，且取消的发送在历史里查无记录。
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(
                _cts.Token, userCts.Token, timeoutCts.Token, cancellationToken))
            {
                using var client = new TcpClient();
                // 连接到目标设备，添加超时
                await client.ConnectAsync(targetDevice.IpAddress, targetDevice.Port, cts.Token).ConfigureAwait(false);
                using (stream = client.GetStream())
                {
                    // 双方均启用 TLS 时升级到 SslStream（双向认证 + TOFU 校验对端证书）；
                    // 否则保持裸 TCP，向后兼容未启用 TLS 的旧版本对端。
                    if (_tls.IsEnabled && targetDevice.SupportsTls)
                    {
                        stream = await _tls.UpgradeOutboundAsync(stream, targetDevice.DeviceId, cts.Token).ConfigureAwait(false);
                    }

                    // 发送文件请求
                    var request = new TransferRequest
                    {
                        Type = TransferRequestType.SendFileRequest,
                        TransferId = transferId,
                        FileName = displayName,
                        FileSize = fileInfo.Length,
                        SenderId = senderId,
                        ReceiverId = targetDevice.DeviceId,
                        RelativePath = transferInfo.RelativePath,
                    };

                    await TransferFrameCodec.SendRequestAsync(stream, request, cts.Token).ConfigureAwait(false);

                    // 接收响应
                    var response = await TransferFrameCodec.ReceiveResponseAsync(stream, _logger, cts.Token).ConfigureAwait(false);

                    if (response?.Accepted ?? false)
                    {
                        // 发送文件数据，增加文件传输的超时时间
                        // 初始设置超时，后续会根据进度更新重置
                        timeoutCts.CancelAfter(RequestTimeout);
                        // 断点续传：接收端已有多少字节，就从那里开始发（旧接收端返回 0）
                        var resumeOffset = response.ResumeOffset > 0 && response.ResumeOffset < fileInfo.Length
                            ? response.ResumeOffset
                            : 0;

                        if (resumeOffset > 0)
                        {
                            transferInfo.TransferredSize = resumeOffset;
                            _logger.LogInformation("断点续传：已有 {Offset} 字节，从该处继续发送", resumeOffset);
                        }

                        var (dataSent, preReadResponse) = await SendFileDataAsync(stream, filePath, transferInfo, timeoutCts, resumeOffset, cancellationToken: cts.Token).ConfigureAwait(false);
                        //发送流程未被接收方取消
                        if (dataSent)
                        {
                            if (cts.IsCancellationRequested)
                            {
                                //发送方自行取消
                                if (userCts.IsCancellationRequested)
                                {
                                    await OnSenderCancelled(transferInfo, false).ConfigureAwait(false);
                                }
                                //发送方超时自行取消
                                if (timeoutCts.IsCancellationRequested)
                                {
                                    await OnSenderCancelled(transferInfo, true).ConfigureAwait(false);
                                }
                                return false;
                            }
                            else
                            {
                                // 接收完成响应：优先使用监听任务提前读到的响应，避免重复读取被阻塞
                                response = preReadResponse ?? await TransferFrameCodec.ReceiveResponseAsync(stream, _logger, cts.Token).ConfigureAwait(false);

                                if (response?.Accepted ?? false)
                                {
                                    transferInfo.Status = TransferStatus.Completed;
                                    OnTransferCompleted?.Invoke(transferInfo, null);
                                    return true;
                                }
                                else
                                {
                                    _logger.LogWarning("文件传输被接收方拒绝: {Message}", response?.Message);
                                }
                            }
                        }
                    }
                    else
                    {
                        _logger.LogWarning("文件请求被接收方拒绝: {Message}", response?.Message);
                    }
                }
            }

            transferInfo.Status = TransferStatus.Cancelled;
            OnTransferCompleted?.Invoke(transferInfo, "传输被接收方拒绝");
            return false;
        }
        catch (OperationCanceledException)
        {
            // 发送方自行取消 / 超时。无论取消发生在哪个阶段（连接建立前 / 等待确认 / 传输中），
            // 都要置为 Cancelled 并触发完成事件，否则这次取消的发送在历史里查无记录。
            if (transferInfo is not null && transferInfo.Status is not TransferStatus.Completed)
            {
                var cancelledByUser = userCts?.IsCancellationRequested == true
                    || cancellationToken.IsCancellationRequested;
                transferInfo.Status = TransferStatus.Cancelled;
                OnTransferCompleted?.Invoke(
                    transferInfo,
                    cancelledByUser ? "传输被发送方取消" : "传输超时");
            }
            return false;
        }
        catch (IOException ex) when (IsConnectionReset(ex))
        {
            _logger.LogWarning("连接被接收方中断: {Message}", ex.Message);
            if (transferInfo != null)
            {
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "连接被接收方中断");
            }
            return false;
        }
        catch (AuthenticationException ex)
        {
            // 同上：证书不匹配属于「已向用户告警」的预期拒绝，避免重复的错误堆栈
            _logger.LogWarning("与目标 {Device} 的 TLS 证书校验失败: {Reason}", targetDevice.DeviceId, ex.Message);
            if (transferInfo is not null)
            {
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, "TLS 证书校验失败");
            }
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "文件传输失败");
            if (transferInfo != null)
            {
                transferInfo.Status = TransferStatus.Failed;
                OnTransferCompleted?.Invoke(transferInfo, $"异常: " + ex.Message);
            }
            return false;
        }
        finally
        {
            // 清理资源
            if (transferId != null)
            {
                _registry.RemoveCancellation(transferId);
                _progress.Remove(transferId);
                userCts?.Dispose();
                timeoutCts?.Dispose();
                stream?.Dispose();
            }
        }
    }

    private Task OnSenderCancelled(FileTransferInfo transferInfo, bool isTimeout = false)
    {
        transferInfo.Status = TransferStatus.Cancelled;
        OnTransferCompleted?.Invoke(transferInfo, isTimeout ? "传输超时" : "传输被发送方取消");
        return Task.CompletedTask;
    }

    /// <summary>
    /// 发送文件数据（基于 Channel&lt;T&gt; 的生产者-消费者模型 + 并发响应监听）
    /// <para>生产者：从文件读取数据块写入有界 Channel（满时等待 → 天然背压）。</para>
    /// <para>消费者（主流程）：从 Channel 读出并写入网络，顺带按 <see cref="TransferRateLimiter"/> 限速。</para>
    /// <para>监听任务：与写入并发地读取接收方响应（TCP 全双工），替换原 50ms 轮询。</para>
    /// <para>关键设计：消费者完成后【等待】监听任务自然完成，而非取消它。
    /// 接收方在收完数据并校验后发送完成响应，监听任务读取该响应并缓存供上层使用；
    /// 这避免了"取消正在读取的 ReadAsync 导致已消费字节丢失、损坏流"的竞争问题，
    /// 且不依赖 DataAvailable（因此兼容 SslStream，为 TLS 加密传输铺路）。</para>
    /// </summary>
    /// <param name="stream"></param>
    /// <param name="filePath"></param>
    /// <param name="transferInfo"></param>
    /// <param name="cancellationToken"></param>
    /// <param name="timeoutCts">超时取消令牌源，用于在进度更新时重置</param>
    /// <returns>(DataSent, PreReadResponse)：DataSent=true 表示数据已发完或自行取消，false 表示接收方取消；
    /// PreReadResponse 为监听任务读到的完成响应（避免上层重复读取被阻塞），null 表示需上层自行读取或已取消。</returns>
    private async Task<(bool DataSent, TransferResponse? PreReadResponse)> SendFileDataAsync(Stream stream, string filePath, FileTransferInfo transferInfo, CancellationTokenSource? timeoutCts = null, long startOffset = 0, CancellationToken cancellationToken = default)
    {
        transferInfo.Status = TransferStatus.Transferring;
        // 触发传输进度事件，通知UI状态变化
        OnTransferProgressUpdated?.Invoke(transferInfo);

        // 发送文件数据请求头
        var request = new TransferRequest
        {
            Type = TransferRequestType.SendFileData,
            TransferId = transferInfo.TransferId,
            FileName = transferInfo.FileName,
            FileSize = transferInfo.FileSize,
            SenderId = transferInfo.SenderId,
            ReceiverId = transferInfo.ReceiverId,
            StartOffset = startOffset
        };
        await TransferFrameCodec.SendRequestAsync(stream, request, cancellationToken).ConfigureAwait(false);

        // 有界 Channel 提供背压：生产者读文件，消费者写网络，容量4使读写可重叠且不爆内存
        var channel = Channel.CreateBounded<(byte[] Buffer, int Length)>(
            new BoundedChannelOptions(SendChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true
            });

        // 链接令牌：监听任务检测到接收方取消时停止生产/消费；上层取消/超时也会经此传播
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // 监听任务：并发读取接收方响应（TCP/SslStream 全双工，与 WriteAsync 不冲突）
        // 原实现每轮用 50ms 超时轮询，此处改为常驻阻塞读，响应更快且无忙等。
        // 读到取消响应 → 标记并停止；读到完成响应 → 缓存供上层使用，避免上层重复读取被阻塞。
        var receiverCancelled = false;
        TransferResponse? preReadResponse = null;
        var monitorTask = Task.Run(async () =>
        {
            try
            {
                var response = await TransferFrameCodec.ReceiveResponseAsync(stream, _logger, linkedCts.Token).ConfigureAwait(false);
                if (response != null && response.Accepted == false)
                {
                    // 接收方取消：触发用户取消令牌，停止生产/消费
                    receiverCancelled = true;
                    _registry.Cancel(transferInfo.TransferId);
                    linkedCts.Cancel();
                }
                else if (response != null)
                {
                    // 非取消响应（即完成响应）：缓存供上层使用
                    preReadResponse = response;
                }
            }
            catch (OperationCanceledException)
            {
                // 上层取消/超时传播，未读到响应（或处于错误路径，上层不再读取流）
            }
            catch (Exception ex)
            {
                // 监听异常（如连接重置）不在此处中断，由消费者的 WriteAsync 抛出后统一处理
                _logger.LogDebug(ex, "发送监听任务读取响应失败");
            }
        }, cancellationToken);

        byte[]? hash = null;
        // 生产者：从文件读取数据块写入 Channel，缓冲区从 ArrayPool 租用
        var producerTask = Task.Run(async () =>
        {
            try
            {
                using var sha256 = SHA256.Create();
                using var fileStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, System.IO.FileShare.Read, BUFFER_SIZE, useAsync: true);
                // 断点续传：先对已发送的前缀做哈希（校验和覆盖整个文件），再从起点继续发送
                if (startOffset > 0)
                {
                    var prefixBuffer = new byte[BUFFER_SIZE];
                    var remainingPrefix = startOffset;
                    while (remainingPrefix > 0)
                    {
                        var toRead = (int)Math.Min(prefixBuffer.Length, remainingPrefix);
                        var read = await fileStream.ReadAsync(prefixBuffer.AsMemory(0, toRead), linkedCts.Token).ConfigureAwait(false);
                        if (read == 0)
                        {
                            break;
                        }

                        sha256.TransformBlock(prefixBuffer, 0, read, null, 0);
                        remainingPrefix -= read;
                    }
                }

                while (true)
                {
                    byte[]? buffer = null;
                    bool handedOver = false;
                    try
                    {
                        buffer = ArrayPool<byte>.Shared.Rent(BUFFER_SIZE);
                        int bytesRead = await fileStream.ReadAsync(buffer, linkedCts.Token);
                        if (bytesRead == 0) break;   // 注意此处直接 break，需在 finally 中归还

                        sha256.TransformBlock(buffer, 0, bytesRead, null, 0);
                        await channel.Writer.WriteAsync((buffer, bytesRead), linkedCts.Token);
                        handedOver = true;   // 移交成功，不再归还
                    }
                    catch (OperationCanceledException)
                    {
                        // 取消时 break，但 buffer 由 finally 统一归还
                        break;
                    }
                    finally
                    {
                        if (!handedOver && buffer != null)
                            ArrayPool<byte>.Shared.Return(buffer);
                    }
                }
                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                hash = sha256.Hash;
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
                return;
            }
            channel.Writer.TryComplete();
        }, cancellationToken);

        // 消费者（主流程）：从 Channel 读出并写入网络
        var totalBytesRead = startOffset;
        var rateWatch = Stopwatch.StartNew();
        try
        {
            await foreach (var (buffer, length) in channel.Reader.ReadAllAsync(linkedCts.Token).ConfigureAwait(false))
            {
                try
                {
                    await stream.WriteAsync(buffer.AsMemory(0, length), linkedCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    // 无论写入成功或取消，都归还缓冲区
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                totalBytesRead += length;
                Interlocked.Add(ref _totalBytesSent, length);

                // 更新进度，传递timeoutCts以便在进度更新时重置超时
                _progress.Report(transferInfo, totalBytesRead, OnTransferProgressUpdated, RequestTimeout, timeoutCts);

                // 限速：按累计字节数与目标速率对齐，未启用时限速器直接返回
                await _rateLimiter.ThrottleAsync(totalBytesRead, rateWatch, linkedCts.Token).ConfigureAwait(false);
            }

            if (totalBytesRead >= transferInfo.FileSize && hash != null)
            {
                var checksumRequest = new TransferRequest
                {
                    Type = TransferRequestType.FileChecksum,
                    TransferId = transferInfo.TransferId,
                    FileName = transferInfo.FileName,
                    FileSize = transferInfo.FileSize,
                    SenderId = transferInfo.SenderId,
                    ReceiverId = transferInfo.ReceiverId,
                    Checksum = Convert.ToHexString(hash)
                };
                await TransferFrameCodec.SendRequestAsync(stream, checksumRequest, cancellationToken).ConfigureAwait(false);
                _logger.LogDebug("发送文件校验请求: {Checksum}", checksumRequest.Checksum);
            }
        }
        catch (OperationCanceledException)
        {
            // 取消（本地取消或接收方取消），由返回值与上层判断来源
        }
        catch (Exception ex) when (ex is not ChannelClosedException) // 捕获所有其他异常
        {
            // 关键修复：网络异常导致消费者失败，立即取消所有关联任务
            _logger.LogError(ex, "消费者写入网络失败，正在取消整个传输");
            linkedCts.Cancel(); // 触发生产者 WriteAsync 取消，触发监听任务取消
            throw; // 继续向上抛出异常
        }
        catch (ChannelClosedException ex) when (ex.InnerException != null)
        {
            _logger.LogError(ex, "Channel 已关闭，可能是生产者异常导致");
            // 生产者异常，同样取消监听任务（防止泄漏）
            linkedCts.Cancel();
            // 生产者异常导致 Channel 关闭，向上抛出原始异常
            throw ex.InnerException;
        }

        // 等待生产者完成
        try
        {
            await producerTask.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "读取文件 {Path} 失败", filePath);
        }

        // 等待监听任务【自然完成】：接收方在收完数据并校验后发送完成响应，监听任务会读到它。
        // 不主动取消监听，避免取消正在进行的 ReadAsync 导致已消费字节丢失、损坏流。
        // 正常完成路径：监听读到完成响应 → preReadResponse 由上层使用（等价于上层原本的 ReceiveResponseAsync）。
        // 错误/超时路径：linkedCts 经上层取消传播，监听抛 OCE 退出（此时上层处于取消分支，不再读取流）。
        try
        {
            await monitorTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 监听任务因取消而退出，正常
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "监听任务异常退出");
        }

        return (!receiverCancelled, preReadResponse);
    }
}
