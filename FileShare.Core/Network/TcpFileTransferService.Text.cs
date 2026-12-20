using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FileShare.Core.Models;
using Microsoft.Extensions.Logging;

namespace FileShare.Core.Network;

/// <summary>
/// 文本消息链路：免确认轻量消息的收发与摘要生成。
/// </summary>
public partial class TcpFileTransferService
{
    /// <summary>
    /// 生成文本消息在传输列表 / 历史记录里显示的摘要（单行、无路径字符）。
    /// </summary>
    internal static string BuildMessageSummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "文本消息";
        }

        var singleLine = text
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ')
            .Replace('/', ' ')
            .Replace('\\', ' ')
            .Replace(':', ' ')
            .Replace('\0', ' ')
            .Trim();

        if (singleLine.Length > 24)
        {
            singleLine = singleLine[..24] + "…";
        }

        return string.IsNullOrWhiteSpace(singleLine) ? "文本消息" : singleLine;
    }

    /// <summary>
    /// 接收一条原生文本消息：免确认、不落盘，直接进传输列表 / 历史并回复成功。
    /// 内容随请求 JSON 一起到达，不需要后续的数据帧与校验和帧。
    /// </summary>
    private async Task HandleSendTextMessageRequest(
        Stream stream,
        TransferRequest request,
        CancellationToken cancellationToken)
    {
        var text = request.Message ?? string.Empty;
        var size = request.FileSize > 0 ? request.FileSize : Encoding.UTF8.GetByteCount(text);

        var info = new FileTransferInfo
        {
            TransferId = request.TransferId,
            FileName = BuildMessageSummary(text),
            FileSize = size,
            TransferredSize = size,
            Status = TransferStatus.Completed,
            SenderId = request.SenderId,
            SenderDeviceName = request.SenderDeviceName,
            ReceiverId = request.ReceiverId,
            Direction = TransferDirection.Receive,
            IsMessage = true,
            MessageText = text
        };

        _logger.LogInformation("收到文本消息: {Length} 字节，来自 {Sender}", size, request.SenderId);

        // 先回 ACK：文本消息免确认，接收端已经「完成」了。
        // 若先通知 UI，任何一个订阅者抛异常都会让发送端读不到响应、把成功误判成失败。
        await TransferFrameCodec.SendResponseAsync(stream, new TransferResponse
        {
            TransferId = request.TransferId,
            Accepted = true,
            Message = "文本消息已接收"
        }, cancellationToken).ConfigureAwait(false);

        try
        {
            // 再更新界面条目 + 写历史（Manager 订阅 OnTransferCompleted）
            OnTransferRequestSendAndReceive?.Invoke(info);
            OnTransferCompleted?.Invoke(info, null);
        }
        catch (Exception ex)
        {
            // UI 层异常不能影响协议握手与历史记录之外的流程
            _logger.LogWarning(ex, "通知 UI 文本消息失败");
        }
    }

    /// <summary>
    /// 发送一条原生文本消息：单个请求携带全文，对端免确认直接完成（不产生文件）。
    /// 与旧版客户端不兼容（旧端不认识该请求类型），两端需同时升级。
    /// </summary>
    public async Task<bool> SendTextMessageAsync(string text, DeviceInfo targetDevice, string senderId, string? senderDeviceName = null)
    {
        if (text is null)
        {
            return false;
        }

        var transferId = Guid.NewGuid().ToString();
        var size = Encoding.UTF8.GetByteCount(text);
        var info = new FileTransferInfo
        {
            TransferId = transferId,
            FileName = BuildMessageSummary(text),
            FileSize = size,
            TransferredSize = 0,
            Status = TransferStatus.Pending,
            SenderId = senderId,
            SenderDeviceName = senderDeviceName,
            ReceiverId = targetDevice.DeviceId,
            Direction = TransferDirection.Send,
            IsMessage = true,
            MessageText = text
        };

        OnTransferRequestSendAndReceive?.Invoke(info);

        Stream? stream = null;
        try
        {
            using var userCts = new CancellationTokenSource();
            using var timeoutCts = new CancellationTokenSource(RequestTimeout);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token, userCts.Token, timeoutCts.Token);
            _registry.SetCancellation(transferId, userCts);

            using var client = new TcpClient();
            await client.ConnectAsync(targetDevice.IpAddress, targetDevice.Port, cts.Token).ConfigureAwait(false);

            stream = client.GetStream();
            if (_tls.IsEnabled && targetDevice.SupportsTls)
            {
                stream = await _tls.UpgradeOutboundAsync(stream, targetDevice.DeviceId, cts.Token)
                    .ConfigureAwait(false);
            }

            var request = new TransferRequest
            {
                Type = TransferRequestType.SendTextMessage,
                TransferId = transferId,
                FileName = info.FileName,
                FileSize = size,
                SenderId = senderId,
                ReceiverId = targetDevice.DeviceId,
                SenderDeviceName = senderDeviceName,
                Message = text
            };

            await TransferFrameCodec.SendRequestAsync(stream, request, cts.Token).ConfigureAwait(false);

            // 文本消息是「免确认」的轻量消息：请求完整写出即视为送达。
            // ACK 只用于识别明确的拒绝；对端不回 ACK（旧版本不认识该请求类型、
            // 或接收端回完就断开）不能再把发送结果误判成失败，否则历史里会固定出现「失败」。
            TransferResponse? response = null;
            try
            {
                using var ackCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                ackCts.CancelAfter(TimeSpan.FromSeconds(3));
                response = await TransferFrameCodec.ReceiveResponseAsync(stream, _logger, ackCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cts.IsCancellationRequested)
            {
                _logger.LogDebug("文本消息未收到 ACK（对端可能运行旧版本），按已发出处理");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "读取文本消息 ACK 失败，按已发出处理");
            }

            if (response is { Accepted: false })
            {
                info.Status = TransferStatus.Cancelled;
                OnTransferCompleted?.Invoke(info, response.Message ?? "接收方未接受文本消息");
                return false;
            }

            if (response is null)
            {
                _logger.LogInformation("文本消息已发出（对端未回 ACK）: {TransferId}", transferId);
            }

            info.TransferredSize = size;
            info.Status = TransferStatus.Completed;
            OnTransferCompleted?.Invoke(info, null);
            return true;
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("发送文本消息已取消或超时");
            info.Status = TransferStatus.Cancelled;
            OnTransferCompleted?.Invoke(info, "发送文本消息已取消或超时");
            return false;
        }
        catch (AuthenticationException ex)
        {
            // TOFU 指纹不匹配时 SslStream 会拒绝远端证书；UI 已收到「证书指纹不一致」告警，
            // 这里只补一条简短日志，不再把整段握手调用栈写进日志。
            _logger.LogWarning("与目标 {Device} 的 TLS 证书校验失败: {Reason}", targetDevice.DeviceId, ex.Message);
            info.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(info, "TLS 证书校验失败");
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "发送文本消息失败");
            info.Status = TransferStatus.Failed;
            OnTransferCompleted?.Invoke(info, $"异常: {ex.Message}");
            return false;
        }
        finally
        {
            _registry.RemoveCancellation(transferId);
            if (stream is not null)
            {
                try { await stream.DisposeAsync().ConfigureAwait(false); } catch (Exception ex) { _logger.LogDebug(ex, "释放发送流失败（连接可能已被对端关闭）"); }
            }
        }
    }
}
