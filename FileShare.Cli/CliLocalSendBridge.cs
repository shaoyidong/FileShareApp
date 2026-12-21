using System.Collections.Concurrent;
using FileShare.Core.Models;
using FileShare.LocalSend;

namespace FileShare.Cli;

/// <summary>
/// 无界面宿主使用的 LocalSend UI 桥：把接收确认、传输状态、文本消息转成 CLI 事件，
/// 供 receive 命令与 smoke 回路共用。
/// </summary>
internal sealed class CliLocalSendBridge : ILocalSendUiBridge
{
    private readonly Action<CliEvent, string?> _emit;
    private readonly Func<bool> _acceptDecision;
    private readonly Action _onItemCompleted;
    private readonly bool _emitProgress;
    private readonly ConcurrentDictionary<string, ExternalTransferUpdate> _completedFiles = new(StringComparer.Ordinal);

    public CliLocalSendBridge(
        Action<CliEvent, string?> emit,
        Func<bool> acceptDecision,
        Action onItemCompleted,
        bool emitProgress)
    {
        _emit = emit;
        _acceptDecision = acceptDecision;
        _onItemCompleted = onItemCompleted;
        _emitProgress = emitProgress;
    }

    /// <summary>收到的文本消息队列（smoke 断言用）。</summary>
    public ConcurrentQueue<(string SenderName, string Message)> Messages { get; } = new();

    /// <summary>已收到文件但尚未触发 FileReceived 的传输元数据缓存。</summary>
    public int PendingCompletedFiles => _completedFiles.Count;

    public void ShowToast(string title, string message, Action? onClick = null)
    {
        // 通知在 CLI 中不单独输出（完成事件已包含文件路径），避免事件流噪音
    }

    public void ShowTextMessage(string senderName, string message)
    {
        Messages.Enqueue((senderName, message));
        var evt = new CliEvent
        {
            Event = "localsend_message",
            Source = "localsend",
            Direction = "receive",
            Status = "completed",
            SenderName = senderName,
            IsMessage = true,
            Message = message
        };
        _emit(evt, $"[LocalSend 消息] {senderName}: {message}");
        _onItemCompleted();
    }

    public string GetText(string key) => key;

    public Task<ExternalReceiveDecision> ConfirmReceiveAsync(ExternalReceiveRequest request)
    {
        var accept = _acceptDecision();
        var evt = new CliEvent
        {
            Event = "localsend_request",
            Source = "localsend",
            Direction = "receive",
            Status = "pending",
            SenderId = request.SenderId,
            SenderName = request.SenderName,
            FileName = request.FileName,
            FileSize = request.FileSize,
            SavePath = request.SaveDirectory,
            Decision = accept ? "accepted" : "rejected"
        };
        _emit(evt, $"[LocalSend 请求] 来自 {request.SenderName}: {request.FileName} ({request.FileSize} B) -> {(accept ? "接受" : "拒绝")}");
        return Task.FromResult(accept ? ExternalReceiveDecision.AcceptOnce : ExternalReceiveDecision.Declined);
    }

    public void CancelReceiveRequest(string requestId)
    {
        // 无界面宿主同步做了决定，没有挂起的确认
    }

    public void ReportTransfer(ExternalTransferUpdate update)
    {
        if (update.IsMessage)
        {
            // 文本消息终态由 ShowTextMessage 统一输出
            return;
        }

        var direction = update.Direction == TransferDirection.Send ? "send" : "receive";
        switch (update.Status)
        {
            case TransferStatus.Pending:
                return;

            case TransferStatus.Transferring:
                if (_emitProgress)
                {
                    var evt = new CliEvent
                    {
                        Event = "localsend_progress",
                        Source = "localsend",
                        TransferId = update.TransferId,
                        Direction = direction,
                        Status = "transferring",
                        FileName = update.FileName,
                        FileSize = update.FileSize,
                        TransferredSize = update.TransferredSize,
                        SenderId = update.SenderId,
                        SavePath = update.SavePath
                    };
                    _emit(evt, $"[LocalSend 进度] {update.FileName}: {update.TransferredSize}/{update.FileSize} B");
                }

                return;

            case TransferStatus.Completed:
                _completedFiles[update.SavePath ?? update.FileName] = update;
                return;

            default:
                var terminal = new CliEvent
                {
                    Event = "localsend_transfer",
                    Source = "localsend",
                    TransferId = update.TransferId,
                    Direction = direction,
                    Status = CliServices.ToStatusText(update.Status),
                    FileName = update.FileName,
                    FileSize = update.FileSize,
                    TransferredSize = update.TransferredSize,
                    SenderId = update.SenderId,
                    SavePath = update.SavePath,
                    Error = update.Status.ToString()
                };
                _emit(terminal, $"[LocalSend {CliServices.ToStatusText(update.Status)}] {update.FileName}");
                return;
        }
    }

    /// <summary>由宿主 FileReceived 事件调用：补全元数据并输出成功接收事件。</summary>
    public void HandleFileReceived(string path)
    {
        if (_completedFiles.TryRemove(path, out var update))
        {
            var evt = new CliEvent
            {
                Event = "localsend_file_received",
                Source = "localsend",
                TransferId = update.TransferId,
                Direction = "receive",
                Status = "completed",
                FileName = update.FileName,
                FileSize = update.FileSize,
                TransferredSize = update.TransferredSize,
                SenderId = update.SenderId,
                FilePath = path,
                SavePath = Path.GetDirectoryName(path)
            };
            _emit(evt, $"[LocalSend 文件] {update.FileName} -> {path}");
        }
        else
        {
            var evt = new CliEvent
            {
                Event = "localsend_file_received",
                Source = "localsend",
                Direction = "receive",
                Status = "completed",
                FileName = Path.GetFileName(path),
                FilePath = path,
                SavePath = Path.GetDirectoryName(path)
            };
            _emit(evt, $"[LocalSend 文件] {Path.GetFileName(path)} -> {path}");
        }

        _onItemCompleted();
    }
}
