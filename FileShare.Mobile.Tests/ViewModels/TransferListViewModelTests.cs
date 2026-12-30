using FileShare.Presentation.Services;
using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Mobile.Services;
using FileShare.Mobile.ViewModels;
using FileShare.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using FileShare.Presentation.ViewModels;

namespace FileShare.Mobile.Tests.ViewModels;

public class TransferListViewModelTests
{
    private const string LocalDeviceId = "local-id";

    private readonly Mock<IFileShareServiceManager> _manager = new();
    private readonly Mock<IAlertService> _alert = new();
    private readonly Mock<IFileTransferForegroundService> _foreground = new();
    private readonly Mock<IAppSettingsService> _settings = new();
    private readonly FakeShellContext _shell = new();
    private readonly TransferListViewModel _vm;

    public TransferListViewModelTests()
    {
        _settings.SetupGet(s => s.Current).Returns(new AppSettings());
        _foreground.Setup(f => f.StartServiceAsync()).Returns(Task.CompletedTask);
        _alert.Setup(a => a.DisplayToastAsync(It.IsAny<string>(), It.IsAny<double>()))
            .Returns(Task.CompletedTask);

        var devices = new DeviceListViewModel(
            _manager.Object, _settings.Object, null, _shell, _shell.UiDispatcher, LocalDeviceId,
            NullLogger<DeviceListViewModel>.Instance, () => new FakeUiTimer());

        _vm = new TransferListViewModel(
            _manager.Object,
            _alert.Object,
            _foreground.Object,
            _settings.Object,
            devices,
            _shell,
            _shell.UiDispatcher,
            LocalDeviceId,
            NullLogger<TransferListViewModel>.Instance);
    }

    private static FileTransferInfo NewInfo(
        TransferStatus status = TransferStatus.Pending,
        TransferDirection direction = TransferDirection.Receive) => new()
    {
        TransferId = "t-1",
        FileName = "file.txt",
        FileSize = 1024,
        TransferredSize = 0,
        Status = status,
        SenderId = direction == TransferDirection.Send ? LocalDeviceId : "peer-1",
        ReceiverId = direction == TransferDirection.Send ? "peer-1" : LocalDeviceId,
        Direction = direction
    };

    [Fact]
    public async Task ReceiveRequest_ShowsNativeAlert_AndAcceptsWhenUserConfirms()
    {
        var alertShown = false;
        _alert
            .Setup(a => a.ShowConfirmationAsync(
                "接收文件",
                It.Is<string>(m => m.Contains("file.txt")),
                MessageBoxIcon.Question,
                "接收",
                "拒绝"))
            .Callback(() => alertShown = true)
            .ReturnsAsync(true);
        var accepted = false;
        _manager
            .Setup(m => m.HandleTransferRequest("t-1", true, It.IsAny<string?>()))
            .Callback(() => accepted = true);

        _manager.Raise(m => m.OnTransferRequestSendAndReceive += null, NewInfo());

        await FakeShellContext.WaitUntilAsync(() => accepted);
        Assert.True(alertShown);
        var vm = Assert.Single(_vm.ReceivedTransferTasks);
        Assert.Single(_vm.TransferTasks);
        Assert.Equal("file.txt", vm.FileName);
        Assert.True(vm.ShowAcceptReject);
        _manager.Verify(m => m.HandleTransferRequest("t-1", true, null), Times.Once);
    }

    [Fact]
    public async Task ReceiveRequest_WhenUserRejectsInAlert_RejectsTransfer()
    {
        _alert
            .Setup(a => a.ShowConfirmationAsync(
                "接收文件",
                It.IsAny<string>(),
                MessageBoxIcon.Question,
                "接收",
                "拒绝"))
            .ReturnsAsync(false);
        var rejected = false;
        _manager
            .Setup(m => m.HandleTransferRequest("t-1", false, It.IsAny<string?>()))
            .Callback(() => rejected = true);

        _manager.Raise(m => m.OnTransferRequestSendAndReceive += null, NewInfo());

        await FakeShellContext.WaitUntilAsync(() => rejected);
        _manager.Verify(m => m.HandleTransferRequest("t-1", false, null), Times.Once);
    }

    [Fact]
    public async Task ReceiveRequest_WhenSenderCancelsBeforeDecision_IgnoresLaterAcceptAndShowsCancelled()
    {
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Pending));
        _vm.TransferTasks.Add(vm);
        _vm.ReceivedTransferTasks.Add(vm);

        var cancelled = NewInfo(TransferStatus.Cancelled);
        _manager.Raise(m => m.OnTransferCompleted += null, cancelled, TransferCancelReasons.SenderCancelled);

        Assert.Equal(TransferStatus.Cancelled, vm.Status);
        Assert.False(vm.ShowAcceptReject);
        Assert.Contains("文件传输取消", _shell.StatusMessage);
        _alert.Verify(
            a => a.DisplayToastAsync(It.Is<string>(m => m.Contains("发送方已取消传输")), It.IsAny<double>()),
            Times.Once);

        // 用户随后仍在原生弹窗上点了「接收」/「拒绝」：已取消的任务不得再触发传输
        _vm.AcceptTransferCommand.Execute(vm);
        _vm.RejectTransferCommand.Execute(vm);
        await Task.Yield();
        _manager.Verify(
            m => m.HandleTransferRequest(It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<string?>()),
            Times.Never);
    }

    [Fact]
    public void ProgressUpdated_UpdatesExistingItem_AndStatusMessage()
    {
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Pending));
        _vm.TransferTasks.Add(vm);
        _vm.ReceivedTransferTasks.Add(vm);
        var updated = NewInfo(TransferStatus.Transferring);
        updated.TransferredSize = 512;

        _manager.Raise(m => m.OnTransferProgressUpdated += null, updated);

        Assert.Equal(TransferStatus.Transferring, vm.Status);
        Assert.Equal(512, vm.TransferredSize);
        Assert.Equal(50, vm.ProgressPercentage);
        Assert.Contains("正在传输", _shell.StatusMessage);
    }

    [Fact]
    public void Completed_UpdatesItem_AndStopsForegroundServiceWhenIdle()
    {
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Transferring));
        _vm.TransferTasks.Add(vm);
        _vm.ReceivedTransferTasks.Add(vm);
        var completed = NewInfo(TransferStatus.Completed);
        completed.TransferredSize = 1024;

#pragma warning disable CS8625 // Moq 触发事件要求使用 `+= null` 模式
        _manager.Raise(m => m.OnTransferCompleted += null, completed, (string?)null);
#pragma warning restore CS8625

        Assert.Equal(TransferStatus.Completed, vm.Status);
        Assert.Equal(100, vm.ProgressPercentage);
        Assert.Equal("文件传输完成: file.txt", _shell.StatusMessage);
        _foreground.Verify(f => f.StopService(), Times.Once);
    }

    [Fact]
    public async Task RemoveCommand_ForPending_CancelsAndRemovesFromLists()
    {
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Pending));
        _vm.TransferTasks.Add(vm);
        _vm.ReceivedTransferTasks.Add(vm);

        _vm.RemoveTransferCommand.Execute(vm);

        await FakeShellContext.WaitUntilAsync(() => _vm.TransferTasks.Count == 0 && _vm.ReceivedTransferTasks.Count == 0);
        _manager.Verify(m => m.CancelTransfer("t-1"), Times.Once);
    }

    [Fact]
    public async Task RemoveCommand_ForTransferring_WhenUserDeclines_KeepsTask()
    {
        var confirmShown = false;
        _alert
            .Setup(a => a.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<MessageBoxIcon>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()))
            .Callback(() => confirmShown = true)
            .ReturnsAsync(false);
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Transferring));
        _vm.TransferTasks.Add(vm);
        _vm.ReceivedTransferTasks.Add(vm);

        _vm.RemoveTransferCommand.Execute(vm);

        await FakeShellContext.WaitUntilAsync(() => confirmShown);
        Assert.Contains(vm, _vm.TransferTasks);
        _manager.Verify(m => m.CancelTransfer(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AcceptCommand_ForwardsFixedSaveDirectory()
    {
        var accepted = false;
        _settings.SetupGet(s => s.Current).Returns(new AppSettings { SaveDirectory = "/fixed/dir" });
        _manager
            .Setup(m => m.HandleTransferRequest("t-1", true, "/fixed/dir"))
            .Callback(() => accepted = true);
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Pending));

        _vm.AcceptTransferCommand.Execute(vm);

        await FakeShellContext.WaitUntilAsync(() => accepted);
        _manager.Verify(m => m.HandleTransferRequest("t-1", true, "/fixed/dir"), Times.Once);
    }

    [Fact]
    public async Task RejectCommand_CallsHandleTransferRequest()
    {
        var rejected = false;
        _manager
            .Setup(m => m.HandleTransferRequest("t-1", false, null))
            .Callback(() => rejected = true);
        var vm = FileTransferViewModel.FromModel(NewInfo(TransferStatus.Pending));

        _vm.RejectTransferCommand.Execute(vm);

        await FakeShellContext.WaitUntilAsync(() => rejected);
        _manager.Verify(m => m.HandleTransferRequest("t-1", false, null), Times.Once);
    }
}
