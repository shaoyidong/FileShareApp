using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FileShare.LocalSend;

/// <summary>外部协议发来的接收请求（尚未写盘）。</summary>
public sealed record ExternalReceiveRequest(
    string SenderId,
    string SenderName,
    string FileName,
    long FileSize,
    string? SaveDirectory)
{
    /// <summary>请求标识（LocalSend 为 prepare-upload 的会话 ID），用于撤销挂起确认。</summary>
    public string RequestId { get; init; } = string.Empty;

    /// <summary>该请求在传输列表里的待确认任务 ID 列表（按文件）。</summary>
    public IReadOnlyList<string> TransferIds { get; init; } = Array.Empty<string>();
}

/// <summary>用户对接收请求的决定。</summary>
public sealed record ExternalReceiveDecision(bool Accept, bool AlwaysAccept)
{
    public static ExternalReceiveDecision AcceptOnce { get; } = new(true, false);
    public static ExternalReceiveDecision Declined { get; } = new(false, false);
}
