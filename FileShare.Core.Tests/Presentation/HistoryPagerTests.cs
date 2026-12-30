using FileShare.Core.Models;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using FileShare.Presentation;
using Moq;
using Xunit;
using FileShare.Presentation.Helpers;

namespace FileShare.Core.Tests.Presentation;

public class HistoryPagerTests
{
    private readonly Mock<IFileShareServiceManager> _serviceManager = new();

    [Fact]
    public async Task LoadFirstPageAsync_ReturnsMappedItems_AndComputesHasMore()
    {
        SetupPage(null, Page(300, 100), total: 250);
        var pager = new HistoryPager(_serviceManager.Object);

        var items = await pager.LoadFirstPageAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(100, items.Count);
        Assert.Equal(300, items[0].Id);
        Assert.Equal(201, items[^1].Id);
        Assert.Equal(250, pager.TotalCount);
        Assert.Equal(100, pager.LoadedCount);
        Assert.True(pager.HasMore);
    }

    [Fact]
    public async Task LoadNextPageAsync_UsesLastLoadedIdAsCursor_AndStopsAtEnd()
    {
        SetupPage(null, Page(300, 100), total: 250);
        SetupPage(201, Page(200, 100), total: 250);
        SetupPage(101, Page(100, 50), total: 250);
        var pager = new HistoryPager(_serviceManager.Object);
        await pager.LoadFirstPageAsync(null, TestContext.Current.CancellationToken);

        var second = await pager.LoadNextPageAsync(null, TestContext.Current.CancellationToken);
        Assert.True(pager.HasMore);
        var third = await pager.LoadNextPageAsync(null, TestContext.Current.CancellationToken);
        var exhausted = await pager.LoadNextPageAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(200, second[0].Id);
        Assert.Equal(51, third[^1].Id);
        Assert.False(pager.HasMore); // 250 = 100 + 100 + 50，已全部加载
        Assert.Empty(exhausted);
        _serviceManager.Verify(m => m.GetReceiveHistoryPageAsync(100, 201, null), Times.Once);
        _serviceManager.Verify(m => m.GetReceiveHistoryPageAsync(100, 101, null), Times.Once);
    }

    [Fact]
    public async Task LoadMore_WhenTotalReached_DoesNotQueryAgain()
    {
        SetupPage(null, Page(200, 100), total: 100);
        var pager = new HistoryPager(_serviceManager.Object);
        await pager.LoadFirstPageAsync(TransferDirection.Receive, TestContext.Current.CancellationToken);

        Assert.False(pager.HasMore);
        var next = await pager.LoadNextPageAsync(TransferDirection.Receive, TestContext.Current.CancellationToken);

        Assert.Empty(next);
        _serviceManager.Verify(m => m.GetReceiveHistoryPageAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<TransferDirection?>()), Times.Once);
    }

    [Fact]
    public async Task LoadNextPageAsync_WhenServiceReturnsEmpty_MarksNoMore()
    {
        SetupPage(null, Page(200, 100), total: 500);
        SetupPage(101, Array.Empty<ReceiveHistoryEntity>(), total: 500);
        var pager = new HistoryPager(_serviceManager.Object);
        await pager.LoadFirstPageAsync(null, TestContext.Current.CancellationToken);

        var next = await pager.LoadNextPageAsync(null, TestContext.Current.CancellationToken);

        Assert.Empty(next);
        Assert.False(pager.HasMore);
    }

    [Fact]
    public async Task NotifyItemDeleted_UpdatesTotalAndHasMore()
    {
        SetupPage(null, Page(200, 100), total: 150);
        var pager = new HistoryPager(_serviceManager.Object);
        await pager.LoadFirstPageAsync(null, TestContext.Current.CancellationToken);

        pager.NotifyItemDeleted();

        Assert.Equal(149, pager.TotalCount);
        Assert.Equal(99, pager.LoadedCount);
        Assert.True(pager.HasMore);
    }

    [Fact]
    public async Task NotifyCleared_ResetsPagingState()
    {
        SetupPage(null, Page(200, 100), total: 250);
        var pager = new HistoryPager(_serviceManager.Object);
        await pager.LoadFirstPageAsync(null, TestContext.Current.CancellationToken);

        pager.NotifyCleared();

        Assert.Equal(0, pager.TotalCount);
        Assert.Equal(0, pager.LoadedCount);
        Assert.False(pager.HasMore);
    }

    [Fact]
    public void Constructor_RejectsInvalidPageSize_AndNullService()
    {
        Assert.Throws<ArgumentNullException>(() => new HistoryPager(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HistoryPager(_serviceManager.Object, 0));
    }

    private void SetupPage(int? beforeId, IReadOnlyList<ReceiveHistoryEntity> page, int total)
    {
        _serviceManager
            .Setup(m => m.GetReceiveHistoryPageAsync(100, beforeId, It.IsAny<TransferDirection?>()))
            .ReturnsAsync(page);
        _serviceManager
            .Setup(m => m.CountReceiveHistoryAsync(It.IsAny<TransferDirection?>()))
            .ReturnsAsync(total);
    }

    private static List<ReceiveHistoryEntity> Page(int startId, int count) =>
        Enumerable.Range(0, count)
            .Select(i => new ReceiveHistoryEntity
            {
                Id = startId - i,
                FileName = $"file-{startId - i}.txt",
                FileSize = 1,
                SavePath = "/tmp",
                PeerId = "peer"
            })
            .ToList();
}
