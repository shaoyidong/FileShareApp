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
        , FileShare.LocalSend.ILocalSendInteropHost? localSendHost = null)
    {
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _serviceManager = fileShareServiceManager;
        _foregroundService = fileTransferService;
        _alertService = alertService;
        _appManagementService = appManagementService;
        _logger = loggerFactory.CreateLogger<MainPageViewModel>();
        _localSendHost = localSendHost;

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
            loggerFactory.CreateLogger<TransferListViewModel>());
        Sender = new SendViewModel(
            _serviceManager, alertService, fileTransferService, filePickerService, localSendHost, DeviceList, TransferList, this,
            loggerFactory.CreateLogger<SendViewModel>());

        DeviceList.PropertyChanged += (_, e) => OnPropertyChanged(e.PropertyName);
        Sender.PropertyChanged += (_, e) => OnPropertyChanged(e.PropertyName);
        TransferList.PropertyChanged += (_, e) => OnPropertyChanged(e.PropertyName);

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

    #region 子视图模型转发（XAML / 测试仍以 MainPageViewModel 为入口）

    public ObservableCollection<DeviceInfo> Devices => DeviceList.Devices;

    public DeviceInfo? SelectedDevice
    {
        get => DeviceList.SelectedDevice;
        set => DeviceList.SelectedDevice = value;
    }

    public bool IsDeviceSelected => DeviceList.IsDeviceSelected;

    public bool HasDevices => DeviceList.HasDevices;

    public string DeviceCountText => DeviceList.DeviceCountText;

    public bool IsScanning
    {
        get => DeviceList.IsScanning;
        set => DeviceList.IsScanning = value;
    }

    public bool IsNotScanning => DeviceList.IsNotScanning;

    public bool IsRefreshing
    {
        get => DeviceList.IsRefreshing;
        set => DeviceList.IsRefreshing = value;
    }

    public bool IsSubnetScanning
    {
        get => DeviceList.IsSubnetScanning;
        set => DeviceList.IsSubnetScanning = value;
    }

    public bool IsNotSubnetScanning => DeviceList.IsNotSubnetScanning;

    public double SubnetScanProgress01
    {
        get => DeviceList.SubnetScanProgress01;
        set => DeviceList.SubnetScanProgress01 = value;
    }

    public string SubnetCidr
    {
        get => DeviceList.SubnetCidr;
        set => DeviceList.SubnetCidr = value;
    }

    public string ManualAddress
    {
        get => DeviceList.ManualAddress;
        set => DeviceList.ManualAddress = value;
    }

    public ICommand RefreshDevicesCommand => DeviceList.RefreshDevicesCommand;
    public ICommand ConnectByAddressCommand => DeviceList.ConnectByAddressCommand;
    public ICommand ScanSubnetCommand => DeviceList.ScanSubnetCommand;

    public ObservableCollection<FileTransferViewModel> TransferTasks => TransferList.TransferTasks;
    public ObservableCollection<FileTransferViewModel> SentTransferTasks => TransferList.SentTransferTasks;
    public ObservableCollection<FileTransferViewModel> ReceivedTransferTasks => TransferList.ReceivedTransferTasks;

    public bool HasTransfers => TransferList.HasTransfers;

    public string TransferCountText => TransferList.TransferCountText;

    public ICommand CancelTransferCommand => TransferList.CancelTransferCommand;
    public ICommand AcceptTransferCommand => TransferList.AcceptTransferCommand;
    public ICommand RejectTransferCommand => TransferList.RejectTransferCommand;
    public ICommand RemoveTransferCommand => TransferList.RemoveTransferCommand;
    public ICommand CopyMessageCommand => TransferList.CopyMessageCommand;

    public ICommand SendFileCommand => Sender.SendFileCommand;
    public ICommand SendMultipleFilesCommand => Sender.SendMultipleFilesCommand;
    public ICommand SendMediaCommand => Sender.SendMediaCommand;
    public ICommand SendFolderCommand => Sender.SendFolderCommand;
    public ICommand SendTextCommand => Sender.SendTextCommand;

    #endregion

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
