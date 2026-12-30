using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using FileShare.Presentation.Abstractions;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.ViewModels;

namespace FileShare.Core.Tests.Presentation;

public class TransferListViewModelBaseTests
{
    private readonly Mock<IFileShareServiceManager> _manager = new();
    private readonly InlineShellContext _shell = new();
    private readonly UiThreadDispatcher _dispatcher = new(new InlineSynchronizationContext());
    private readonly TestTransferListViewModel _vm;

    public TransferListViewModelBaseTests()
    {
        _vm = new TestTransferListViewModel(_manager.Object, _shell, _dispatcher, "local-id");
    }

    private static FileTransferInfo Info(
        TransferStatus status = TransferStatus.Pending,
        TransferDirection direction = TransferDirection.Receive,
        string id = "t-1") => new()
    {
        TransferId = id,
        FileName = "file.txt",
        FileSize = 1024,
        TransferredSize = 0,
        Status = status,
        Direction = direction,
        SenderId = direction == TransferDirection.Receive ? "peer" : "local-id",
        ReceiverId = direction == TransferDirection.Receive ? "local-id" : "peer"
    };

    [Fact]
    public void RequestEvent_IsForwardedToDerivedHandler()
    {
        var info = Info();
        _manager.Raise(m => m.OnTransferRequestSendAndReceive += null, info);

        Assert.Same(info, Assert.Single(_vm.Requests));
    }

    [Fact]
    public void AddTransfer_InsertsIntoMainAndDirectionLists()
    {
        var receive = _vm.AddTransferForTest(Info(id: "r-1"));
        var send = _vm.AddTransferForTest(Info(direction: TransferDirection.Send, id: "s-1"));

#pragma warning disable CA1861 // 不要将常量数组作为参数
        Assert.Equal(new[] { "s-1", "r-1" }, _vm.TransferTasks.Select(v => v.TransferId));
#pragma warning restore CA1861 // 不要将常量数组作为参数
        Assert.Same(receive, Assert.Single(_vm.ReceivedTransferTasks));
        Assert.Same(send, Assert.Single(_vm.SentTransferTasks));
    }

    [Fact]
    public void ProgressEvent_UpdatesTaskAndStatusMessage()
    {
        var vm = _vm.AddTransferForTest(Info(status: TransferStatus.Pending));
        var updated = Info(status: TransferStatus.Transferring);
        updated.TransferredSize = 512;

        _manager.Raise(m => m.OnTransferProgressUpdated += null, updated);

        Assert.Equal(TransferStatus.Transferring, vm.Status);
        Assert.Equal(512, vm.TransferredSize);
        Assert.Equal(50, vm.ProgressPercentage);
        Assert.Contains("正在传输", _shell.StatusMessage);
        Assert.True(_vm.ChangedCount > 0);
    }

    [Fact]
    public void ProgressEvent_ForUnknownTransfer_IsIgnored()
    {
        _manager.Raise(m => m.OnTransferProgressUpdated += null, Info(id: "missing"));

        Assert.Equal(string.Empty, _shell.StatusMessage);
    }

    [Fact]
    public void CompletedEvent_UpdatesTask_NotifiesHook_AndStatusMessage()
    {
        var vm = _vm.AddTransferForTest(Info(status: TransferStatus.Transferring));
        var completed = Info(status: TransferStatus.Completed);
        completed.TransferredSize = 1024;

#pragma warning disable CS8625 // Moq 触发事件要求使用 `+= null` 模式
        _manager.Raise(m => m.OnTransferCompleted += null, completed, (string?)null);
#pragma warning restore CS8625

        Assert.Equal(TransferStatus.Completed, vm.Status);
        Assert.Equal(100, vm.ProgressPercentage);
        Assert.Equal(0, vm.SpeedBytesPerSecond);
        Assert.Contains("文件传输完成", _shell.StatusMessage);
        Assert.True(_vm.CompletedHookCalled);
    }

    [Fact]
    public void RemoveTransferForTest_RemovesFromAllLists()
    {
        var vm = _vm.AddTransferForTest(Info());

        _vm.RemoveTransferForTest(vm);

        Assert.Empty(_vm.TransferTasks);
        Assert.Empty(_vm.ReceivedTransferTasks);
        Assert.Empty(_vm.SentTransferTasks);
    }

    [Fact]
    public async Task RemoveTransferAsync_Pending_CancelsAndRemoves()
    {
        var vm = _vm.AddTransferForTest(Info(status: TransferStatus.Pending));
        var confirmed = false;

        await _vm.RemoveTransferForTestAsync(vm, () =>
        {
            confirmed = true;
            return Task.FromResult(true);
        });

        Assert.False(confirmed);
        _manager.Verify(m => m.CancelTransfer("t-1"), Times.Once);
        Assert.Empty(_vm.TransferTasks);
        Assert.Empty(_vm.ReceivedTransferTasks);
        Assert.Contains("已拒绝文件", _shell.StatusMessage);
    }

    [Fact]
    public async Task RemoveTransferAsync_Transferring_Confirms_CancelsAndRemoves()
    {
        var vm = _vm.AddTransferForTest(Info(status: TransferStatus.Transferring));

        await _vm.RemoveTransferForTestAsync(vm, () => Task.FromResult(true));

        _manager.Verify(m => m.CancelTransfer("t-1"), Times.Once);
        Assert.Empty(_vm.TransferTasks);
        Assert.Empty(_vm.ReceivedTransferTasks);
        Assert.Contains("已取消传输", _shell.StatusMessage);
    }

    [Fact]
    public async Task RemoveTransferAsync_Transferring_Declined_KeepsTask()
    {
        var vm = _vm.AddTransferForTest(Info(status: TransferStatus.Transferring));

        await _vm.RemoveTransferForTestAsync(vm, () => Task.FromResult(false));

        _manager.Verify(m => m.CancelTransfer(It.IsAny<string>()), Times.Never);
        Assert.Single(_vm.TransferTasks);
        Assert.Single(_vm.ReceivedTransferTasks);
    }

    [Theory]
    [InlineData(TransferStatus.Completed)]
    [InlineData(TransferStatus.Failed)]
    [InlineData(TransferStatus.Cancelled)]
    public async Task RemoveTransferAsync_TerminalState_RemovesWithoutCancel(TransferStatus status)
    {
        var vm = _vm.AddTransferForTest(Info(status: status));

        await _vm.RemoveTransferForTestAsync(vm, () => throw new InvalidOperationException("终态不应请求确认"));

        _manager.Verify(m => m.CancelTransfer(It.IsAny<string>()), Times.Never);
        Assert.Empty(_vm.TransferTasks);
        Assert.Empty(_vm.ReceivedTransferTasks);
    }

    [Fact]
    public async Task RemoveTransferAsync_NullTransferId_IsIgnored()
    {
        var vm = new FileTransferViewModel { TransferId = null, Status = TransferStatus.Pending };

        await _vm.RemoveTransferForTestAsync(vm, () => throw new InvalidOperationException("缺少传输 ID 不应请求确认"));

        _manager.Verify(m => m.CancelTransfer(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void Dispose_UnsubscribesFromServiceEvents()
    {
        _vm.Dispose();
        _manager.Raise(m => m.OnTransferRequestSendAndReceive += null, Info());
        _manager.Raise(m => m.OnTransferProgressUpdated += null, Info());
#pragma warning disable CS8625 // Moq 触发事件要求使用 `+= null` 模式
        _manager.Raise(m => m.OnTransferCompleted += null, Info(), (string?)null);
#pragma warning restore CS8625

        Assert.Empty(_vm.Requests);
    }

    private sealed class TestTransferListViewModel : TransferListViewModelBase
    {
        public TestTransferListViewModel(
            IFileShareServiceManager manager,
            IShellStatusContext shell,
            UiThreadDispatcher dispatcher,
            string localId)
            : base(manager, shell, dispatcher, localId, NullLogger.Instance)
        {
        }

        public List<FileTransferInfo> Requests { get; } = new();
        public bool CompletedHookCalled { get; private set; }
        public int ChangedCount { get; private set; }

        protected override void OnTransferListChanged() => ChangedCount++;

        protected override void OnCompleted(FileTransferInfo info, string? errorMessage) => CompletedHookCalled = true;

        protected override Task OnTransferRequestedAsync(FileTransferInfo info)
        {
            Requests.Add(info);
            return Task.CompletedTask;
        }

        public FileTransferViewModel AddTransferForTest(FileTransferInfo info) => AddTransfer(info);

        public void RemoveTransferForTest(FileTransferViewModel viewModel) => RemoveTransferFromLists(viewModel);

        public Task RemoveTransferForTestAsync(FileTransferViewModel viewModel, Func<Task<bool>> confirmCancelAsync) =>
            RemoveTransferAsync(viewModel, confirmCancelAsync);
    }

    private sealed class InlineShellContext : IShellStatusContext
    {
        public string StatusMessage { get; set; } = string.Empty;
    }

    private sealed class InlineSynchronizationContext : System.Threading.SynchronizationContext
    {
        public override void Post(System.Threading.SendOrPostCallback d, object? state) => d(state);

        public override void Send(System.Threading.SendOrPostCallback d, object? state) => d(state);
    }
}
