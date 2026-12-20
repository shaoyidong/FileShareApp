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

namespace FileShare.Mobile.Tests.ViewModels;

public class HistoryViewModelTests
{
    private readonly Mock<IFileShareServiceManager> _manager = new();
    private readonly Mock<IAlertService> _alert = new();
    private readonly Mock<INavigation> _navigation = new();
    private readonly Mock<IPermissionService> _permission = new();
    private readonly HistoryViewModel _vm;

    public HistoryViewModelTests()
    {
        _vm = new HistoryViewModel(
            _manager.Object,
            _alert.Object,
            _navigation.Object,
            _permission.Object,
            NullLoggerFactory.Instance);
    }

    private static ReceiveHistoryEntity Entity(int id, string name = "file.txt") => new()
    {
        Id = id,
        FileName = name,
        FileSize = 100,
        SavePath = "/tmp",
        SenderId = "peer",
        SenderDeviceName = "Peer",
        CreatedAt = System.DateTime.UtcNow,
        Status = TransferStatus.Completed,
        Direction = TransferDirection.Receive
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

        Assert.Equal(2, _vm.ReceiveHistory.Count);
        Assert.Equal(5, _vm.TotalCount);
        Assert.True(_vm.HasMore);
        Assert.True(_vm.HasLoaded);
        Assert.False(_vm.ShowInitialLoading);

        _vm.LoadMoreCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => _vm.ReceiveHistory.Count == 5 && !_vm.HasMore);
        Assert.Equal("a.txt", _vm.ReceiveHistory[0].FileName);
        _manager.Verify(m => m.GetReceiveHistoryPageAsync(HistoryPager.DefaultPageSize, 9, null), Times.Once);
    }

    [Fact]
    public async Task DeleteSingle_RemovesItem_AndUpdatesTotalCount()
    {
        SetupFirstPage(2, 5, Entity(10, "a.txt"), Entity(9, "b.txt"));
        _manager.Setup(m => m.DeleteSingleReceiveHistoryAsync(10)).ReturnsAsync(true);
        _alert.Setup(a => a.DisplayToastAsync(It.IsAny<string>(), It.IsAny<double>())).Returns(Task.CompletedTask);
        await _vm.LoadHistoryAsync();
        var target = _vm.ReceiveHistory[0];

        _vm.DeleteSingleHistoryCommand.Execute(target);

        await FakeShellContext.WaitUntilAsync(() => _vm.ReceiveHistory.Count == 1);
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
            .Setup(a => a.DisplayAlertAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(true);
        _alert.Setup(a => a.DisplayToastAsync(It.IsAny<string>(), It.IsAny<double>())).Returns(Task.CompletedTask);
        await _vm.LoadHistoryAsync();

        _vm.DeleteHistoryCommand.Execute(null);

        await FakeShellContext.WaitUntilAsync(() => _vm.ReceiveHistory.Count == 0 && _vm.TotalCount == 0);
        Assert.False(_vm.HasMore);
        _manager.Verify(m => m.ClearReceiveHistoryAsync(), Times.Once);
    }
}
