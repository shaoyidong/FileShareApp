using FileShare.Presentation.Services;
using CommunityToolkit.Mvvm.Input;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Services;
using FileShare.Presentation;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Input;
using FileShare.Presentation.Helpers;
using FileShare.Presentation.ViewModels;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 移动端历史页：分页 / 续载 / 筛选 / 删除等逻辑复用 <see cref="HistoryViewModelBase"/>，
/// 这里只保留下拉刷新、首屏加载圈、操作面板与 Android 文件打开等平台差异。
/// 列表直接绑定基类的扁平 <see cref="HistoryViewModelBase.HistoryItems"/>，单列布局由页面 XAML 决定。
/// </summary>
public partial class HistoryViewModel : HistoryViewModelBase
{
    private readonly IAlertService _alertService;
    private readonly INavigation _navigation;
    private readonly IPermissionService _permissionService;
    private readonly ILogger<HistoryViewModel> _logger;

    public ICommand ShowFileInfoCommand { get; }
    public ICommand ShowOperationContextMenuCommand { get; }

    public HistoryViewModel(
        IFileShareServiceManager serviceManager,
        IAlertService alertService,
        INavigation navigation,
        IPermissionService permissionService,
        IClipboardService clipboardService,
        ILoggerFactory loggerFactory)
        : base(serviceManager, alertService, CreateGoBack(navigation), clipboardService, shellService: null, autoLoad: false)
    {
        _alertService = alertService ?? throw new ArgumentNullException(nameof(alertService));
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _permissionService = permissionService ?? throw new ArgumentNullException(nameof(permissionService));
        _logger = loggerFactory.CreateLogger<HistoryViewModel>();

        // 初始即为加载中：历史页首次显示时先渲染加载圈（此时列表还是空的，布局很快），
        // 再由页面在首帧之后触发查询，避免「列表布局耗时把加载圈吃掉」。
        IsLoading = true;

        ShowFileInfoCommand = new AsyncRelayCommand<HistoryItemViewModel>(ShowFileInfo);
        ShowOperationContextMenuCommand = new AsyncRelayCommand<HistoryItemViewModel>(ShowOperationContextMenu);
    }

    private static Action CreateGoBack(INavigation navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);
        return () => _ = navigation.PopAsync();
    }

    /// <summary>首次加载强制至少显示 400ms 加载圈：本地数据库很快时也能看到反馈。</summary>
    protected override int MinimumFirstLoadMilliseconds => 400;

    /// <summary>
    /// 移动端 CollectionView 重新绑定筛选结果时布局开销较大，先显示加载态再替换集合；
    /// 数据过滤本身只有 1～3ms，这里是给用户明确的切换反馈。
    /// </summary>
    protected override int FilterSwitchLoadingDelayMilliseconds => 80;

    protected override async Task<bool> ConfirmClearHistoryAsync()
    {
        return await _alertService.ShowConfirmationAsync(
            L.Get("确认"), L.Get("确定要清空所有历史记录吗？"), MessageBoxIcon.Question, L.Get("确定"), L.Get("取消"));
    }

    protected override async Task ShowLoadHistoryErrorAsync(Exception ex, bool isLoadMore)
    {
        if (isLoadMore)
        {
            _logger.LogError(ex, "加载更多历史失败");
            await _alertService.DisplayToastAsync(L.F("加载更多历史失败: {0}", ex.Message));
        }
        else
        {
            _logger.LogError(ex, "加载历史记录失败");
            await _alertService.DisplayToastAsync(L.F("加载历史记录失败: {0}", ex.Message));
        }
    }

    protected override async Task ShowErrorAsync(string message)
    {
        _logger.LogError("{Message}", message);
        await _alertService.DisplayToastAsync(message);
    }

    protected override async Task NotifyAsync(string message)
    {
        _logger.LogInformation("{Message}", message);
        await _alertService.DisplayToastAsync(message);
    }

    protected override async Task OpenFileAsync(HistoryItemViewModel? history)
    {
        if (history == null)
        {
            return;
        }

        try
        {
#if ANDROID
            if (FileShare.Mobile.Helpers.HistoryContentUri.IsContentUri(history.FilePath))
            {
                await OpenContentUriAsync(history).ConfigureAwait(true);
                return;
            }
#endif

            string? fullname = history.ResolveLocalFile();
            if (fullname is null)
            {
                await _alertService.DisplayToastAsync(L.Get("文件不存在或路径无效"));
                return;
            }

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
            _logger.LogError(ex, "打开文件失败: {FileName}", history.FileName);
            await _alertService.DisplayToastAsync(L.F("打开文件失败: {0}", ex.Message));
        }
    }

#if ANDROID
    /// <summary>打开 MediaStore 公共目录里的接收文件（content URI 需临时授予读权限给目标应用）。</summary>
    private static async Task OpenContentUriAsync(HistoryItemViewModel history)
    {
        var uri = Android.Net.Uri.Parse(history.FilePath!);
        var extension = Path.GetExtension(history.FileName).TrimStart('.').ToLowerInvariant();
        var mimeType = Android.Webkit.MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension) ?? "*/*";
        var intent = new Android.Content.Intent(Android.Content.Intent.ActionView);
        intent.SetDataAndType(uri, mimeType);
        intent.AddFlags(Android.Content.ActivityFlags.GrantReadUriPermission);

        var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
        if (activity is null)
        {
            Android.App.Application.Context.StartActivity(intent);
        }
        else
        {
            activity.StartActivity(intent);
        }

        await Task.CompletedTask;
    }
#endif

    private async Task ShowOperationContextMenu(HistoryItemViewModel? history)
    {
        if (history == null)
            return;
        var openFile = L.Get("打开文件");
        var showInfo = L.Get("显示文件信息");
        var deleteRecord = L.Get("从历史记录中删除");
        string[] options = { openFile, showInfo, deleteRecord };
        string str = await _alertService.DisplayActionSheetAsync(
            L.Get("选择操作"), L.Get("取消"), null, options);
        switch (str)
        {
            case var _ when str == openFile:
                SafeFireAndForget.Run(() => OpenFileAsync(history));
                break;
            case var _ when str == showInfo:
                SafeFireAndForget.Run(() => ShowFileInfo(history));
                break;
            case var _ when str == deleteRecord:
                await DeleteSingleHistoryAsync(history);
                break;
        }
    }

    private async Task ShowFileInfo(HistoryItemViewModel? history)
    {
        if (history == null)
            return;

        StringBuilder sb = new StringBuilder();
        var displayPath = ResolveDisplayPath(history);
        sb.AppendLine(L.F("文件名:\t{0}", history.FileName));
        sb.AppendLine(L.F("路径:\t{0}", displayPath));
        sb.AppendLine(L.F("大小:\t{0}", FileSizeFormatter.Format(history.FileSize)));
        var peerLabel = history.Direction == TransferDirection.Send ? L.Get("接收方") : L.Get("发送者");
        sb.AppendLine(L.F("{0}:\t{1}", peerLabel, history.SenderDeviceName ?? "-"));
        sb.AppendLine(L.F("时间:\t{0}", history.CreatedAtLocal.ToString("yyyy/MM/dd HH:mm")));
        if (history.IsMessage)
        {
            sb.AppendLine(L.F("全文:\t{0}", history.Message ?? string.Empty));
        }

        await _alertService.ShowMessageAsync(
            L.Get("文件信息"),
            sb.ToString(),
            MessageBoxIcon.Information,
            L.Get("关闭"));
    }

    /// <summary>
    /// 解析文件信息里展示的路径：
    /// 接收文件用公共目录 + 实际文件名（Android 记录的是公共目录，FilePath 是 content URI）；
    /// 发送文件优先使用记录时保存的原始来源目录（选择器 URI 还原）；
    /// 旧记录没有来源目录时才反查 MediaStore。
    /// </summary>
    private static string ResolveDisplayPath(HistoryItemViewModel history)
    {
        if (history.Direction == TransferDirection.Receive && !string.IsNullOrWhiteSpace(history.SavePath))
        {
            return Path.Combine(history.SavePath, history.FileName);
        }

        if (!string.IsNullOrWhiteSpace(history.SavePath))
        {
            return Path.Combine(history.SavePath, history.FileName);
        }

#if ANDROID
        if (history.Direction == TransferDirection.Send
            && !string.IsNullOrWhiteSpace(history.FilePath)
            && history.FilePath.Contains("/cache/", StringComparison.Ordinal))
        {
            var publicPath = FileShare.Mobile.Platforms.Android.AndroidMediaStorePathResolver
                .TryResolvePublicPath(history.FileName, history.FileSize);
            if (!string.IsNullOrWhiteSpace(publicPath))
            {
                return publicPath;
            }
        }
#endif

        return string.IsNullOrWhiteSpace(history.FilePath) ? "-" : history.FilePath;
    }
}