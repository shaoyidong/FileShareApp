using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Presentation.Helpers;
using Shyd.Prism.Localization;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 历史列表条目的展示模型（桌面端与移动端共用）：
/// <see cref="ReceiveHistoryEntity"/> 只承载数据库字段，界面显示用的派生属性集中在这里。
/// </summary>
public sealed class HistoryItemViewModel
{
    public int Id { get; init; }

    /// <summary>文件名（文本消息记录里是消息摘要）。</summary>
    public required string FileName { get; init; }

    public long FileSize { get; init; }

    /// <summary>本机绝对路径（接收 = 落盘位置；发送 = 源文件；失败接收可能为空；Android 公共目录接收为 content URI）。</summary>
    public string? FilePath { get; init; }

    /// <summary>兼容旧记录的目录字段。</summary>
    public required string SavePath { get; init; }

    public TransferStatus Status { get; init; }

    public TransferDirection Direction { get; init; }

    /// <summary>失败/取消原因。</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>文本消息全文（非空即消息记录）。</summary>
    public string? Message { get; init; }

    /// <summary>入库时间（UTC）。</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>对端显示名。</summary>
    public required string PeerDisplayName { get; init; }

    /// <summary>对端设备名（信息弹窗 / 发送者文案显示用）。</summary>
    public string? SenderDeviceName { get; init; }

    /// <summary>本地时间（数据库读回的 Kind 为 Unspecified，按 UTC 换算）。</summary>
    public DateTime CreatedAtLocal => DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc).ToLocalTime();

    public bool IsMessage => !string.IsNullOrEmpty(Message);

    /// <summary>普通文件记录（UI 用来显示「打开文件」类操作）。</summary>
    public bool IsFileRecord => !IsMessage;

    public bool IsSuccess => Status == TransferStatus.Completed;

    /// <summary>传输方向文案（发送 / 接收）。</summary>
    public string DirectionText => Direction == TransferDirection.Send
        ? Loc.Get("发送")
        : Loc.Get("接收");

    /// <summary>结果描述（随界面语言变化）：已完成 / 失败 / 已取消等。</summary>
    public string StatusText => Status switch
    {
        TransferStatus.Completed => Loc.Get("已完成"),
        TransferStatus.Failed => Loc.Get("失败"),
        TransferStatus.Cancelled => Loc.Get("已取消"),
        TransferStatus.Transferring => Loc.Get("传输中"),
        TransferStatus.Pending => Loc.Get("等待中"),
        _ => Loc.Get("未知状态")
    };

    /// <summary>状态与失败/取消原因的合并展示（“已取消 · 发送方已取消”），三端历史卡片统一使用。</summary>
    public string StatusDetailText => HasError
        ? $"{StatusText} · {ErrorMessage}"
        : StatusText;

    /// <summary>时间 · 大小 · 对端设备名（与桌面端卡片一致）。</summary>
    public string MetaText =>
        $"{CreatedAtLocal:yyyy/MM/dd HH:mm}  ·  {FileSizeFormatter.Format(FileSize)}  ·  {PeerDisplayName}";

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>消息摘要（避免长文本撑破卡片）。</summary>
    public string MessagePreview
    {
        get
        {
            if (string.IsNullOrEmpty(Message))
            {
                return string.Empty;
            }

            var singleLine = Message.Replace('\r', ' ').Replace('\n', ' ');
            return singleLine.Length > 100 ? singleLine[..100] + "…" : singleLine;
        }
    }

    /// <summary>卡片主标题：文本消息显示正文预览，文件记录显示文件名。</summary>
    public string DisplayTitle => IsMessage ? MessagePreview : FileName;

    /// <summary>对端文案：发送记录为「发送给 X」，接收记录为「来自 X」（随界面语言变化）。</summary>
    public string SenderText => Direction == TransferDirection.Send
        ? Loc.F("发送给 {0}", SenderDeviceName ?? string.Empty)
        : Loc.F("来自 {0}", SenderDeviceName ?? string.Empty);

    /// <summary>是否有可打开的本地文件。</summary>
    public bool HasFile => !IsMessage && ResolveLocalFile() is not null;

    /// <summary>
    /// 解析记录对应的本机文件路径：优先绝对路径 <see cref="FilePath"/>，
    /// 旧记录退回 <see cref="SavePath"/> + <see cref="FileName"/>；文件不存在时返回 null。
    /// </summary>
    public string? ResolveLocalFile()
    {
        if (!string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath))
        {
            return FilePath;
        }

        if (string.IsNullOrWhiteSpace(SavePath))
        {
            return null;
        }

        var legacy = Path.Combine(SavePath, FileName);
        return File.Exists(legacy) ? legacy : null;
    }

    /// <summary>从数据库实体构建展示模型。</summary>
    public static HistoryItemViewModel FromEntity(ReceiveHistoryEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new HistoryItemViewModel
        {
            Id = entity.Id,
            FileName = entity.FileName,
            FileSize = entity.FileSize,
            FilePath = entity.FilePath,
            SavePath = entity.SavePath,
            Status = entity.Status,
            Direction = entity.Direction,
            ErrorMessage = entity.ErrorMessage,
            Message = entity.Message,
            CreatedAt = entity.CreatedAt,
            PeerDisplayName = entity.PeerName ?? entity.PeerId,
            SenderDeviceName = entity.PeerName
        };
    }
}
