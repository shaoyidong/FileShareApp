using FileShare.Core.Models;
using Microsoft.Extensions.Logging;
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FileShare.LocalSend;

public sealed partial class LocalSendInteropHost
{
    /// <inheritdoc />
    public async Task<LocalSendSendResult> SendFileAsync(
        LocalSendPeer peer,
        string filePath,
        string? relativePath = null,
        Action<ulong, ulong>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var sender = _sender;
        if (sender is null)
        {
            var reason = Text("LocalSend 互通未启用");
            _logger.LogWarning("LocalSend 文件发送失败：{Reason} → {Alias}", reason, peer.Alias);
            // 与文本消息一致：失败也要留下记录（源文件仍在本地，历史页能出预览）
            await _historyRecorder.RecordFileSendAsync(filePath, peer, TransferStatus.Failed, reason).ConfigureAwait(false);
            return new LocalSendSendResult(false, reason);
        }

        // 发送方向同样要在主界面传输列表里显示（进度 / 完成 / 失败）
        var transferId = "ls-send:" + Guid.NewGuid().ToString("N");
        var displayName = string.IsNullOrWhiteSpace(relativePath) ? Path.GetFileName(filePath) : relativePath!;
        long fileSize = 0;
        try
        {
            var info = new FileInfo(filePath);
            if (info.Exists)
            {
                fileSize = info.Length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 大小只用于展示
        }

        Report(ExternalTransferUpdate.For(transferId, displayName, fileSize,
            TransferDirection.Send, TransferStatus.Transferring, senderId: "local-device"));

        void combinedProgress(ulong sent, ulong total)
        {
            Report(ExternalTransferUpdate.For(transferId, displayName, (long)total,
                TransferDirection.Send, TransferStatus.Transferring, (long)sent, "local-device"));
            progress?.Invoke(sent, total);
        }

        LocalSendSendResult result;
        try
        {
            result = await sender.SendAsync(peer, filePath, relativePath, combinedProgress, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var status = SendFailureStatus(cancellationToken);
            Report(ExternalTransferUpdate.For(transferId, displayName, fileSize,
                TransferDirection.Send, status, senderId: "local-device"));
            await _historyRecorder.RecordFileSendAsync(filePath, peer, status, ex.Message).ConfigureAwait(false);
            _logger.LogWarning(ex, "LocalSend 文件发送异常: {Path} → {Alias}", filePath, peer.Alias);
            // 不要再往外抛：异常从 UI 命令冒泡出去只会变成 Unobserved，
            // 历史已记录、终态已上报，返回失败结果让上层显示原因即可
            return new LocalSendSendResult(false, ex.Message);
        }

        var finalStatus = result.Success ? TransferStatus.Completed : SendFailureStatus(cancellationToken);
        Report(ExternalTransferUpdate.For(transferId, displayName, fileSize,
            TransferDirection.Send, finalStatus,
            result.Success ? fileSize : 0, "local-device"));

        // 成功 / 失败 / 取消都记录；发送方向源文件仍在本地，失败记录也能出缩略图预览
        await _historyRecorder
            .RecordFileSendAsync(filePath, peer, finalStatus, result.Success ? null : result.Error)
            .ConfigureAwait(false);

        return result;
    }

    /// <summary>发送失败的终态分类：本方请求了取消 → 已取消，其余 → 失败。</summary>
    private static TransferStatus SendFailureStatus(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? TransferStatus.Cancelled : TransferStatus.Failed;

    /// <inheritdoc />
    public async Task<LocalSendSendResult> SendMessageAsync(
        LocalSendPeer peer,
        string text,
        CancellationToken cancellationToken = default)
    {
        var sender = _sender;
        if (sender is null)
        {
            _logger.LogWarning("LocalSend 文本消息发送失败：互通未启用 → {Alias}", peer.Alias);
            await _historyRecorder.RecordMessageSendAsync(text, peer, TransferStatus.Failed, Text("LocalSend 互通未启用"))
                .ConfigureAwait(false);
            return new LocalSendSendResult(false, Text("LocalSend 互通未启用"));
        }

        var transferId = "ls-send:" + Guid.NewGuid().ToString("N");
        var size = Encoding.UTF8.GetByteCount(text);
        var summary = LocalSendMessageCodec.MessageSummary(text);

        _logger.LogInformation("LocalSend 文本消息开始发送: {Summary} → {Alias} ({Size} 字节)",
            summary, peer.Alias, size);

        Report(ExternalTransferUpdate.ForMessage(transferId, summary, text, size,
            TransferDirection.Send, TransferStatus.Transferring, "local-device"));

        LocalSendSendResult result;
        try
        {
            result = await sender.SendMessageAsync(peer, text, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var status = SendFailureStatus(cancellationToken);
            _logger.LogWarning(ex, "LocalSend 文本消息发送异常: → {Alias} ({Status})", peer.Alias, status);
            Report(ExternalTransferUpdate.ForMessage(transferId, summary, text, size,
                TransferDirection.Send, status, "local-device"));
            await _historyRecorder.RecordMessageSendAsync(text, peer, status, ex.Message).ConfigureAwait(false);
            return new LocalSendSendResult(false, ex.Message);
        }

        var finalStatus = result.Success ? TransferStatus.Completed : SendFailureStatus(cancellationToken);
        _logger.LogInformation("LocalSend 文本消息发送结果: {Summary} → {Alias} = {Status}{Reason}",
            summary, peer.Alias, finalStatus,
            string.IsNullOrEmpty(result.Error) ? string.Empty : $" ({result.Error})");

        Report(ExternalTransferUpdate.ForMessage(transferId, summary, text, size,
            TransferDirection.Send, finalStatus, "local-device"));

        // 成功 / 失败 / 取消都记录：否则「数据已送达对端但客户端判定失败」时历史里毫无痕迹
        await _historyRecorder.RecordMessageSendAsync(text, peer, finalStatus, result.Success ? null : result.Error)
            .ConfigureAwait(false);

        return result;
    }
}
