using FileShare.Presentation.Services;
using System.Collections.Generic;
using System.Threading.Tasks;
using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using FileShare.Mobile.Services;
using FileShare.Mobile.ViewModels;
using FileShare.Presentation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Maui.Controls;
using Moq;
using Xunit;
using FileShare.Presentation.Helpers;

namespace FileShare.Mobile.Tests.ViewModels;

public class HistoryViewModelTests
{
    private readonly Mock<IFileShareServiceManager> _manager = new();
    private readonly Mock<IAlertService> _alert = new();
    private readonly Mock<INavigation> _navigation = new();
    private readonly Mock<IPermissionService> _permission = new();
    private readonly Mock<IClipboardService> _clipboard = new();
    private readonly HistoryViewModel _vm;

    public HistoryViewModelTests()
    {
        _vm = new HistoryViewModel(
            _manager.Object,
            _alert.Object,
            _navigation.Object,
            _permission.Object,
            _clipboard.Object,
            NullLoggerFactory.Instance);
    }

    private static ReceiveHistoryEntity Entity(int id, string name = "file.txt", TransferDirection direction = TransferDirection.Receive) => new()
    {
        Id = id,
        FileName = name,
        FileSize = 100,
        SavePath = "/tmp",
        PeerId = "peer",
        PeerName = "Peer",
        CreatedAt = System.DateTime.UtcNow,
        Status = TransferStatus.Completed,
        Direction = direction
    };

    private void SetupFirstPage(int count, int total, params ReceiveHistoryEntity[] items)
    {
        _manager
            .Setup(m => m.GetReceiveHistoryPageAsync(HistoryPager.DefaultPageSize, null, null))
            .ReturnsAsync(items);
        _manager
            .Setup(m => m.CountReceiveHistoryAsync(null))
            .ReturnsAsync(total);
    }

    [Fact]
    public async Task LoadHistory_UsesPager_AndLoadMoreAppendsNextPage()
    {
        SetupFirstPage(2, 5, Entity(10, "a.txt"), Entity(9, "b.txt"));
        _manager
            .Setup(m => m.GetReceiveHistoryPageAsync(HistoryPager.DefaultPageSize, 9, null))
            .ReturnsAsync(new List<ReceiveHistoryEntity> { Entity(8), Entity(7), Entity(6) });

        await _vm.LoadHistoryAsync();

        Assert.Equal(2, _vm.HistoryItems.Count);
        Assert.Equal(5, _vm.TotalCount);
        Assert.True(_vm.HasMore);
        Assert.True(_vm.HasLoaded);
        Assert.False(_vm.ShowInitialLoading);

        _vm.LoadMoreCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => _vm.HistoryItems.Count == 5 && !_vm.HasMore);
        Assert.Equal("a.txt", _vm.HistoryItems[0].FileName);
        _manager.Verify(m => m.GetReceiveHistoryPageAsync(HistoryPager.DefaultPageSize, 9, null), Times.Once);
    }

    [Fact]
    public async Task DeleteSingle_RemovesItem_AndUpdatesTotalCount()
    {
        SetupFirstPage(2, 5, Entity(10, "a.txt"), Entity(9, "b.txt"));
        _manager.Setup(m => m.DeleteSingleReceiveHistoryAsync(10)).ReturnsAsync(true);
        _alert.Setup(a => a.DisplayToastAsync(It.IsAny<string>(), It.IsAny<double>())).Returns(Task.CompletedTask);
        await _vm.LoadHistoryAsync();
        var target = _vm.HistoryItems[0];

        _vm.DeleteSingleHistoryCommand.Execute(target);

        await FakeShellContext.WaitUntilAsync(() => _vm.HistoryItems.Count == 1);
        Assert.Equal(4, _vm.TotalCount);
        Assert.True(_vm.HasMore);
        _manager.Verify(m => m.DeleteSingleReceiveHistoryAsync(10), Times.Once);
    }

    [Fact]
    public async Task ClearHistory_WhenConfirmed_ClearsListAndResetsCounts()
    {
        SetupFirstPage(2, 5, Entity(10, "a.txt"), Entity(9, "b.txt"));
        _manager.Setup(m => m.ClearReceiveHistoryAsync()).ReturnsAsync(true);
        _alert
            .Setup(a => a.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<MessageBoxIcon>(),
                It.IsAny<string?>(),
                It.IsAny<string?>()))
            .ReturnsAsync(true);
        _alert.Setup(a => a.DisplayToastAsync(It.IsAny<string>(), It.IsAny<double>())).Returns(Task.CompletedTask);
        await _vm.LoadHistoryAsync();

        _vm.DeleteHistoryCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => _vm.HistoryItems.Count == 0 && _vm.TotalCount == 0);
        Assert.False(_vm.HasMore);
        _manager.Verify(m => m.ClearReceiveHistoryAsync(), Times.Once);
    }

    [Fact]
    public async Task FilterSwitch_UsesMemoryCache_WhenAllRecordsFitOnePage()
    {
        SetupFirstPage(2, 2, Entity(3, "received.txt"), Entity(2, "sent.txt", TransferDirection.Send));
        await _vm.LoadHistoryAsync();
        Assert.True(_vm.IsAllFilter);
        Assert.Equal(2, _vm.HistoryItems.Count);

        _vm.ShowSentCommand.Execute(null);
        await FakeShellContext.WaitUntilAsync(() => !_vm.IsLoading && _vm.TotalCount == 1);

        Assert.True(_vm.IsSentFilter);
        Assert.False(_vm.IsAllFilter);
        Assert.Equal(1, _vm.TotalCount);
        var item = Assert.Single(_vm.HistoryItems);
        Assert.Equal("sent.txt", item.FileName);
        Assert.False(_vm.IsLoading);

        // 同一筛选项重复点击应直接忽略。
        _vm.ShowSentCommand.Execute(null);
        // 切回全部也直接读取全量缓存。
        _vm.ShowAllCommand.Execute(null);
        await FakeShellContext.WaitUntilAsync(() => !_vm.IsLoading && _vm.HistoryItems.Count == 2);
        Assert.True(_vm.IsAllFilter);
        Assert.Equal(2, _vm.HistoryItems.Count);

        _manager.Verify(
            m => m.GetReceiveHistoryPageAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<TransferDirection?>()),
            Times.Once);
        _manager.Verify(
            m => m.CountReceiveHistoryAsync(It.IsAny<TransferDirection?>()),
            Times.Once);
    }

    [Fact]
    public async Task RapidFilterSwitch_DiscardsStaleQueryResult()
    {
        // 超过一页，不能走全量缓存；模拟先点「仅接收」再立刻点「仅发送」。
        SetupFirstPage(2, 150, Entity(10, "a.txt"), Entity(9, "b.txt"));
        await _vm.LoadHistoryAsync();
        Assert.True(_vm.HasMore);

        var receiveTcs = new TaskCompletionSource<IReadOnlyList<ReceiveHistoryEntity>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var sentTcs = new TaskCompletionSource<IReadOnlyList<ReceiveHistoryEntity>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _manager
            .Setup(m => m.GetReceiveHistoryPageAsync(HistoryPager.DefaultPageSize, null, TransferDirection.Receive))
            .Returns(receiveTcs.Task);
        _manager.Setup(m => m.CountReceiveHistoryAsync(TransferDirection.Receive)).ReturnsAsync(1);
        _manager
            .Setup(m => m.GetReceiveHistoryPageAsync(HistoryPager.DefaultPageSize, null, TransferDirection.Send))
            .Returns(sentTcs.Task);
        _manager.Setup(m => m.CountReceiveHistoryAsync(TransferDirection.Send)).ReturnsAsync(1);

        _vm.ShowReceivedCommand.Execute(null);
        _vm.ShowSentCommand.Execute(null);
        Assert.True(_vm.IsSentFilter);
        Assert.True(_vm.IsLoading);

        // 先返回的旧筛选结果必须被丢弃，最终界面只能保留「仅发送」的数据。
        receiveTcs.SetResult(new List<ReceiveHistoryEntity> { Entity(5, "old-recv.txt") });
        sentTcs.SetResult(new List<ReceiveHistoryEntity>
        {
            Entity(6, "new-sent.txt", TransferDirection.Send)
        });

        await FakeShellContext.WaitUntilAsync(() =>
            !_vm.IsLoading && _vm.HistoryItems.Count == 1 && _vm.TotalCount == 1);
        Assert.True(_vm.IsSentFilter);
        Assert.Equal("new-sent.txt", _vm.HistoryItems[0].FileName);
        Assert.False(_vm.IsLoading);
        Assert.False(_vm.ShowInitialLoading);
    }

    [Fact]
    public async Task DeleteSingle_FromCachedFilter_RemovesItemFromCache()
    {
        SetupFirstPage(2, 2, Entity(3, "received.txt"), Entity(2, "sent.txt", TransferDirection.Send));
        _manager.Setup(m => m.DeleteSingleReceiveHistoryAsync(2)).ReturnsAsync(true);
        _alert.Setup(a => a.DisplayToastAsync(It.IsAny<string>(), It.IsAny<double>())).Returns(Task.CompletedTask);
        await _vm.LoadHistoryAsync();

        _vm.ShowSentCommand.Execute(null);
        await FakeShellContext.WaitUntilAsync(() => !_vm.IsLoading && _vm.HistoryItems.Count == 1 && _vm.TotalCount == 1);
        _vm.DeleteSingleHistoryCommand.Execute(_vm.HistoryItems[0]);

        await FakeShellContext.WaitUntilAsync(() => _vm.HistoryItems.Count == 0 && _vm.TotalCount == 0);
        _vm.ShowAllCommand.Execute(null);
        await FakeShellContext.WaitUntilAsync(() => !_vm.IsLoading && _vm.HistoryItems.Count == 1);
        var item = Assert.Single(_vm.HistoryItems);
        Assert.Equal("received.txt", item.FileName);
        Assert.Equal(1, _vm.TotalCount);
        _manager.Verify(
            m => m.GetReceiveHistoryPageAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<TransferDirection?>()),
            Times.Once);
    }
}
