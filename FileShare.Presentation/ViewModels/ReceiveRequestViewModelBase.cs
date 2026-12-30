using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using FileShare.Core.Models;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using FileShare.Presentation.Helpers;

namespace FileShare.Presentation.ViewModels;

/// <summary>接收文件确认弹窗 ViewModel 的跨端公共逻辑（展示发送者 / 文件 / 大小 / 目录）。</summary>
public abstract partial class ReceiveRequestViewModelBase : ViewModelBase
{
    [ObservableProperty]
    public partial string SenderText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FileText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SizeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DirectoryText { get; set; } = string.Empty;

    /// <summary>是否把对方加入收藏（以后自动接收）。</summary>
    [ObservableProperty]
    public partial bool AlwaysAccept { get; set; }

    /// <summary>按传输信息刷新界面状态。</summary>
    public void Initialize(FileTransferInfo transfer, string? saveDirectory, string? senderName)
    {
        var displayName = string.IsNullOrEmpty(transfer.RelativePath)
            ? transfer.FileName
            : Path.Combine(transfer.RelativePath, transfer.FileName);

        SenderText = string.IsNullOrWhiteSpace(senderName)
            ? Loc.Get("来自未知设备")
            : Loc.F("来自：{0}", senderName);
        FileText = displayName;
        SizeText = Loc.F("大小：{0}", FileSizeFormatter.Format(transfer.FileSize, spaceBeforeUnit: true));
        DirectoryText = string.IsNullOrEmpty(saveDirectory)
            ? Loc.Get("（按文件类型自动归类：图片 / 视频 / 音乐 / 文档 / 下载）")
            : saveDirectory;
    }
}
