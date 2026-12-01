using FileShare.Core.Models;
using FileShare.Mobile.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FileShare.Mobile.ViewModels;

public partial class FileTransferViewModel : ViewModelBase
{
    /// <summary>
    /// 传输ID
    /// </summary>    
    private string? _transferId;
    public string? TransferId
    {
        get { return _transferId; }
        set { SetProperty(ref _transferId, value); }
    }

    /// <summary>
    /// 文件名（文本消息时是摘要）
    /// </summary>    
    private string? _fileName;
    public string? FileName
    {
        get { return _fileName; }
        set { SetProperty(ref _fileName, value); }
    }

    /// <summary>是否为原生文本消息（气泡显示全文 + 复制，隐藏进度/大小）。</summary>
    private bool _isMessage;
    public bool IsMessage
    {
        get => _isMessage;
        set
        {
            if (SetProperty(ref _isMessage, value))
            {
                OnPropertyChanged(nameof(IsFileTransfer));
            }
        }
    }

    /// <summary>文本消息全文。</summary>
    private string? _messageText;
    public string? MessageText
    {
        get => _messageText;
        set => SetProperty(ref _messageText, value);
    }

    /// <summary>是否走普通文件分支（用于 XAML 隐藏进度 / 大小）。</summary>
    public bool IsFileTransfer => !IsMessage;

    //private string? _deviceName;
    //public string? DeviceName
    //{
    //    get { return _deviceName; }
    //    set { SetProperty(ref _deviceName, value); }
    //}

    private long _fileSize;

    public long FileSize
    {
        get { return _fileSize; }
        set
        {
            if (SetProperty(ref _fileSize, value))
            {
                OnPropertyChanged(nameof(FormattedFileSize));
            }
        }
    }

    private long _transferredSize;

    /// <summary>
    /// 已传输大小（字节）
    /// </summary>
    public long TransferredSize
    {
        get { return _transferredSize; }
        set
        {
            if (SetProperty(ref _transferredSize, value))
            {
                OnPropertyChanged(nameof(FormattedTransferredSize));
            }
        }
    }

    // 格式化的文件大小显示（如1.2MB）
    public string FormattedFileSize => FormatFileSize(_fileSize);

    // 格式化的已传输大小显示
    public string FormattedTransferredSize => FormatFileSize(_transferredSize);

    /// <summary>
    /// 传输状态
    /// </summary>
    private TransferStatus _status;

    public TransferStatus Status
    {
        get { return _status; }
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(StatusText));
            }
        }
    }

    /// <summary>
    /// 发送方ID
    /// </summary>
    public string? SenderId { get; set; }

    /// <summary>
    /// 接收方ID
    /// </summary>
    public string? ReceiverId { get; set; }

    // 传输进度百分比
    private double _progressPercentage;
    public double ProgressPercentage
    {
        get { return _progressPercentage; }
        set { if(SetProperty(ref _progressPercentage, value))              
            {
                OnPropertyChanged(nameof(ProgressFraction));
            }; }
    }

    public double ProgressFraction => _progressPercentage / 100.0;

    /// <summary>
    /// 文件保存路径
    /// </summary>    
    private string? _savePath;
    public string? SavePath
    {
        get { return _savePath; }
        set { SetProperty(ref _savePath, value); }
    }

    // 状态文本显示
    public string StatusText => Status switch
    {
        TransferStatus.Pending => L.Get("等待中"),
        TransferStatus.Transferring => L.Get("传输中"),
        TransferStatus.Completed => L.Get("已完成"),
        TransferStatus.Failed => L.Get("失败"),
        TransferStatus.Cancelled => L.Get("已取消"),
        _ => L.Get("未知状态")
    };

    private TransferDirection _direction;
    public TransferDirection Direction
    {
        get { return _direction; }
        set { if (SetProperty(ref _direction, value)) 
            {
                OnPropertyChanged(nameof(DirectionText));              
            } }
    }

    public string DirectionText => Direction switch
    {
        TransferDirection.Send => L.Get("发送"),
        TransferDirection.Receive => L.Get("接收"),      
        _ => L.Get("未知状态")
    };
  

    // 格式化文件大小的辅助方法
    private string FormatFileSize(long size)
    {
        string[] suffixes = { "B", "KB", "MB", "GB", "TB" };
        int index = 0;
        double sizeDouble = size;

        while (sizeDouble >= 1024 && index < suffixes.Length - 1)
        {
            sizeDouble /= 1024;
            index++;
        }

        return $"{sizeDouble:F1}{suffixes[index]}";
    }

    public static FileTransferViewModel FromModel(FileTransferInfo model)
    {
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
            IsMessage = model.IsMessage,
            MessageText = model.MessageText
        };
    }
}