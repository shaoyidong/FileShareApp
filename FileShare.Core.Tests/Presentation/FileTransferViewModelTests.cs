using FileShare.Core.Models;
using FileShare.Presentation;
using Xunit;
using FileShare.Presentation.ViewModels;

namespace FileShare.Core.Tests.Presentation;

public class FileTransferViewModelTests
{
    [Fact]
    public void FromModel_MapsCoreFields_AndFormatsSizes()
    {
        var model = new FileTransferInfo
        {
            TransferId = "t-1",
            FileName = "video.mp4",
            FileSize = 2048,
            TransferredSize = 1024,
            Status = TransferStatus.Transferring,
            Direction = TransferDirection.Send,
            SenderId = "local",
            ReceiverId = "peer",
            FilePath = "/src/video.mp4",
            TransferRateBytesPerSec = 1536
        };

        var vm = FileTransferViewModel.FromModel(model);

        Assert.Equal("t-1", vm.TransferId);
        Assert.Equal("video.mp4", vm.FileName);
        Assert.Equal("2KB", vm.FormattedFileSize);
        Assert.Equal("1KB", vm.FormattedTransferredSize);
        Assert.Equal("1.5KB/s", vm.SpeedText);
        Assert.Equal(0.5, vm.ProgressFraction);
        Assert.Equal("/src/video.mp4", vm.SourcePath);
        Assert.Equal("peer", vm.TargetDeviceId);
        Assert.True(vm.IsFileTransfer);
        Assert.False(vm.ShowAcceptReject);
    }

    [Fact]
    public void SpeedAndRetryVisibility_DependOnState()
    {
        var vm = new FileTransferViewModel
        {
            Direction = TransferDirection.Send,
            Status = TransferStatus.Failed,
            SourcePath = "/src/a.txt",
            TargetDeviceId = "peer",
            SpeedBytesPerSecond = 2048
        };

        // 失败态不显示速率；满足条件时允许重试
        Assert.False(vm.ShowSpeed);
        Assert.True(vm.CanRetry);

        // 传输中才显示速率
        vm.Status = TransferStatus.Transferring;
        Assert.True(vm.ShowSpeed);
        Assert.False(vm.CanRetry);
    }

    [Fact]
    public void ReceivePending_ShowsAcceptReject_UnlessMessage()
    {
        var vm = new FileTransferViewModel
        {
            Direction = TransferDirection.Receive,
            Status = TransferStatus.Pending
        };

        Assert.True(vm.ShowAcceptReject);

        vm.IsMessage = true;
        Assert.False(vm.ShowAcceptReject);
        Assert.False(vm.IsFileTransfer);
    }

    [Fact]
    public void MessagePreview_FlattensAndTruncates()
    {
        var vm = new FileTransferViewModel
        {
            MessageText = "第一行\r\n第二行\t" + new string('x', 100)
        };

        Assert.DoesNotContain('\n', vm.MessagePreview);
        Assert.DoesNotContain('\r', vm.MessagePreview);
        Assert.DoesNotContain('\t', vm.MessagePreview);
        Assert.EndsWith("…", vm.MessagePreview);
        Assert.True(vm.MessagePreview.Length <= 61);
    }

    [Fact]
    public void StatusAndDirectionText_UseLocalizedKeys()
    {
        var vm = new FileTransferViewModel
        {
            Status = TransferStatus.Completed,
            Direction = TransferDirection.Receive
        };

        Assert.Equal("已完成", vm.StatusText);
        Assert.Equal("接收", vm.DirectionText);
    }
}
