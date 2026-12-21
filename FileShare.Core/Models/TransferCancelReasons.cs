namespace FileShare.Core.Models;

/// <summary>
/// 传输取消 / 中止原因文案（协议层与界面共享，避免各处字符串各写一份）。
/// </summary>
public static class TransferCancelReasons
{
    /// <summary>发送端在接收方确认前主动取消或断开连接。</summary>
    public const string SenderCancelled = "发送方已取消";

    /// <summary>接收方拒绝或主动移除待确认请求。</summary>
    public const string ReceiverRejected = "拒绝";

    /// <summary>等待用户确认超时。</summary>
    public const string Timeout = "超时未选择";
}
