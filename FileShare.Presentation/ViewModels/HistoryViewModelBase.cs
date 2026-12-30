using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.Services;
using Shyd.Prism.Localization;
using Shyd.Prism.Mvvm;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FileShare.Presentation.ViewModels;

/// <summary>
/// 历史记录页共享 ViewModel：分页游标、首屏 / 续载、筛选、清空与删除等逻辑集中在这里。
/// 只暴露扁平的 <see cref="HistoryItems"/> 记录集合，不关心单列还是双列布局；
/// 列的拆分、卡片模板与虚拟化由各端 View 自行决定。
/// </summary>
public abstract partial class HistoryViewModelBase : ViewModelBase
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly HistoryPager _historyPager;
    private readonly IMessageBoxService _messageBoxService;
    private readonly IClipboardService _clipboardService;
    private readonly IShellService _shellService;
    private readonly Action _goBack;

    /// <summary>串行化首屏 / 续载 / 筛选切换对分页状态机的访问（列表滚动会高频触发 LoadMore）。</summary>
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    /// <summary>每次首屏加载（筛选切换 / 清空后重载）递增；过期请求的结果直接丢弃。</summary>
    private int _loadVersion;

    /// <summary>续载去重标记（首屏加载不使用它，允许抢占正在进行的续载）。</summary>
    private bool _isLoadingMore;

    /// <summary>
    /// 「全部」记录已完整加载（总数小于一页）时缓存全量列表：
    /// 切换接收 / 发送筛选可直接在内存过滤，不再反复查询数据库。
    /// </summary>
    private List<HistoryItemViewModel>? _fullAllCache;

    /// <summary>当前列表是否由 <see cref="_fullAllCache"/> 过滤得到（删除时按内存集合更新，不碰分页器）。</summary>
    private bool _usingFullCache;

    private int _totalCount;

    /// <summary>
    /// 当前筛选下已加载的扁平历史记录（新的在前）。首屏 / 刷新时整体替换集合，
    /// 续载追加、删除单条或清空时直接修改该集合；各端 View 据此自行决定单列或双列布局。
    /// </summary>
    [ObservableProperty]
    public partial ObservableCollection<HistoryItemViewModel> HistoryItems { get; set; } = new BulkObservableCollection<HistoryItemViewModel>();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowInitialLoading));
        OnPropertyChanged(nameof(ShowHistoryContent));
    }

    [ObservableProperty]
    public partial string FilterText { get; set; } = Loc.Get("全部");

    /// <summary>是否还有未加载的更早记录。</summary>
    [ObservableProperty]
    public partial bool HasMore { get; set; }

    /// <summary>下拉刷新状态（移动端 RefreshView 使用）。</summary>
    [ObservableProperty]
    public partial bool IsRefreshing { get; set; }

    [ObservableProperty]
    public partial bool HasLoaded { get; set; }

    partial void OnHasLoadedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowInitialLoading));
        OnPropertyChanged(nameof(ShowHistoryContent));
    }

    /// <summary>首次加载中：显示加载圈而不是空状态。</summary>
    public bool ShowInitialLoading => IsLoading && !HasLoaded;

    /// <summary>首次加载期间隐藏列表，避免加载圈和列表内容同时出现。</summary>
    public bool ShowHistoryContent => !ShowInitialLoading;

    /// <summary>当前筛选条件下的历史总条数（不是当前已加载条数）。</summary>
    public int TotalCount
    {
        get => _totalCount;
        private set
        {
            if (SetProperty(ref _totalCount, value))
            {
                OnPropertyChanged(nameof(TotalCountText));
                OnPropertyChanged(nameof(HistoryCountText));
            }
        }
    }

    /// <summary>三端统一的条数文案（只显示总条数，不区分已加载）。</summary>
    public string TotalCountText => Loc.F("共 {0} 条", TotalCount);

    /// <summary>保留给桌面端原有绑定使用，内容与 <see cref="TotalCountText"/> 一致。</summary>
    public string HistoryCountText => TotalCountText;

    /// <summary>当前筛选状态（移动端筛选按钮可选高亮用）。</summary>
    public bool IsAllFilter => DirectionFilter is null;

    public bool IsReceivedFilter => DirectionFilter == TransferDirection.Receive;

    public bool IsSentFilter => DirectionFilter == TransferDirection.Send;

    public ICommand BackCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand DeleteHistoryCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand ShowInFileManagerCommand { get; }
    public ICommand DeleteSingleHistoryCommand { get; }
    public ICommand CopyMessageCommand { get; }
    public ICommand ShowAllCommand { get; }
    public ICommand ShowReceivedCommand { get; }
    public ICommand ShowSentCommand { get; }
    public ICommand LoadMoreCommand { get; }

    /// <summary>当前筛选：null = 全部，Receive = 接收，Send = 发送。</summary>
    public TransferDirection? DirectionFilter { get; private set; }

    /// <summary>首次加载时强制至少显示加载圈的时长；桌面端为 0。</summary>
    protected virtual int MinimumFirstLoadMilliseconds => 0;

    /// <summary>
    /// 命中全量缓存切换筛选时，先显示加载态并等待 UI 渲染一帧再替换集合的等待时长；桌面端为 0。
    /// </summary>
    protected virtual int FilterSwitchLoadingDelayMilliseconds => 0;

    protected HistoryViewModelBase(
        IFileShareServiceManager serviceManager,
        IMessageBoxService messageBoxService,
        Action goBack,
        IClipboardService clipboardService,
        IShellService? shellService = null,
        bool autoLoad = true)
    {
        _serviceManager = serviceManager ?? throw new ArgumentNullException(nameof(serviceManager));
        _historyPager = new HistoryPager(_serviceManager);
        _messageBoxService = messageBoxService ?? throw new ArgumentNullException(nameof(messageBoxService));
        _goBack = goBack ?? throw new ArgumentNullException(nameof(goBack));
        _clipboardService = clipboardService ?? throw new ArgumentNullException(nameof(clipboardService));
        _shellService = shellService ?? NullShellService.Instance;

        BackCommand = new RelayCommand(Back);
        RefreshCommand = new AsyncRelayCommand(LoadHistoryAsync);
        DeleteHistoryCommand = new AsyncRelayCommand(DeleteHistoryAsync);
        OpenFileCommand = new AsyncRelayCommand<HistoryItemViewModel>(OpenFileAsync);
        ShowInFileManagerCommand = new RelayCommand<HistoryItemViewModel>(ShowInFileManager);
        DeleteSingleHistoryCommand = new AsyncRelayCommand<HistoryItemViewModel>(DeleteSingleHistoryAsync);
        CopyMessageCommand = new AsyncRelayCommand<HistoryItemViewModel>(CopyMessageAsync);
        ShowAllCommand = new AsyncRelayCommand(() => ApplyFilterAsync(null, Loc.Get("全部")));
        ShowReceivedCommand = new AsyncRelayCommand(() => ApplyFilterAsync(TransferDirection.Receive, Loc.Get("仅接收")));
        ShowSentCommand = new AsyncRelayCommand(() => ApplyFilterAsync(TransferDirection.Send, Loc.Get("仅发送")));
        LoadMoreCommand = new AsyncRelayCommand(LoadMoreAsync);

        if (autoLoad)
        {
            _ = LoadHistoryAsync();
        }
    }

    /// <summary>切换筛选条件：同一筛选重复点击直接忽略；全量已缓存时内存过滤，否则查询数据库。</summary>
    private Task ApplyFilterAsync(TransferDirection? direction, string filterText)
    {
        if (DirectionFilter == direction)
        {
            FilterText = filterText;
            return Task.CompletedTask;
        }

        DirectionFilter = direction;
        FilterText = filterText;
        NotifyFilterChanged();

        return _fullAllCache is not null
            ? ApplyCachedFilterAsync(direction)
            : LoadHistoryAsync();
    }

    private void NotifyFilterChanged()
    {
        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsReceivedFilter));
        OnPropertyChanged(nameof(IsSentFilter));
    }

    /// <summary>全量历史已完整加载时，直接从内存按方向过滤，避免筛选切换再查数据库。</summary>
    private async Task ApplyCachedFilterAsync(TransferDirection? direction)
    {
        var version = Interlocked.Increment(ref _loadVersion);
        var delay = FilterSwitchLoadingDelayMilliseconds;
        if (delay > 0)
        {
            IsLoading = true;
            await Task.Delay(delay);
            if (version != _loadVersion)
            {
                return;
            }
        }

        var filtered = direction is null
            ? _fullAllCache!.ToList()
            : _fullAllCache!.Where(item => item.Direction == direction).ToList();

        _usingFullCache = true;
        ReplaceHistoryItems(filtered);
        TotalCount = filtered.Count;
        HasMore = false;
        IsRefreshing = false;
        HasLoaded = true;
        IsLoading = false;
    }

    private void ReplaceHistoryItems(IReadOnlyList<HistoryItemViewModel> items)
    {
        if (HistoryItems is BulkObservableCollection<HistoryItemViewModel> bulk)
        {
            bulk.ReplaceAll(items);
            return;
        }

        HistoryItems.Clear();
        foreach (var item in items)
        {
            HistoryItems.Add(item);
        }
    }

    private void Back() => _goBack();

    /// <summary>首屏 / 刷新：取第一页 + 总条数，重置游标。新请求会让仍在途的旧请求结果作废。</summary>
    public async Task LoadHistoryAsync()
    {
        var version = Interlocked.Increment(ref _loadVersion);
        _fullAllCache = null;
        _usingFullCache = false;
        IsLoading = true;
        var isFirstLoad = !HasLoaded;
        var stopwatch = isFirstLoad ? System.Diagnostics.Stopwatch.StartNew() : null;

        await _loadGate.WaitAsync();
        try
        {
            if (version != _loadVersion)
            {
                return;
            }

            var items = await _historyPager.LoadFirstPageAsync(DirectionFilter);
            if (version != _loadVersion)
            {
                // 期间用户又点了其它筛选 / 刷新：丢弃这次的结果，由新请求负责刷新界面
                return;
            }

            // 首屏整体替换集合：只发一次 Reset 通知，避免逐条 Add 触发 N 次列表刷新；
        // 同时复用同一个集合实例，移动端筛选切换不会重建 CollectionView 适配器。
        ReplaceHistoryItems(items);
        SyncPagerState();
            if (DirectionFilter is null && !HasMore)
            {
                _fullAllCache = items.ToList();
            }
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                await ShowLoadHistoryErrorAsync(ex, isLoadMore: false);
            }
        }
        finally
        {
            _loadGate.Release();

            if (version == _loadVersion)
            {
                if (isFirstLoad && MinimumFirstLoadMilliseconds > 0 && stopwatch is not null)
                {
                    var remaining = MinimumFirstLoadMilliseconds - (int)stopwatch.ElapsedMilliseconds;
                    if (remaining > 0)
                    {
                        await Task.Delay(remaining);
                    }
                }

                if (version == _loadVersion)
                {
                    IsLoading = false;
                    IsRefreshing = false;
                    HasLoaded = true;
                }
            }
        }
    }

    /// <summary>续载：从游标继续取下一页并追加到列表（滚动接近底部时由视图触发）。</summary>
    private async Task LoadMoreAsync()
    {
        if (_isLoadingMore || IsLoading || !HasMore)
        {
            return;
        }

        var version = _loadVersion;
        _isLoadingMore = true;
        await _loadGate.WaitAsync();
        try
        {
            if (version != _loadVersion)
            {
                return;
            }

            var items = await _historyPager.LoadNextPageAsync(DirectionFilter);
            if (version != _loadVersion)
            {
                return;
            }

            foreach (var item in items)
            {
                HistoryItems.Add(item);
            }

            SyncPagerState();
            if (DirectionFilter is null && !HasMore)
            {
                _fullAllCache = HistoryItems.ToList();
            }
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                await ShowLoadHistoryErrorAsync(ex, isLoadMore: true);
            }
        }
        finally
        {
            _isLoadingMore = false;
            _loadGate.Release();
        }
    }

    /// <summary>把分页状态同步到可绑定属性。</summary>
    private void SyncPagerState()
    {
        HasMore = _historyPager.HasMore;
        TotalCount = _historyPager.TotalCount;
        OnPropertyChanged(nameof(HistoryCountText));
    }

    private async Task DeleteHistoryAsync()
    {
        var confirmed = await ConfirmClearHistoryAsync();
        if (!confirmed)
        {
            return;
        }

        try
        {
            // 让仍在途的首屏 / 续载结果作废，避免清空后被旧数据回填
            Interlocked.Increment(ref _loadVersion);
            await _serviceManager.ClearReceiveHistoryAsync();
            _fullAllCache = null;
            _usingFullCache = false;
            HistoryItems.Clear();
            _historyPager.NotifyCleared();
            SyncPagerState();
            IsLoading = false;
            IsRefreshing = false;
            await NotifyAsync(Loc.Get("历史记录已清空"));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.F("清空历史记录失败: {0}", ex.Message));
        }
    }

    /// <summary>清空全部历史前的确认；桌面默认使用共享消息框，移动端覆盖为带自定义按钮文案的确认框。</summary>
    protected virtual Task<bool> ConfirmClearHistoryAsync() =>
        _messageBoxService.ShowConfirmationAsync(Loc.Get("确认"), Loc.Get("确定要清空所有历史记录吗？"));

    /// <summary>加载失败提示；桌面默认弹错误框，移动端覆盖为 Toast + 日志。</summary>
    protected virtual Task ShowLoadHistoryErrorAsync(Exception ex, bool isLoadMore) =>
        _messageBoxService.ShowMessageAsync(
            Loc.Get("错误"),
            Loc.F("加载历史记录失败: {0}", ex.Message),
            MessageBoxIcon.Error);

    /// <summary>通用错误提示；桌面默认弹错误框，移动端覆盖为 Toast + 日志。</summary>
    protected virtual Task ShowErrorAsync(string message) =>
        _messageBoxService.ShowMessageAsync(Loc.Get("错误"), message, MessageBoxIcon.Error);

    /// <summary>操作成功提示；桌面默认不提示，移动端覆盖为 Toast。</summary>
    protected virtual Task NotifyAsync(string message) => Task.CompletedTask;

    /// <summary>把文本消息全文复制到系统剪贴板（消息记录没有可打开的文件）。</summary>
    private async Task CopyMessageAsync(HistoryItemViewModel? history)
    {
        if (history is null || string.IsNullOrEmpty(history.Message))
        {
            return;
        }

        try
        {
            if (!await _clipboardService.SetTextAsync(history.Message))
            {
                return;
            }

            await NotifyAsync(Loc.Get("已复制文本消息"));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.F("复制失败: {0}", ex.Message));
        }
    }

    /// <summary>打开历史记录对应的文件；桌面默认交给系统外壳，移动端覆盖为 Launcher / content URI / APK 逻辑。</summary>
    protected virtual async Task OpenFileAsync(HistoryItemViewModel? history)
    {
        if (history == null)
        {
            return;
        }

        var fullname = history.ResolveLocalFile();
        if (fullname is null)
        {
            await _messageBoxService.ShowMessageAsync(
                Loc.Get("无法打开"),
                history.IsSuccess
                    ? Loc.Get("找不到该文件（可能已被移动或删除）。")
                    : Loc.F("这条记录的状态是「{0}」，没有生成文件。{1}{2}", history.StatusText, Environment.NewLine, history.ErrorMessage));
            return;
        }

        try
        {
            _shellService.OpenFile(fullname);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.F("打开文件失败: {0}", ex.Message));
        }
    }

    private void ShowInFileManager(HistoryItemViewModel? history)
    {
        if (history == null)
        {
            return;
        }

        var fullname = history.ResolveLocalFile();
        if (fullname is null)
        {
            _ = _messageBoxService.ShowMessageAsync(
                Loc.Get("无法定位"),
                history.IsSuccess
                    ? Loc.Get("找不到该文件（可能已被移动或删除）。")
                    : Loc.F("这条记录的状态是「{0}」，没有生成文件。", history.StatusText));
            return;
        }

        try
        {
            _shellService.RevealInFileManager(fullname);
        }
        catch (Exception ex)
        {
            _ = ShowErrorAsync(Loc.F("打开文件管理器失败: {0}", ex.Message));
        }
    }

    protected async Task DeleteSingleHistoryAsync(HistoryItemViewModel? history)
    {
        if (history == null)
        {
            return;
        }

        try
        {
            await _serviceManager.DeleteSingleReceiveHistoryAsync(history.Id);
            if (_usingFullCache && _fullAllCache is not null)
            {
                // 当前列表来自全量缓存的内存筛选：同步移除缓存项并直接更新计数。
                _fullAllCache.RemoveAll(item => item.Id == history.Id);
                HistoryItems.Remove(history);
                TotalCount = Math.Max(0, TotalCount - 1);
                HasMore = false;
            }
            else
            {
                HistoryItems.Remove(history);
                _historyPager.NotifyItemDeleted();
                SyncPagerState();
                _fullAllCache?.RemoveAll(item => item.Id == history.Id);
            }

            await NotifyAsync(Loc.Get("历史记录已删除"));
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.F("删除历史记录失败: {0}", ex.Message));
        }
    }
}