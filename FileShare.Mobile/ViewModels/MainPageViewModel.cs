using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Common;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Messages;
using FileShare.Mobile.Services;
using FileShare.Presentation;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Storage;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;

using DeviceInfo = FileShare.Core.Models.DeviceInfo;
using DeviceType = FileShare.Core.Models.DeviceType;

namespace FileShare.Mobile.ViewModels;

/// <summary>
/// 首页视图模型（外壳/协调者）：本机信息卡、状态文本、导航与服务生命周期；
/// 设备发现、发送、传输列表分别委托给
/// <see cref="DeviceListViewModel"/>、<see cref="SendViewModel"/>、<see cref="TransferListViewModel"/>。
/// </summary>
public partial class MainPageViewModel : ViewModelBase, IMobileShellContext
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly SynchronizationContext _uiContext;
    private readonly IAlertService _alertService;
    private readonly string _localDeviceId;
    private readonly IFileTransferForegroundService _foregroundService;
    private readonly IAppManagementService _appManagementService;
    private readonly ILogger<MainPageViewModel> _logger;
    private readonly FileShare.LocalSend.ILocalSendInteropHost? _localSendHost;
    private readonly IPermissionService? _permissionService;
    private readonly ExternalShareCoordinator? _shareCoordinator;
    private PendingShare? _pendingShare;

    private const string StorageAccessPromptKey = "storage_access_prompted_v1";
    private bool _storageAccessPrompted;

    private string _statusMessage = L.Get("准备就绪");
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>本机设备名（首页顶部状态卡）。</summary>
    public string LocalDeviceName { get; }

    /// <summary>本机设备类型文案。</summary>
    public string LocalDeviceTypeText { get; }

    /// <summary>本机设备类型对应的 Fluent 图标字形。</summary>
    public string LocalDeviceTypeGlyph { get; }

    /// <summary>本机 IP 地址。</summary>
    public string LocalIpAddress { get; }

    /// <summary>设备列表（设备发现 / 手动直连 / 网段扫描）。</summary>
    public DeviceListViewModel DeviceList { get; }

    /// <summary>发送能力（文件 / 媒体 / 文件夹 / 文本）。</summary>
    public SendViewModel Sender { get; }

    /// <summary>传输列表（接收 / 取消 / 移除 / LocalSend 同步）。</summary>
    public TransferListViewModel TransferList { get; }

    public ICommand NavigateToAppListCommand { get; }

    public MainPageViewModel(IFileShareServiceManager fileShareServiceManager
        , IFileTransferForegroundService fileTransferService
        , IAlertService alertService
        , IPickerService filePickerService
        , IAppSettingsService settingsService
        , IAppManagementService appManagementService
        , ILoggerFactory loggerFactory
        , FileShare.LocalSend.ILocalSendInteropHost? localSendHost = null
        , IPermissionService? permissionService = null
        , ExternalShareCoordinator? shareCoordinator = null)
    {
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _serviceManager = fileShareServiceManager;
        _foregroundService = fileTransferService;
        _alertService = alertService;
        _appManagementService = appManagementService;
        _logger = loggerFactory.CreateLogger<MainPageViewModel>();
        _localSendHost = localSendHost;
        _permissionService = permissionService;
        _shareCoordinator = shareCoordinator;

        // 系统「分享 / 打开方式」传入的内容：显示待发送卡片，点设备卡片直接发送
        if (_shareCoordinator is not null)
        {
            _shareCoordinator.Changed += OnPendingShareChanged;
        }
        RefreshPendingShare();

        // 保存本地设备信息
        var localDevice = _serviceManager.GetLocalDeviceInfo();
        _localDeviceId = localDevice.DeviceId;
        LocalDeviceName = string.IsNullOrWhiteSpace(localDevice.DeviceName) ? L.Get("本机") : localDevice.DeviceName;
        LocalIpAddress = string.IsNullOrWhiteSpace(localDevice.IpAddress) ? L.Get("未连接网络") : localDevice.IpAddress;
        LocalDeviceTypeText = localDevice.DeviceType switch
        {
            DeviceType.Mobile => L.Get("手机"),
            DeviceType.Tablet => L.Get("平板"),
            DeviceType.Desktop => L.Get("电脑"),
            _ => L.Get("设备")
        };
        LocalDeviceTypeGlyph = localDevice.DeviceType switch
        {
            DeviceType.Mobile => FluentUI.phone_24_regular,
            DeviceType.Tablet => FluentUI.tablet_24_regular,
            DeviceType.Desktop => FluentUI.desktop_24_regular,
            _ => FluentUI.laptop_multiple_24_regular
        };

        DeviceList = new DeviceListViewModel(
            _serviceManager, settingsService, localSendHost, this, _localDeviceId,
            loggerFactory.CreateLogger<DeviceListViewModel>());
        TransferList = new TransferListViewModel(
            _serviceManager, alertService, fileTransferService, settingsService, DeviceList, this, _localDeviceId,
            loggerFactory.CreateLogger<TransferListViewModel>(), _localSendHost);
        Sender = new SendViewModel(
            _serviceManager, alertService, fileTransferService, filePickerService, localSendHost, DeviceList, TransferList, this,
            loggerFactory.CreateLogger<SendViewModel>());


        // TLS/TOFU：首次信任静默记录；证书指纹变化必须提示用户（否则连接会莫名其妙失败）
        _serviceManager.OnFirstUseTrusted += OnFirstUseTrusted;
        _serviceManager.OnFingerprintMismatch += OnFingerprintMismatch;

        // 订阅 WeakReferenceMessenger 消息，接收从 AppListPage 返回的 APK 路径。
        // static 处理器 + this 作为 recipient：消息总线只弱引用本对象，处理器不捕获 this。
        WeakReferenceMessenger.Default.Register<AppSelectedMessage>(
            this,
            static (recipient, message) => SafeFireAndForget.Run(
                () => ((MainPageViewModel)recipient).HandleAppSelected(message.Value)));

        NavigateToAppListCommand = new AsyncRelayCommand(NavigateToAppList);

        // 启动服务
        _ = InitializeAsync();
    }

    /// <summary>
    /// 点击设备卡片：移动端用底部操作面板选择要发送的内容，代替桌面端的「先选中再点按钮」。
    /// </summary>
    public async Task ShowDeviceActionsAsync(DeviceInfo? device)
    {
        if (device is null)
        {
            return;
        }

        DeviceList.SelectedDevice = device;

        // 先文件后设备：系统分享 / 打开方式已带入选定内容时，点设备直接发送，不再弹出内容类型菜单
        var pendingShare = _shareCoordinator?.Take();
        if (pendingShare is not null)
        {
            await SendPendingShareAsync(device, pendingShare);
            return;
        }

        StatusMessage = L.F("已选择: {0}", device.DeviceName);

        var sendFiles = L.Get("发送文件");
        var sendMedia = L.Get("发送照片 / 视频");
        var sendFolder = L.Get("发送文件夹");
        var sendText = L.Get("发送文本");
        var sendClipboard = L.Get("发送剪贴板");
        var sendApp = L.Get("发送已安装应用");

        var options = new List<string> { sendFiles, sendMedia, sendFolder, sendText, sendClipboard };
#if ANDROID
        options.Add(sendApp);
#endif

        var choice = await _alertService.DisplayActionSheetAsync(
            device.DeviceName,
            L.Get("取消"),
            null,
            options.ToArray());

        switch (choice)
        {
            case var _ when choice == sendFiles:
                await Sender.SendMultipleFilesAsync();
                break;
            case var _ when choice == sendMedia:
                await Sender.SendMediaAsync();
                break;
            case var _ when choice == sendFolder:
                await Sender.SendFolderAsync();
                break;
            case var _ when choice == sendText:
                await Sender.SendTextAsync();
                break;
            case var _ when choice == sendClipboard:
                var clipboardText = await Clipboard.Default.GetTextAsync();
                if (string.IsNullOrWhiteSpace(clipboardText))
                {
                    await _alertService.DisplayToastAsync(L.Get("剪贴板为空"));
                    break;
                }

                await Sender.SendTextAsync(clipboardText);
                break;
#if ANDROID
            case var _ when choice == sendApp:
                await NavigateToAppList();
                break;
#endif
        }
    }

    /// <summary>
    /// 进入首页后检查 Android 11+「所有文件访问权限」：未开启时提示一次并可直接跳到系统设置页。
    /// 未开启不影响接收（文件回退到应用专属目录），因此用户选择「暂不」后不再重复打扰，
    /// 之后仍可在设置页的「存储权限」中开启。
    /// </summary>
    public async Task EnsureStorageAccessAsync()
    {
        if (_storageAccessPrompted || _permissionService is null || !_permissionService.SupportsAllFilesAccess)
        {
            return;
        }

        _storageAccessPrompted = true;
        if (_permissionService.IsAllFilesAccessGranted || HasPromptedStorageAccess())
        {
            return;
        }

        try
        {
            var goSettings = await _alertService.DisplayAlertAsync(
                L.Get("开启「所有文件访问权限」"),
                L.Get("开启后，接收到的照片、视频和文件会直接保存到相册、下载等公共目录，方便在文件管理器中查看。\n\n未开启时，文件会保存到应用专属目录（应用卸载时会一并删除）。"),
                L.Get("去开启"),
                L.Get("暂不"));

            MarkStorageAccessPrompted();

            if (!goSettings)
            {
                await _alertService.DisplayToastAsync(L.Get("可随时在「设置 - 存储权限」中开启"));
                return;
            }

            var granted = await _permissionService.RequestAllFilesAccessAsync();
            await _alertService.DisplayToastAsync(granted
                ? L.Get("已开启所有文件访问权限，接收的文件会保存到公共目录")
                : L.Get("尚未开启，接收的文件将保存到应用专属目录"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            _logger.LogWarning(ex, "引导开启所有文件访问权限失败");
        }
    }

    private static bool HasPromptedStorageAccess()
    {
        try
        {
            return Preferences.Default.Get(StorageAccessPromptKey, false);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    private static void MarkStorageAccessPrompted()
    {
        try
        {
            Preferences.Default.Set(StorageAccessPromptKey, true);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            // 偏好存储不可用时仅本次会话不重复提示
        }
    }

    /// <summary>是否存在系统分享 / 打开方式传入的待发送内容（首页显示待发送卡片）。</summary>
    public bool HasPendingShare => _pendingShare is not null;

    /// <summary>待发送卡片标题（文件数量 / 文本）。</summary>
    public string PendingShareHeader => _pendingShare switch
    {
        null => string.Empty,
        { HasFiles: true } share => L.F("待发送 {0} 个文件", share.Files.Count),
        _ => L.Get("待发送文本")
    };

    /// <summary>待发送卡片摘要（文件名列表 / 文本预览）。</summary>
    public string PendingShareSummary
    {
        get
        {
            var share = _pendingShare;
            if (share is null)
            {
                return string.Empty;
            }

            if (share.HasFiles)
            {
                var names = share.Files.Select(file => file.DisplayName).ToList();
                var shown = string.Join(L.Get("、"), names.Take(3));
                return names.Count > 3 ? shown + L.F(" 等共 {0} 个文件", names.Count) : shown;
            }

            var text = (share.Text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return text.Length > 80 ? text[..80] + "…" : text;
        }
    }

    /// <summary>取消当前待发送内容（清理缓存并隐藏卡片）。</summary>
    [RelayCommand]
    private void CancelPendingShare() => _shareCoordinator?.Clear();

    private void OnPendingShareChanged() => RunOnUiThread(() =>
    {
        RefreshPendingShare();
        if (_pendingShare is not null)
        {
            // 从设置页等其它标签页分享 / 打开方式回到本应用时，自动切到设备页展示待发送卡片
            SafeFireAndForget.Run(NavigateToMainTabAsync);
        }
    });

    private async Task NavigateToMainTabAsync()
    {
        try
        {
            if (Shell.Current is not null)
            {
                await Shell.Current.GoToAsync("//MainPage");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _logger.LogDebug(ex, "切换到设备页展示待发送内容失败");
        }
    }

    private void RefreshPendingShare()
    {
        _pendingShare = _shareCoordinator?.Current;
        OnPropertyChanged(nameof(HasPendingShare));
        OnPropertyChanged(nameof(PendingShareHeader));
        OnPropertyChanged(nameof(PendingShareSummary));
    }

    private async Task SendPendingShareAsync(DeviceInfo device, PendingShare pending)
    {
        StatusMessage = L.F("正在发送到 {0}...", device.DeviceName);
        try
        {
            await Sender.SendExternalShareAsync(device, pending).ConfigureAwait(false);
        }
        finally
        {
            ExternalShareCoordinator.DeleteCache(pending);
            RunOnUiThread(RefreshPendingShare);
        }
    }

    private async Task InitializeAsync()
    {
        try
        {
            await _serviceManager.StartServicesAsync();

            // LocalSend 互通（按设置开关启动）：失败不影响自有协议的收发文
            try
            {
                _localSendHost?.Apply();

                // 设备可能先于 LocalSend 服务被发现，启动后补一次探测
                if (_localSendHost?.IsRunning == true)
                {
                    DeviceList.ProbeKnownDevices();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "启动 LocalSend 互通失败");
            }

            StatusMessage = L.Get("准备就绪");
            _logger.LogInformation("服务启动成功");
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("启动服务失败: {0}", ex.Message);
            _logger.LogError(ex, "启动服务失败");
        }
    }

    private void OnFirstUseTrusted(string peerId, string fingerprint)
    {
        _logger.LogInformation("已记录新设备的证书指纹: {Peer} {Fingerprint}", peerId, fingerprint);
    }

    private void OnFingerprintMismatch(string peerId, string knownFingerprint, string presentedFingerprint)
    {
        _logger.LogWarning(
            "证书指纹不一致（疑似中间人），已拒绝: {Peer} 已知={Known} 本次={Presented}",
            peerId, knownFingerprint, presentedFingerprint);

        _ = _alertService.DisplayAlertAsync(
            L.Get("安全警告"),
            L.F("设备 {0} 的证书指纹与之前记录的不一致，连接已被拒绝。\n\n如果确认对方重装过系统，可在「设置 → 清除信任记录」后重试。", peerId),
            L.Get("知道了"));
    }

    private async Task HandleAppSelected(string apkPath)
    {
        var selectedDevice = DeviceList.SelectedDevice;
        if (selectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            if (!string.IsNullOrEmpty(apkPath))
            {
                // 启动前台服务
                await _foregroundService.StartServiceAsync().ConfigureAwait(false);

                // 更新状态消息
                RunOnUiThread(() =>
                {
                    StatusMessage = L.F("正在发送应用: {0}", Path.GetFileName(apkPath));
                });

                // 执行发送流程
                await _serviceManager.SendFileAsync(apkPath, selectedDevice).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("错误, 发送应用失败: {0}", ex.Message));
            _logger.LogError(ex, "发送应用失败: {ApkPath}", apkPath);
        }
        finally
        {
            TransferList.StopForegroundServiceIfNoTasksRunning();
        }
    }

    private async Task NavigateToAppList()
    {
        if (DeviceList.SelectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            // 导航到AppListPage
            await Shell.Current.GoToAsync("/AppListPage");
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("错误, 导航到应用列表页面失败: {0}", ex.Message));
            _logger.LogError(ex, "导航到应用列表页面失败");
        }
    }

    /// <summary>把操作投递到 UI 线程执行（异步，不阻塞调用线程）。</summary>
    public void RunOnUiThread(Action action)
    {
        if (SynchronizationContext.Current == _uiContext)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "在 UI 线程执行操作失败");
            }

            return;
        }

        _uiContext.Post(_ =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "在 UI 线程执行操作失败");
            }
        }, null);
    }

    /// <summary>
    /// 把异步操作投递到 UI 线程执行；异常在这里被观察并记录，避免 async void 式的未观察异常。
    /// </summary>
    public void RunOnUiThread(Func<Task> action) =>
        RunOnUiThread(() => SafeFireAndForget.Run(
            action,
            ex => _logger.LogWarning(ex, "在 UI 线程执行异步操作失败")));

    public void Dispose()
    {
        WeakReferenceMessenger.Default.Unregister<AppSelectedMessage>(this);
        TransferList.Dispose();
        DeviceList.Dispose();

        _serviceManager.OnFirstUseTrusted -= OnFirstUseTrusted;
        _serviceManager.OnFingerprintMismatch -= OnFingerprintMismatch;
        _serviceManager.Dispose();

        // 停止文件传输服务
        _foregroundService?.StopService();
    }
}
