using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Presentation.ViewModels;

namespace FileShare.Presentation.Helpers;

/// <summary>
/// 历史记录的键集分页状态机（桌面端与移动端共用）：
/// 负责游标 <c>LastLoadedId</c>、总数与「是否还有更多」的维护，界面层只负责把返回的页面并入集合。
/// </summary>
public sealed class HistoryPager
{
    /// <summary>默认每页条数：首屏只取一页，滚动到底部再续载，避免万条级记录一次拉全表。</summary>
    public const int DefaultPageSize = 100;

    private readonly IFileShareServiceManager _serviceManager;
    private readonly int _pageSize;
    private int? _lastLoadedId;
    private int _loadedCount;

    public HistoryPager(IFileShareServiceManager serviceManager, int pageSize = DefaultPageSize)
    {
        _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);

        _pageSize = pageSize;
    }

    /// <summary>当前筛选条件下的历史总条数（COUNT 查询）。</summary>
    public int TotalCount { get; private set; }

    /// <summary>是否还有更早的记录未加载。</summary>
    public bool HasMore { get; private set; }

    /// <summary>已加载的记录条数。</summary>
    public int LoadedCount => _loadedCount;

    /// <summary>首屏 / 切换筛选：取第一页与总数，重置游标。</summary>
    public async Task<IReadOnlyList<HistoryItemViewModel>> LoadFirstPageAsync(
        TransferDirection? direction,
        CancellationToken cancellationToken = default)
    {
        var page = await _serviceManager.GetReceiveHistoryPageAsync(_pageSize, null, direction).ConfigureAwait(false);
        TotalCount = await _serviceManager.CountReceiveHistoryAsync(direction).ConfigureAwait(false);

        _lastLoadedId = page.Count > 0 ? page[^1].Id : null;
        _loadedCount = page.Count;
        HasMore = page.Count > 0 && page.Count < TotalCount;

        return page.Select(HistoryItemViewModel.FromEntity).ToList();
    }

    /// <summary>续载：从游标继续取下一页。没有更多数据或结果为空时返回空列表。</summary>
    public async Task<IReadOnlyList<HistoryItemViewModel>> LoadNextPageAsync(
        TransferDirection? direction,
        CancellationToken cancellationToken = default)
    {
        if (!HasMore)
        {
            return Array.Empty<HistoryItemViewModel>();
        }

        var page = await _serviceManager.GetReceiveHistoryPageAsync(_pageSize, _lastLoadedId, direction).ConfigureAwait(false);
        if (page.Count == 0)
        {
            HasMore = false;
            return Array.Empty<HistoryItemViewModel>();
        }

        _lastLoadedId = page[^1].Id;
        _loadedCount += page.Count;
        HasMore = _loadedCount < TotalCount;

        return page.Select(HistoryItemViewModel.FromEntity).ToList();
    }

    /// <summary>删除一条已加载记录后同步总数与「还有更多」。</summary>
    public void NotifyItemDeleted()
    {
        if (TotalCount > 0)
        {
            TotalCount--;
        }

        if (_loadedCount > 0)
        {
            _loadedCount--;
        }

        HasMore = _loadedCount < TotalCount;
    }

    /// <summary>清空历史后重置分页状态。</summary>
    public void NotifyCleared()
    {
        _lastLoadedId = null;
        _loadedCount = 0;
        TotalCount = 0;
        HasMore = false;
    }
}
