using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Models.Entities;
using FileShare.Core.Services;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FileShare.Mobile.ViewModels;

public partial class HistoryViewModel : ViewModelBase
{
    /// <summary>每页加载条数：配合滚动到底部续载，避免长期使用后一次渲染上万条导致卡顿。</summary>
    private const int PageSize = 100;

    private readonly IFileShareServiceManager _serviceManager;
    private readonly IAlertService _alertService;
    private readonly INavigation _navigation;
    private readonly IPermissionService _permissionService;
    private readonly ILogger<HistoryViewModel> _logger;
    private int? _lastLoadedId;
    private bool _hasMore;
    private bool _isBusy;

    private ObservableCollection<HistoryItemViewModel> _receiveHistory;
    public ObservableCollection<HistoryItemViewModel> ReceiveHistory
    {
        get { return _receiveHistory; }
        set { SetProperty(ref _receiveHistory, value); }
    }

    private int _totalCount;
    /// <summary>历史总条数（不是当前已加载条数）。</summary>
    public int TotalCount
    {
        get => _totalCount;
        private set
        {
            if (SetProperty(ref _totalCount, value))
            {
                OnPropertyChanged(nameof(TotalCountText));
            }
        }
    }

    /// <summary>历史条数文案（随界面语言变化）。</summary>
    public string TotalCountText => L.F("共 {0} 条接收记录", TotalCount);

    /// <summary>是否还有更多历史（滚动接近底部时续载）。</summary>
    public bool HasMore
    {
        get => _hasMore;
        private set => SetProperty(ref _hasMore, value);
    }

    // 初始即为加载中：历史页首次显示时先渲染加载圈（此时列表还是空的，布局很快），
    // 再由页面在首帧之后触发查询，避免「列表布局耗时把加载圈吃掉」。
    private bool _isLoading = true;
    public bool IsLoading 
    { 
        get 
        { 
            return _isLoading; 
        }
        set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(ShowInitialLoading));
                OnPropertyChanged(nameof(ShowHistoryContent));
            }
        }
    }

    private bool _isRefreshing;
    /// <summary>下拉刷新状态（仅用于 RefreshView，和首次加载的加载圈区分开）。</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        set => SetProperty(ref _isRefreshing, value);
    }

    private bool _hasLoaded;
    /// <summary>是否已完成首次加载（未完成时不显示「暂无历史记录」）。</summary>
    public bool HasLoaded
    {
        get => _hasLoaded;
        private set
        {
            if (SetProperty(ref _hasLoaded, value))
            {
                OnPropertyChanged(nameof(ShowInitialLoading));
                OnPropertyChanged(nameof(ShowHistoryContent));
            }
        }
    }

    /// <summary>首次加载中：显示加载圈而不是空状态。</summary>
    public bool ShowInitialLoading => IsLoading && !HasLoaded;

    /// <summary>首次加载期间隐藏列表，避免加载圈和列表内容同时出现。</summary>
    public bool ShowHistoryContent => !ShowInitialLoading;

    public ICommand BackCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand DeleteHistoryCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand ShowFileInfoCommand { get; }
    public ICommand DeleteSingleHistoryCommand { get; }
    public ICommand ShowOperationContextMenuCommand { get; }
    public ICommand CopyMessageCommand { get; }
    public ICommand LoadMoreCommand { get; }

    public HistoryViewModel(IFileShareServiceManager serviceManager, IAlertService alertService, INavigation navigation,IPermissionService permissionService, ILoggerFactory loggerFactory)
    {
        _serviceManager = serviceManager;
        _alertService = alertService;
        _navigation = navigation;
        _permissionService = permissionService;
        _logger = loggerFactory.CreateLogger<HistoryViewModel>();
        _receiveHistory = new ObservableCollection<HistoryItemViewModel>();

        BackCommand = new RelayCommand(Back);
        RefreshCommand = new RelayCommand(async () => await LoadHistoryAsync());
        DeleteHistoryCommand = new RelayCommand(async () => await DeleteHistoryAsync());
        OpenFileCommand = new RelayCommand<HistoryItemViewModel>(OpenFile);
        ShowFileInfoCommand = new RelayCommand<HistoryItemViewModel>(ShowFileInfo);
        DeleteSingleHistoryCommand = new RelayCommand<HistoryItemViewModel>(async (history) => await DeleteSingleHistoryAsync(history));
        ShowOperationContextMenuCommand = new RelayCommand<HistoryItemViewModel>(async (history) => await ShowOperationContextMenu(history));
        CopyMessageCommand = new RelayCommand<HistoryItemViewModel>(async (history) => await CopyMessageAsync(history));
        LoadMoreCommand = new RelayCommand(() => _ = LoadMoreAsync());
        //_ = LoadHistoryAsync();
    }

    /// <summary>首屏：取第一页 + 总条数，重置游标。</summary>
    public async Task LoadHistoryAsync()
    {
        if (_isBusy)
        {
            IsRefreshing = false;
            return;
        }

        _isBusy = true;
        IsLoading = true;
        var isFirstLoad = !HasLoaded;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var page = await _serviceManager.GetReceiveHistoryPageAsync(PageSize, null, null);
            TotalCount = await _serviceManager.CountReceiveHistoryAsync(null);

            _lastLoadedId = page.Count > 0 ? page[^1].Id : null;
            HasMore = page.Count > 0 && page.Count < TotalCount;

            // 一次性替换集合：逐条 Add 会产生 N 次集合变更通知，首次进入时明显卡顿
            ReceiveHistory = new ObservableCollection<HistoryItemViewModel>(
                page.Select(HistoryItemViewModel.FromEntity));
            _logger.LogInformation("加载历史记录成功，本页 {Count} 条，共 {Total} 条", page.Count, TotalCount);
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("加载历史记录失败: {0}", ex.Message));
            _logger.LogError(ex, "加载历史记录失败");
        }
        finally
        {
            // 首次加载强制至少显示 400ms 加载圈：本地数据库很快时也能看到反馈，
            // 避免“点进来只有空白页、圆圈完全不出现”。
            if (isFirstLoad)
            {
                var remaining = 400 - (int)stopwatch.ElapsedMilliseconds;
                if (remaining > 0)
                {
                    await Task.Delay(remaining);
                }
            }

            IsLoading = false;
            IsRefreshing = false;
            HasLoaded = true;
            _isBusy = false;
        }
    }

    /// <summary>滚动接近底部时从游标继续取下一页并追加。</summary>
    private async Task LoadMoreAsync()
    {
        if (_isBusy || IsLoading || !HasMore)
        {
            return;
        }

        _isBusy = true;
        try
        {
            var page = await _serviceManager.GetReceiveHistoryPageAsync(PageSize, _lastLoadedId, null);
            if (page.Count > 0)
            {
                foreach (var entity in page)
                {
                    ReceiveHistory.Add(HistoryItemViewModel.FromEntity(entity));
                }

                _lastLoadedId = page[^1].Id;
            }

            HasMore = ReceiveHistory.Count < TotalCount;
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("加载更多历史失败: {0}", ex.Message));
            _logger.LogError(ex, "加载更多历史失败");
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async void Back()
    {
        await _navigation.PopAsync();
    }

    private async Task DeleteHistoryAsync()
    {
        var confirmed = await _alertService.DisplayAlertAsync(
            L.Get("确认"), L.Get("确定要清空所有历史记录吗？"), L.Get("确定"), L.Get("取消"));
        if (confirmed)
        {
            try
            {
                await _serviceManager.ClearReceiveHistoryAsync();
                ReceiveHistory.Clear();
                TotalCount = 0;
                HasMore = false;
                _lastLoadedId = null;
                await _alertService.DisplayToastAsync(L.Get("历史记录已清空"));
                _logger.LogInformation("历史记录已清空");
            }
            catch (Exception ex)
            {
                await _alertService.DisplayToastAsync(L.F("清空历史记录失败: {0}", ex.Message));
                _logger.LogError(ex, "清空历史记录失败");
            }
        }
    }

    private async void OpenFile(HistoryItemViewModel? history)
    {
        if (history == null)
        {
            return;
        }
        string? fullname = history.ResolveLocalFile();
        if (fullname is null)
        {
            await _alertService.DisplayToastAsync(L.Get("文件不存在或路径无效"));
            return;
        }

        try
        {
#if ANDROID23_0_OR_GREATER
            // 检查是否是安装包文件
            if (fullname.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                // 检查是否有安装权限
                var status = await _permissionService.CheckInstallPackagePermissionAsync();
                if (!status)
                {
                    // 请求安装权限（实际上对于特殊权限，这通常不会弹出对话框，而是直接返回 Denied）
                    status = await _permissionService.RequestInstallPackagePermissionAsync();
                    if (!status)
                    {
                        // 引导用户到系统设置页面手动开启
                        await _alertService.DisplayToastAsync(L.Get("请在设置中允许安装未知应用"));

                        // 打开应用详情设置页面
                        AppInfo.Current.ShowSettingsUI();
                        return;
                    }
                }
            }
#endif

            await Launcher.OpenAsync(new OpenFileRequest
            {
                File = new ReadOnlyFile(fullname)
            });
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("打开文件失败: {0}", ex.Message));
        }
    }


    private async Task DeleteSingleHistoryAsync(HistoryItemViewModel? history)
    {
        if (history == null)
            return;
        try
        {
            await _serviceManager.DeleteSingleReceiveHistoryAsync(history.Id);
            ReceiveHistory.Remove(history);
            TotalCount = Math.Max(0, TotalCount - 1);
            HasMore = ReceiveHistory.Count < TotalCount;
            await _alertService.DisplayToastAsync(L.Get("历史记录已删除"));
            _logger.LogInformation("删除历史记录成功: {FileName}", history.FileName);
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("删除历史记录失败: {0}", ex.Message));
            _logger.LogError(ex, "删除历史记录失败: {FileName}", history.FileName);
        }
    }

    private async Task ShowOperationContextMenu(HistoryItemViewModel? history)
    {
        if (history == null)
            return;
        var openFile = L.Get("打开文件");
        var showInfo = L.Get("显示文件信息");
        var deleteRecord = L.Get("删除记录");
        string[] options = { openFile, showInfo, deleteRecord };
        string str = await _alertService.DisplayActionSheetAsync(
            L.Get("选择操作"), L.Get("取消"), null, options);
        switch (str)
        {
            case var _ when str == openFile:
                OpenFile(history);
                break;
            case var _ when str == showInfo:
                ShowFileInfo(history);
                break;
            case var _ when str == deleteRecord:
                await DeleteSingleHistoryAsync(history);
                break;
        }
    }

    /// <summary>把文本消息全文复制到系统剪贴板（消息记录没有可打开的文件）。</summary>
    private async Task CopyMessageAsync(HistoryItemViewModel? history)
    {
        if (history is null || string.IsNullOrEmpty(history.Message))
        {
            return;
        }

        try
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default
                .SetTextAsync(history.Message).ConfigureAwait(false);
            await _alertService.DisplayToastAsync(L.Get("已复制文本消息")).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "复制文本消息失败");
        }
    }

    private async void ShowFileInfo(HistoryItemViewModel? history)
    {
        if (history == null)
            return;

        StringBuilder sb = new StringBuilder();
        sb.AppendLine(L.F("文件名:\t{0}", history.FileName));
        sb.AppendLine(L.F("路径:\t{0}", history.SavePath));
        sb.AppendLine(L.F("大小:\t{0}", FormatFileSize(history.FileSize)));
        sb.AppendLine(L.F("发送者:\t{0}", history.SenderDeviceName ?? string.Empty));
        sb.AppendLine(L.F("时间:\t{0}", history.CreatedAtLocal.ToString("yyyy/MM/dd HH:mm")));
        if (history.IsMessage)
        {
            sb.AppendLine(L.F("全文:\t{0}", history.Message ?? string.Empty));
        }

        await _alertService.DisplayAlertAsync(
            L.Get("文件信息"),
            sb.ToString(),          
            L.Get("关闭"));
    }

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
}
