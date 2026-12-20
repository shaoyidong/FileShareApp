using FileShare.Core.Models;
using FileShare.LocalSend;

namespace FileShare.Cli;

/// <summary>接收端事件格式化（JSON 事件对象 + 人读文本），线程安全由 EventStream 保证。</summary>
internal sealed class ReceiveEventSink
{
    private readonly EventStream _events;

    public ReceiveEventSink(EventStream events)
    {
        _events = events;
    }

    public void Emit(CliEvent evt, string? humanLine)
    {
        _events.Emit(evt, humanLine);
    }

    public void Ready(CliEvent ready)
    {
        var line =
            $"[READY] FileShare {ready.DeviceName} {ready.IpAddress}:{ready.Port} TLS={(ready.Tls == true ? "on" : "off")} " +
            $"LocalSend={ready.LocalSendEndpoint ?? "off"} SaveDir={ready.SaveDirectory ?? "<按文件类型>"} DataDir={ready.DataDir}";
        _events.Emit(ready, line);
    }

    public void Request(FileTransferInfo info, bool accepted)
    {
        var evt = new CliEvent
        {
            Event = "request",
            Source = "fileshare",
            TransferId = info.TransferId,
            Direction = "receive",
            FileName = info.FileName,
            FileSize = info.FileSize,
            TransferredSize = info.TransferredSize,
            Status = "pending",
            SenderId = info.SenderId,
            SenderName = info.SenderDeviceName,
            IsMessage = false,
            Decision = accepted ? "accepted" : "rejected"
        };
        var line =
            $"[请求] 来自 {info.SenderDeviceName ?? info.SenderId}: {info.FileName} ({info.FileSize} B) -> {(accepted ? "接受" : "拒绝")}";
        _events.Emit(evt, line);
    }

    public void Progress(FileTransferInfo info)
    {
        var evt = new CliEvent
        {
            Event = "transfer_progress",
            Source = "fileshare",
            TransferId = info.TransferId,
            Direction = "receive",
            FileName = info.FileName,
            FileSize = info.FileSize,
            TransferredSize = info.TransferredSize,
            Status = CliServices.ToStatusText(info.Status),
            SenderId = info.SenderId,
            SenderName = info.SenderDeviceName,
            FilePath = info.FilePath,
            SavePath = info.SavePath
        };
        var line = $"[进度] {info.FileName}: {info.TransferredSize}/{info.FileSize} B ({info.ProgressPercentage:0.0}%)";
        _events.Emit(evt, line);
    }

    public void Completed(FileTransferInfo info, string? message)
    {
        var status = CliServices.ToStatusText(info.Status);
        var sha256 = info.ReceivedHash is { Length: > 0 }
            ? Convert.ToHexString(info.ReceivedHash).ToLowerInvariant()
            : null;
        var senderName = info.SenderDeviceName ?? info.SenderId;

        if (info.IsMessage && info.Status == TransferStatus.Completed)
        {
            var messageEvt = new CliEvent
            {
                Event = "message_received",
                Source = "fileshare",
                TransferId = info.TransferId,
                Direction = "receive",
                FileName = info.FileName,
                FileSize = info.FileSize,
                TransferredSize = info.TransferredSize,
                Status = status,
                SenderId = info.SenderId,
                SenderName = info.SenderDeviceName,
                IsMessage = true,
                Message = info.MessageText
            };
            _events.Emit(messageEvt, $"[消息] 来自 {senderName}: {info.MessageText}");
            return;
        }

        var evt = new CliEvent
        {
            Event = "transfer_completed",
            Source = "fileshare",
            TransferId = info.TransferId,
            Direction = "receive",
            FileName = info.FileName,
            FileSize = info.FileSize,
            TransferredSize = info.TransferredSize,
            Status = status,
            Error = info.Status == TransferStatus.Completed ? null : message,
            SenderId = info.SenderId,
            SenderName = info.SenderDeviceName,
            IsMessage = info.IsMessage,
            Message = info.MessageText,
            FilePath = info.FilePath,
            SavePath = info.SavePath,
            SavedFileName = info.SavedFileName,
            Sha256 = sha256
        };

        var line = info.Status == TransferStatus.Completed
            ? $"[完成] {info.FileName} -> {info.FilePath ?? Path.Combine(info.SavePath ?? string.Empty, info.SavedFileName ?? info.FileName)}" +
              $" ({info.TransferredSize} B){(sha256 is null ? string.Empty : " sha256=" + sha256)}"
            : $"[{status}] {info.FileName}: {message ?? info.Status.ToString()}";
        _events.Emit(evt, line);
    }

    public void TrustFirstUse(string deviceId, string fingerprint)
    {
        var evt = new CliEvent
        {
            Event = "fingerprint_first_use",
            Source = "fileshare",
            DeviceId = deviceId,
            Fingerprint = fingerprint
        };
        _events.Emit(evt, $"[TLS] 首次信任设备 {deviceId} 指纹 {fingerprint}");
    }

    public void TrustMismatch(string deviceId, string knownFingerprint, string newFingerprint)
    {
        var evt = new CliEvent
        {
            Event = "fingerprint_mismatch",
            Source = "fileshare",
            DeviceId = deviceId,
            KnownFingerprint = knownFingerprint,
            NewFingerprint = newFingerprint,
            Error = "证书指纹与已信任记录不一致（疑似中间人攻击）"
        };
        _events.Emit(evt, $"[TLS 告警] 设备 {deviceId} 指纹不一致：已知 {knownFingerprint}，本次 {newFingerprint}");
    }

    public void PeerDiscovered(LocalSendPeer peer)
    {
        var evt = new CliEvent
        {
            Event = "localsend_peer",
            Source = "localsend",
            DeviceId = peer.DeviceId,
            Alias = peer.Alias,
            IpAddress = peer.IpAddress,
            Port = peer.Port,
            Protocol = peer.UsesHttps ? "https" : "http",
            DeviceType = peer.DeviceType.ToString().ToLowerInvariant(),
            Fingerprint = peer.Fingerprint,
            UsesHttps = peer.UsesHttps
        };
        _events.Emit(evt, $"[LocalSend 设备] {peer.Alias} {peer.IpAddress}:{peer.Port} ({peer.Protocol})");
    }

    public void PeerLost(string deviceId)
    {
        var evt = new CliEvent
        {
            Event = "localsend_peer_lost",
            Source = "localsend",
            DeviceId = deviceId
        };
        _events.Emit(evt, $"[LocalSend 设备下线] {deviceId}");
    }

    public void Error(string message)
    {
        var evt = new CliEvent { Event = "error", Error = message };
        _events.Emit(evt, $"[错误] {message}");
    }

    public void Stopped(string reason, int completed)
    {
        var evt = new CliEvent
        {
            Event = "stopped",
            Reason = reason,
            Completed = completed
        };
        _events.Emit(evt, $"[停止] 原因={reason} 已接收={completed}");
    }
}
