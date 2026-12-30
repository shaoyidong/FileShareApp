using CommunityToolkit.Mvvm.ComponentModel;
using FileShare.Core.Models;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.Helpers;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 传输列表条目的展示模型（桌面端与移动端共用）。
/// <para>
/// 由 <see cref="Core.Models.FileTransferInfo"/> 构建；文本消息（<see cref="IsMessage"/>）与普通文件
/// 走同一模型，界面按 <see cref="IsFileTransfer"/> 切换显示分支。
/// </para>
/// </summary>
public class FileTransferViewModel : ViewModelBase
{
    private string? _transferId;

    /// <summary>传输ID。</summary>
    public string? TransferId
    {
        get => _transferId;
        set => SetProperty(ref _transferId, value);
    }

    private string? _fileName;

    /// <summary>文件名（文本消息时是摘要）。</summary>
    public string? FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    private bool _isMessage;

    /// <summary>是否为原生文本消息（气泡显示全文 + 复制，隐藏进度/大小/重试）。</summary>
    public bool IsMessage
    {
        get => _isMessage;
        set
        {
            if (SetProperty(ref _isMessage, value))
            {
                OnPropertyChanged(nameof(IsFileTransfer));
                OnPropertyChanged(nameof(CanRetry));
                OnPropertyChanged(nameof(ShowAcceptReject));
            }
        }
    }

    private string? _messageText;

    /// <summary>文本消息全文。</summary>
    public string? MessageText
    {
        get => _messageText;
        set
        {
            if (SetProperty(ref _messageText, value))
            {
                OnPropertyChanged(nameof(MessagePreview));
            }
        }
    }

    /// <summary>
    /// 传输列表里的文本消息预览：压平换行、限制长度，超长以省略号结尾。
    /// 全文仍保留在 <see cref="MessageText"/> 中供复制 / 详情查看。
    /// </summary>
    public string MessagePreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(MessageText))
            {
                return string.Empty;
            }

            var singleLine = MessageText
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Replace('\t', ' ')
                .Trim();

            return singleLine.Length > 60 ? singleLine[..60] + "…" : singleLine;
        }
    }

    /// <summary>是否走普通文件分支（消息分支隐藏进度 / 大小 / 重试）。</summary>
    public bool IsFileTransfer => !IsMessage;

    private long _fileSize;

    /// <summary>文件总大小（字节）。</summary>
    public long FileSize
    {
        get => _fileSize;
        set
        {
            if (SetProperty(ref _fileSize, value))
            {
                OnPropertyChanged(nameof(FormattedFileSize));
            }
        }
    }

    private long _transferredSize;

    /// <summary>已传输大小（字节）。</summary>
    public long TransferredSize
    {
        get => _transferredSize;
        set
        {
            if (SetProperty(ref _transferredSize, value))
            {
                OnPropertyChanged(nameof(FormattedTransferredSize));
            }
        }
    }

    /// <summary>格式化的文件大小显示（如 1.2MB）。</summary>
    public string FormattedFileSize => FileSizeFormatter.Format(_fileSize);

    /// <summary>格式化的已传输大小显示。</summary>
    public string FormattedTransferredSize => FileSizeFormatter.Format(_transferredSize);

    private long _speedBytesPerSecond;

    /// <summary>瞬时速率（字节/秒）。</summary>
    public long SpeedBytesPerSecond
    {
        get => _speedBytesPerSecond;
        set
        {
            if (SetProperty(ref _speedBytesPerSecond, value))
            {
                OnPropertyChanged(nameof(SpeedText));
                OnPropertyChanged(nameof(ShowSpeed));
            }
        }
    }

    /// <summary>速率文本，如 "12.3MB/s"。</summary>
    public string SpeedText => $"{FileSizeFormatter.Format(_speedBytesPerSecond)}/s";

    /// <summary>是否显示速率（仅在传输中且有采样时显示）。</summary>
    public bool ShowSpeed => _speedBytesPerSecond > 0 && Status == TransferStatus.Transferring;

    private TransferStatus _status;

    /// <summary>传输状态。</summary>
    public TransferStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ShowAcceptReject));
                OnPropertyChanged(nameof(ShowSpeed));
            }
        }
    }

    /// <summary>发送方ID。</summary>
    public string? SenderId { get; set; }

    /// <summary>本机源文件路径（仅发送方向有值，用于「重试」）。</summary>
    public string? SourcePath { get; set; }

    /// <summary>目标设备 ID（仅发送方向有值）。</summary>
    public string? TargetDeviceId { get; set; }

    /// <summary>是否允许「重试」（发送失败且知道源文件时）。</summary>
    public bool CanRetry => !IsMessage
                            && Direction == TransferDirection.Send
                            && Status == TransferStatus.Failed
                            && !string.IsNullOrEmpty(SourcePath)
                            && !string.IsNullOrEmpty(TargetDeviceId);

    /// <summary>接收方ID。</summary>
    public string? ReceiverId { get; set; }

    private double _progressPercentage;

    /// <summary>传输进度百分比（0~100）。</summary>
    public double ProgressPercentage
    {
        get => _progressPercentage;
        set
        {
            if (SetProperty(ref _progressPercentage, value))
            {
                OnPropertyChanged(nameof(ProgressFraction));
            }
        }
    }

    /// <summary>传输进度（0~1，供进度条绑定）。</summary>
    public double ProgressFraction => _progressPercentage / 100.0;

    private string? _savePath;

    /// <summary>文件保存路径。</summary>
    public string? SavePath
    {
        get => _savePath;
        set => SetProperty(ref _savePath, value);
    }

    /// <summary>状态文本显示。</summary>
    public string StatusText => Status switch
    {
        TransferStatus.Pending => Loc.Get("等待中"),
        TransferStatus.Transferring => Loc.Get("传输中"),
        TransferStatus.Completed => Loc.Get("已完成"),
        TransferStatus.Failed => Loc.Get("失败"),
        TransferStatus.Cancelled => Loc.Get("已取消"),
        _ => Loc.Get("未知状态")
    };

    private TransferDirection _direction;

    /// <summary>传输方向。</summary>
    public TransferDirection Direction
    {
        get => _direction;
        set
        {
            if (SetProperty(ref _direction, value))
            {
                OnPropertyChanged(nameof(DirectionText));
                OnPropertyChanged(nameof(ShowAcceptReject));
                OnPropertyChanged(nameof(CanRetry));
            }
        }
    }

    /// <summary>方向文本显示。</summary>
    public string DirectionText => Direction switch
    {
        TransferDirection.Send => Loc.Get("发送"),
        TransferDirection.Receive => Loc.Get("接收"),
        _ => Loc.Get("未知状态")
    };

    /// <summary>只有在接收且处于 Pending 时显示接受/拒绝。</summary>
    public bool ShowAcceptReject => !IsMessage
                                   && Direction == TransferDirection.Receive
                                   && Status == TransferStatus.Pending;

    /// <summary>语言切换后重新求值依赖 Loc 的显示文本。</summary>
    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(DirectionText));
        OnPropertyChanged(nameof(CanRetry));
    }

    /// <summary>从传输信息模型构建展示模型。</summary>
    public static FileTransferViewModel FromModel(FileTransferInfo model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return new FileTransferViewModel
        {
            TransferId = model.TransferId,
            FileName = model.FileName,
            FileSize = model.FileSize,
            TransferredSize = model.TransferredSize,
            Status = model.Status,
            SenderId = model.SenderId,
            ReceiverId = model.ReceiverId,
            ProgressPercentage = model.ProgressPercentage,
            SavePath = model.SavePath,
            Direction = model.Direction,
            SpeedBytesPerSecond = model.TransferRateBytesPerSec,
            SourcePath = model.Direction == TransferDirection.Send ? model.FilePath : null,
            TargetDeviceId = model.Direction == TransferDirection.Send ? model.ReceiverId : null,
            IsMessage = model.IsMessage,
            MessageText = model.MessageText
        };
    }
}
