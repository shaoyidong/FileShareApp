using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using Microsoft.Extensions.Logging;

namespace FileShare.LocalSend;

/// <summary>
/// LocalSend 互通层的传输历史落库（发送文件/文本消息、接收文本消息/文件）。
/// <para>
/// 与 FileShare 自有协议共用 receive_history 表；这里集中维护字段语义与失败原因净化，
/// 写库异常只记日志、绝不向传输流程抛出。
/// </para>
/// </summary>
public sealed class LocalSendHistoryRecorder
{
    private const string LocalDeviceId = "local-device";

    private readonly IDatabaseService? _databaseService;
    private readonly Func<string> _localDeviceName;
    private readonly ILogger _logger;
    private readonly Func<string, string> _text;

    public LocalSendHistoryRecorder(
        IDatabaseService? databaseService,
        Func<string> localDeviceName,
        ILogger logger,
        Func<string, string>? text = null)
    {
        _databaseService = databaseService;
        _localDeviceName = localDeviceName ?? throw new ArgumentNullException(nameof(localDeviceName));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _text = text ?? (key => key);
    }

    /// <summary>
    /// 记录一条 LocalSend 文件发送历史（成功 / 失败 / 取消都记）。
    /// 源文件仍在本地，保留绝对路径以便历史页显示预览、事后重发。
    /// </summary>
    public async Task RecordFileSendAsync(string filePath, LocalSendPeer peer, TransferStatus status, string? error)
    {
        if (_databaseService is null)
        {
            return;
        }

        try
        {
            var info = new FileInfo(filePath);
            var entity = new ReceiveHistoryEntity
            {
                SenderId = LocalDeviceId,
                SenderDeviceName = _localDeviceName(),
                PeerId = peer.DeviceId,
                PeerName = peer.Alias,
                FileName = info.Name,
                FileSize = info.Exists ? info.Length : 0,
                SavePath = info.DirectoryName ?? string.Empty,
                FilePath = filePath,
                Status = status,
                ErrorMessage = status == TransferStatus.Completed ? null : error,
                CreatedAt = DateTime.UtcNow,
                Direction = TransferDirection.Send
            };

            await _databaseService.AddSingleReceiveHistoryAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入 LocalSend 文件发送历史失败: {Path}", filePath);
        }
    }

    /// <summary>
    /// 记录一条 LocalSend 文本消息发送历史（所有终态都记，失败时带原因）。
    /// <para>
    /// 文本消息与文件发送请求是两类不同的记录：这里做最后一道净化，
    /// 保证文本消息记录永远不会带上「对方未接受文件」「对方拒绝了该文件」
    /// 这类文件语义的失败原因，且成功记录一定没有 ErrorMessage。
    /// </para>
    /// </summary>
    public async Task RecordMessageSendAsync(string text, LocalSendPeer peer, TransferStatus status, string? error)
    {
        if (_databaseService is null)
        {
            return;
        }

        // 成功 = 已送达，历史里不留任何失败原因
        if (status == TransferStatus.Completed)
        {
            error = null;
        }
        else if (!string.IsNullOrEmpty(error) &&
                 (error.Contains("对方未接受文件", StringComparison.Ordinal) ||
                  error.Contains("对方拒绝了该文件", StringComparison.Ordinal)))
        {
            _logger.LogWarning("文本消息记录收到文件语义失败原因，已替换为中性文案: {Reason}", error);
            error = _text("文本消息发送失败");
        }

        try
        {
            var entity = new ReceiveHistoryEntity
            {
                SenderId = LocalDeviceId,
                SenderDeviceName = _localDeviceName(),
                PeerId = peer.DeviceId,
                PeerName = peer.Alias,
                FileName = LocalSendMessageCodec.MessageSummary(text),
                FileSize = System.Text.Encoding.UTF8.GetByteCount(text),
                SavePath = string.Empty,
                FilePath = null,
                Status = status,
                ErrorMessage = error,
                CreatedAt = DateTime.UtcNow,
                Direction = TransferDirection.Send,
                Message = text
            };

            await _databaseService.AddSingleReceiveHistoryAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入 LocalSend 文本消息发送历史失败");
        }
    }

    /// <summary>记录一条 LocalSend 接收到的文本消息。</summary>
    public async Task RecordIncomingMessageAsync(
        string senderId, string senderName, string text, string summary, long size)
    {
        if (_databaseService is null)
        {
            return;
        }

        try
        {
            var entity = new ReceiveHistoryEntity
            {
                SenderId = senderId,
                SenderDeviceName = senderName,
                PeerId = senderId,
                PeerName = senderName,
                FileName = summary,
                FileSize = size,
                SavePath = string.Empty,
                FilePath = null,
                Status = TransferStatus.Completed,
                CreatedAt = DateTime.UtcNow,
                Direction = TransferDirection.Receive,
                Message = text
            };

            await _databaseService.AddSingleReceiveHistoryAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入 LocalSend 文本消息历史失败");
        }
    }

    /// <summary>记录一条 LocalSend 接收完成的文件。</summary>
    public async Task RecordReceivedFileAsync(
        string senderId, string senderName, string directory, string targetPath)
    {
        if (_databaseService is null)
        {
            return;
        }

        try
        {
            var entity = new ReceiveHistoryEntity
            {
                // 使用真实对端身份（LocalSend 设备别名），而不是固定字符串 "localsend"
                SenderId = senderId,
                SenderDeviceName = senderName,
                PeerId = senderId,
                PeerName = senderName,
                FileName = Path.GetFileName(targetPath),
                FileSize = File.Exists(targetPath) ? new FileInfo(targetPath).Length : 0,
                SavePath = directory,
                FilePath = targetPath,
                Status = TransferStatus.Completed,
                CreatedAt = DateTime.UtcNow,
                Direction = TransferDirection.Receive
            };

            await _databaseService.AddSingleReceiveHistoryAsync(entity).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "写入 LocalSend 接收文件历史失败: {Path}", targetPath);
        }
    }
}
