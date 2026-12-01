namespace FileShare.Core.Models;

/// <summary>
/// 文件传输信息
/// </summary>
public class FileTransferInfo
{
    /// <summary>
    /// 传输ID
    /// </summary>
    public required string TransferId { get; set; }

    /// <summary>
    /// 文件名
    /// </summary>
    public required string FileName { get; set; }

    /// <summary>
    /// 文件大小（字节）
    /// </summary>
    public required long FileSize { get; set; }

    /// <summary>
    /// 已传输大小（字节）
    /// </summary>
    public long TransferredSize { get; set; }

    /// <summary>
    /// 传输状态
    /// </summary>
    public TransferStatus Status { get; set; }

    /// <summary>
    /// 发送方ID
    /// </summary>
    public required string SenderId { get; set; }

    /// <summary>
    /// 接收方ID
    /// </summary>
    public required string ReceiverId { get; set; }

    /// <summary>
    /// 发送者设备名（对端在请求中声明的名称，旧客户端可能为空）。
    /// 用于在设备发现不可靠时仍能显示「来自 xxx」。
    /// </summary>
    public string? SenderDeviceName { get; set; }

    /// <summary>
    /// 传输进度百分比
    /// </summary>
    public double ProgressPercentage => FileSize > 0 ? (double)TransferredSize / FileSize * 100 : 0;

    /// <summary>
    /// 文件保存路径
    /// </summary>
    public string? SavePath { get; set; }

    /// <summary>
    /// 实际落盘的文件名。为空表示与 <see cref="FileName"/> 相同；
    /// 收到同名文件时接收端会按策略自动重命名，这里记录最终名字，历史记录以它为准。
    /// </summary>
    public string? SavedFileName { get; set; }

    /// <summary>
    /// 文件夹传输时的相对路径（如 <c>照片/2024/a.jpg</c>）。单文件传输时为 <c>null</c>。
    /// </summary>
    public string? RelativePath { get; set; }

    /// <summary>
    /// 本机上的绝对文件路径：发送时是源文件，接收完成时是落盘文件。
    /// 历史记录用它来「打开文件 / 在资源管理器中显示」，比 SavePath + FileName 拼接可靠
    /// （发送与接收的目录语义不同）。
    /// </summary>
    public string? FilePath { get; set; }

    public TransferDirection Direction { get; set; }

    /// <summary>
    /// 传输开始时间（UTC），首次进度采样时设置
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// 瞬时传输速率（字节/秒），基于最近一次采样计算
    /// </summary>
    public long TransferRateBytesPerSec { get; set; }

    /// <summary>
    /// 平均传输速率（字节/秒），基于StartTime到当前的总传输量计算
    /// </summary>
    public long AverageRateBytesPerSec
    {
        get
        {
            if (StartTime == null || TransferredSize <= 0) return 0;
            var elapsed = (DateTime.UtcNow - StartTime.Value).TotalSeconds;
            return elapsed > 0 ? (long)(TransferredSize / elapsed) : 0;
        }
    }

    public byte[]? ReceivedHash { get; set; }

    /// <summary>
    /// 是否为原生文本消息（不落盘、免确认）。为 true 时 <see cref="FileName"/> 只是摘要，
    /// 真正内容在 <see cref="MessageText"/>。
    /// </summary>
    public bool IsMessage { get; set; }

    /// <summary>文本消息全文（非消息为 null）。</summary>
    public string? MessageText { get; set; }
}

