using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using FileShare.Core.Models;
using FileShare.Core.Services;
using FileShare.Mobile.Helpers;
using FileShare.Mobile.Localization;
using FileShare.Mobile.Messages;
using FileShare.Mobile.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.Storage;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;

namespace FileShare.Mobile.ViewModels;

public partial class MainPageViewModel : ViewModelBase
{
    private readonly IFileShareServiceManager _serviceManager;
    private readonly SynchronizationContext _uiContext;
    private readonly IAlertService _alertService;
    private readonly string _localDeviceId;
    private readonly IFileTransferForegroundService _foregroundService;
    private readonly IPickerService _filePickerService;
    private readonly IAppSettingsService _settingsService;
    private readonly IAppManagementService _appManagementService;
    private readonly ILogger<MainPageViewModel> _logger;
    private readonly FileShare.LocalSend.ILocalSendInteropHost? _localSendHost;

    /// <summary>已发现的 LocalSend 设备（按 DeviceId 索引，与自有协议设备共用列表）。</summary>
    private readonly Dictionary<string, FileShare.LocalSend.LocalSendPeer> _localSendPeers = new();

    private string _statusMessage = L.Get("准备就绪");
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }
   

    /// <summary>手动直连地址（ip / ip:port / 主机名）。</summary>
    private string _manualAddress = string.Empty;
    public string ManualAddress
    {
        get => _manualAddress;
        set => SetProperty(ref _manualAddress, value);
    }

    /// <summary>网段扫描输入（CIDR）。</summary>
    private string _subnetCidr = "192.168.1.0/24";
    public string SubnetCidr
    {
        get => _subnetCidr;
        set => SetProperty(ref _subnetCidr, value);
    }

    private bool _isSubnetScanning;
    public bool IsSubnetScanning
    {
        get => _isSubnetScanning;
        set
        {
            if (SetProperty(ref _isSubnetScanning, value))
            {
                OnPropertyChanged(nameof(IsNotSubnetScanning));
            }
        }
    }

    /// <summary>未在扫描（用于按钮可用状态）。</summary>
    public bool IsNotSubnetScanning => !IsSubnetScanning;

    private double _subnetScanProgress01;
    /// <summary>扫描进度（0~1，供 ProgressBar 绑定）。</summary>
    public double SubnetScanProgress01
    {
        get => _subnetScanProgress01;
        set => SetProperty(ref _subnetScanProgress01, value);
    }

    private bool _isScanning;
    public bool IsScanning
    {
        get => _isScanning;
        set
            {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(IsNotScanning));
            }
        }           
    }

    public bool IsNotScanning => !IsScanning;

    private Core.Models.DeviceInfo? _selectedDevice;
    public Core.Models.DeviceInfo? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(IsDeviceSelected));
            }
        }
    }

    public bool IsDeviceSelected => SelectedDevice != null;

    /// <summary>本机设备名（首页顶部状态卡）。</summary>
    public string LocalDeviceName { get; }

    /// <summary>本机设备类型文案。</summary>
    public string LocalDeviceTypeText { get; }

    /// <summary>本机设备类型对应的 Fluent 图标字形。</summary>
    public string LocalDeviceTypeGlyph { get; }

    /// <summary>本机 IP 地址。</summary>
    public string LocalIpAddress { get; }

    /// <summary>下拉刷新状态。</summary>
    private bool _isRefreshing;
    public bool IsRefreshing
    {
        get => _isRefreshing;
        set => SetProperty(ref _isRefreshing, value);
    }

    /// <summary>附近设备是否为空（控制空状态提示）。</summary>
    public bool HasDevices => Devices.Count > 0;

    /// <summary>附近设备数量文案。</summary>
    public string DeviceCountText => Devices.Count > 0
        ? L.F("{0} 台设备", Devices.Count)
        : L.Get("等待发现");

    /// <summary>是否有传输任务。</summary>
    public bool HasTransfers => TransferTasks.Count > 0;

    /// <summary>进行中的任务数量文案。</summary>
    public string TransferCountText
    {
        get
        {
            var active = TransferTasks.Count(t => t.Status is TransferStatus.Pending or TransferStatus.Transferring);
            return active > 0
                ? L.F("{0} 个进行中", active)
                : L.F("{0} 条记录", TransferTasks.Count);
        }
    }

    public ICommand RefreshDevicesCommand { get; }
    public ICommand SendFileCommand { get; }
    public ICommand SendMultipleFilesCommand { get; }
    public ICommand SendMediaCommand { get; }
    public ICommand SendFolderCommand { get; }
    public ICommand SendTextCommand { get; }
    public ICommand CancelTransferCommand { get; }
    public ICommand NavigateToAppListCommand { get; }
    public ICommand ConnectByAddressCommand { get; }
    public ICommand ScanSubnetCommand { get; }
    public ICommand CopyMessageCommand { get; }

    public ObservableCollection<FileShare.Core.Models.DeviceInfo> Devices { get; }
    public ObservableCollection<FileTransferViewModel> TransferTasks { get; }
    public ObservableCollection<FileTransferViewModel> SentTransferTasks { get; }
    public ObservableCollection<FileTransferViewModel> ReceivedTransferTasks { get; }
    
    public MainPageViewModel(IFileShareServiceManager fileShareServiceManager
        , IFileTransferForegroundService fileTransferService
        , IAlertService alertService
        , IPickerService filePickerService
        , IAppSettingsService settingsService
        , IAppManagementService appManagementService
        , ILoggerFactory loggerFactory
        , FileShare.LocalSend.ILocalSendInteropHost? localSendHost = null)
    {
        _uiContext = SynchronizationContext.Current?? new SynchronizationContext();
        _serviceManager = fileShareServiceManager;
        _foregroundService = fileTransferService;
        _alertService = alertService;
        _filePickerService = filePickerService;
        _settingsService = settingsService;
        _appManagementService = appManagementService;
        _logger = loggerFactory.CreateLogger<MainPageViewModel>();
        _localSendHost = localSendHost;
        Devices = new ObservableCollection<FileShare.Core.Models.DeviceInfo>();
        TransferTasks = new ObservableCollection<FileTransferViewModel>();
        SentTransferTasks = new ObservableCollection<FileTransferViewModel>();
        ReceivedTransferTasks = new ObservableCollection<FileTransferViewModel>();

        // 保存本地设备信息
        var localDevice = _serviceManager.GetLocalDeviceInfo();
        _localDeviceId = localDevice.DeviceId;
        LocalDeviceName = string.IsNullOrWhiteSpace(localDevice.DeviceName) ? L.Get("本机") : localDevice.DeviceName;
        LocalIpAddress = string.IsNullOrWhiteSpace(localDevice.IpAddress) ? L.Get("未连接网络") : localDevice.IpAddress;
        LocalDeviceTypeText = localDevice.DeviceType switch
        {
            Core.Models.DeviceType.Mobile => L.Get("手机"),
            Core.Models.DeviceType.Tablet => L.Get("平板"),
            Core.Models.DeviceType.Desktop => L.Get("电脑"),
            _ => L.Get("设备")
        };
        LocalDeviceTypeGlyph = localDevice.DeviceType switch
        {
            Core.Models.DeviceType.Mobile => Fonts.FluentUI.phone_24_regular,
            Core.Models.DeviceType.Tablet => Fonts.FluentUI.tablet_24_regular,
            Core.Models.DeviceType.Desktop => Fonts.FluentUI.desktop_24_regular,
            _ => Fonts.FluentUI.laptop_multiple_24_regular
        };

        Devices.CollectionChanged += (_, _) => UpdateListState();
        TransferTasks.CollectionChanged += (_, _) => UpdateListState();
        
        // 注册事件处理
        _serviceManager.OnDeviceDiscovered += OnDeviceDiscovered;
        _serviceManager.OnDeviceRemoved += OnDeviceRemoved;
        _serviceManager.OnTransferRequestSendAndReceive += OnTransferRequestSendAndReceive;
        _serviceManager.OnTransferProgressUpdated += OnTransferProgressUpdated;
        _serviceManager.OnTransferCompleted += OnTransferCompleted;

        // TLS/TOFU：首次信任静默记录；证书指纹变化必须提示用户（否则连接会莫名其妙失败）
        _serviceManager.OnFirstUseTrusted += OnFirstUseTrusted;
        _serviceManager.OnFingerprintMismatch += OnFingerprintMismatch;

        // LocalSend 互通：设备发现与外部传输状态
        if (_localSendHost is not null)
        {
            _localSendHost.PeerDiscovered += OnLocalSendPeerDiscovered;
            _localSendHost.PeerLost += OnLocalSendPeerLost;
        }

        WeakReferenceMessenger.Default.Register<LocalSendTransferMessage>(
            this, (_, message) => OnLocalSendTransfer(message.Value));

        // 订阅WeakReferenceMessenger消息，接收从AppListPage返回的APK路径
        WeakReferenceMessenger.Default.Register<AppSelectedMessage>(this, async (recipient, message) =>
        {
            await HandleAppSelected(message.Value);
        });

        // 初始化命令
        RefreshDevicesCommand = new RelayCommand(() => _ = RefreshDevicesAsync());
        SendFileCommand = new RelayCommand(() => _ = SendFileAsync());
        SendMultipleFilesCommand = new RelayCommand(() => _ = SendMultipleFilesAsync());
        SendMediaCommand = new RelayCommand(() => _ = SendMediaAsync());
        SendFolderCommand = new RelayCommand(() => _ = SendFolderAsync());
        SendTextCommand = new RelayCommand(() => _ = SendTextAsync());
        CancelTransferCommand = new RelayCommand<FileTransferViewModel>(CancelTransfer);
        NavigateToAppListCommand = new RelayCommand(async () => await NavigateToAppList());
        ConnectByAddressCommand = new RelayCommand(async () => await ConnectByAddressAsync());
        ScanSubnetCommand = new RelayCommand(async () => await ScanSubnetAsync());
        CopyMessageCommand = new RelayCommand<FileTransferViewModel>(async item => await CopyMessageAsync(item));
        
        // 启动服务
        _ = InitializeAsync();
    }

    /// <summary>刷新列表相关的派生状态（空状态、数量文案）。</summary>
    private void UpdateListState()
    {
        OnPropertyChanged(nameof(HasDevices));
        OnPropertyChanged(nameof(DeviceCountText));
        OnPropertyChanged(nameof(HasTransfers));
        OnPropertyChanged(nameof(TransferCountText));
    }

    /// <summary>
    /// 点击设备卡片：移动端用底部操作面板选择要发送的内容，代替桌面端的「先选中再点按钮」。
    /// </summary>
    public async Task ShowDeviceActionsAsync(Core.Models.DeviceInfo? device)
    {
        if (device is null)
        {
            return;
        }

        SelectedDevice = device;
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
                await SendMultipleFilesAsync();
                break;
            case var _ when choice == sendMedia:
                await SendMediaAsync();
                break;
            case var _ when choice == sendFolder:
                await SendFolderAsync();
                break;
            case var _ when choice == sendText:
                await SendTextAsync();
                break;
            case var _ when choice == sendClipboard:
                var clipboardText = await Clipboard.Default.GetTextAsync();
                if (string.IsNullOrWhiteSpace(clipboardText))
                {
                    await _alertService.DisplayToastAsync(L.Get("剪贴板为空"));
                    break;
                }

                await SendTextAsync(clipboardText);
                break;
#if ANDROID
            case var _ when choice == sendApp:
                await NavigateToAppList();
                break;
#endif
        }
    }
    
    /// <summary>接收确认框里展示保存目录：固定目录优先，否则说明自动归类的目标分类。</summary>
    private string GetSaveDirectoryHint(string fileName)
    {
        var fixedDirectory = _settingsService.Current.SaveDirectory;
        if (!string.IsNullOrWhiteSpace(fixedDirectory))
        {
            return L.F("指定目录（{0}）", fixedDirectory);
        }

        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (FileShare.Core.Common.FileTypeHelper.IsImageFile(extension))
        {
            return L.Get("图片（Pictures）");
        }

        if (FileShare.Core.Common.FileTypeHelper.IsVideoFile(extension))
        {
            return L.Get("视频（Movies）");
        }

        if (FileShare.Core.Common.FileTypeHelper.IsAudioFile(extension))
        {
            return L.Get("音乐（Music）");
        }

        if (FileShare.Core.Common.FileTypeHelper.IsDocumentFile(extension))
        {
            return L.Get("文档（Documents）");
        }

        return L.Get("下载（Download）");
    }

    /// <summary>当前选中设备对应的 LocalSend 对端（非 LocalSend 设备返回 null）。</summary>
    private FileShare.LocalSend.LocalSendPeer? GetLocalSendPeer(Core.Models.DeviceInfo? device)
    {
        return device is not null && _localSendPeers.TryGetValue(device.DeviceId, out var peer)
            ? peer
            : null;
    }

    /// <summary>已发起过 LocalSend 探测的 IP，避免每次发现都重复探测。</summary>
    private readonly HashSet<string> _localSendProbedIps = new();

    private void OnLocalSendPeerDiscovered(FileShare.LocalSend.LocalSendPeer peer)
    {
        RegisterLocalSendPeer(peer);
    }

    /// <summary>LocalSend 设备长时间不再宣告，从设备列表移除。</summary>
    private void OnLocalSendPeerLost(string deviceId)
    {
        _localSendPeers.Remove(deviceId);
        _uiContext.Post(_ =>
        {
            var device = Devices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (device is not null)
            {
                Devices.Remove(device);
                StatusMessage = L.F("设备已离线: {0}", device.DeviceName);
                _logger.LogInformation("LocalSend 设备已离线: {DeviceId}", deviceId);
            }
        }, null);
    }

    /// <summary>
    /// 对自有协议发现的设备补一次 LocalSend 探测：部分网络会拦截 LocalSend 组播，
    /// 但设备通常同时开着 53317 端口，探测成功即可在列表里用 LocalSend 通道发送。
    /// </summary>
    private void QueueLocalSendProbe(string ipAddress)
    {
        if (_localSendHost is null || !_localSendHost.IsRunning)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(ipAddress)
            || !System.Net.IPAddress.TryParse(ipAddress, out var parsedIp)
            || parsedIp.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || !_localSendProbedIps.Add(ipAddress))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var peer = await _localSendHost
                    .ProbePeerAsync(ipAddress, _settingsService.Current.LocalSendPort)
                    .ConfigureAwait(false);

                if (peer is null)
                {
                    // 允许稍后重试（对端可能刚启动）
                    _localSendProbedIps.Remove(ipAddress);
                    return;
                }

                RegisterLocalSendPeer(peer);
            }
            catch (Exception ex)
            {
                _localSendProbedIps.Remove(ipAddress);
                _logger.LogDebug(ex, "LocalSend 探测失败: {Ip}", ipAddress);
            }
        });
    }

    /// <summary>把 LocalSend 设备并入设备列表（同一设备已通过 FileShare 协议发现时不重复显示）。</summary>
    private void RegisterLocalSendPeer(FileShare.LocalSend.LocalSendPeer peer)
    {
        _localSendPeers[peer.DeviceId] = peer;

        _uiContext.Post(_ =>
        {
            if (Devices.Any(d => d.DeviceId == peer.DeviceId))
            {
                return;
            }

            // 同一台机器通常同时开着 FileShare 与 LocalSend 端口：
            // 已有同 IP 的 FileShare 条目时，保留信息更完整的 FileShare 设备，跳过 LocalSend 条目。
            if (Devices.Any(d => SameIp(d.IpAddress, peer.IpAddress)))
            {
                _logger.LogDebug("IP {Ip} 已由 FileShare 设备呈现，跳过 LocalSend 设备 {Alias}", peer.IpAddress, peer.Alias);
                return;
            }

            var displayName = string.IsNullOrWhiteSpace(peer.Alias) ? L.Get("LocalSend 设备") : peer.Alias;

            var device = new Core.Models.DeviceInfo
            {
                DeviceId = peer.DeviceId,
                DeviceName = displayName,
                IpAddress = peer.IpAddress,
                Port = peer.Port,
                DeviceType = peer.DeviceType switch
                {
                    global::LocalSend.Core.Model.DeviceType.Mobile => Core.Models.DeviceType.Mobile,
                    _ => Core.Models.DeviceType.Desktop
                },
                SupportsTls = true,
                LastSeen = DateTime.Now
            };

            Devices.Add(device);
            StatusMessage = L.F("发现 LocalSend 设备: {0}", device.DeviceName);
            _logger.LogInformation(
                "发现 LocalSend 设备: {Name} ({Ip}:{Port})", peer.Alias, peer.IpAddress, peer.Port);
        }, null);
    }

    /// <summary>LocalSend 互通层上报的传输状态 → 首页传输列表。</summary>
    private void OnLocalSendTransfer(FileShare.LocalSend.ExternalTransferUpdate update)
    {
        _uiContext.Post(async _ =>
        {
            try
            {
                var viewModel = TransferTasks.FirstOrDefault(t => t.TransferId == update.TransferId);
                if (viewModel is null)
                {
                    viewModel = new FileTransferViewModel
                    {
                        TransferId = update.TransferId,
                        SenderId = update.SenderId,
                        Direction = update.Direction
                    };
                    TransferTasks.Insert(0, viewModel);
                    (update.Direction == Core.Models.TransferDirection.Send
                        ? SentTransferTasks : ReceivedTransferTasks).Insert(0, viewModel);
                }

                viewModel.FileName = update.FileName;
                viewModel.FileSize = update.FileSize;
                viewModel.TransferredSize = update.TransferredSize;
                viewModel.Status = update.Status;
                viewModel.SavePath = update.SavePath;
                viewModel.IsMessage = update.IsMessage;
                viewModel.MessageText = update.MessageText;
                viewModel.ProgressPercentage = update.FileSize > 0
                    ? Math.Clamp(update.TransferredSize * 100.0 / update.FileSize, 0, 100)
                    : update.Status == Core.Models.TransferStatus.Completed ? 100 : 0;

                StatusMessage = update.Status switch
                {
                    Core.Models.TransferStatus.Transferring => L.F("正在传输: {0}", update.FileName),
                    Core.Models.TransferStatus.Completed => L.F("传输完成: {0}", update.FileName),
                    Core.Models.TransferStatus.Failed => L.F("传输失败: {0}", update.FileName),
                    _ => StatusMessage
                };

                // 文本消息弹窗由 LocalSendUiBridge.ShowTextMessage 统一处理（含发送者信息），
                // 这里只更新列表，避免同一条消息弹两次。
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "处理 LocalSend 传输状态失败");
            }
        }, null);
    }

    /// <summary>把文件按 LocalSend 协议发送（不存在的文件跳过）。</summary>
    private async Task SendFilesToLocalSendPeerAsync(
        FileShare.LocalSend.LocalSendPeer peer, IEnumerable<string> paths, string? relativeRoot = null)
    {
        var sent = 0;
        var failed = 0;

        foreach (var path in paths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            var relative = relativeRoot is null
                ? null
                : Path.GetRelativePath(relativeRoot, path).Replace('\\', '/');

            var result = await _localSendHost!
                .SendFileAsync(peer, path, relative)
                .ConfigureAwait(false);

            if (result.Success)
            {
                sent++;
            }
            else
            {
                failed++;
                _logger.LogWarning("LocalSend 发送失败: {Path} - {Error}", path, result.Error);
            }
        }

        _uiContext.Post(_ => StatusMessage = failed == 0
            ? L.F("已发送 {0} 个文件到 {1}", sent, peer.Alias)
            : L.F("发送完成: 成功 {0}，失败 {1}", sent, failed), null);
    }

    private async Task ConnectByAddressAsync()
    {
        var input = ManualAddress?.Trim();
        if (string.IsNullOrEmpty(input))
        {
            StatusMessage = L.Get("请输入设备 IP，例如 192.168.1.20 或 192.168.1.20:5237");
            return;
        }

        if (!FileShare.Core.Network.Discovery.DeviceAddress.TryParse(input, FileShare.Core.Services.AppSettings.DefaultTransferPort, out _, out var error))
        {
            StatusMessage = error ?? L.Get("地址格式不正确");
            return;
        }

        StatusMessage = L.F("正在连接 {0} ...", input);
        try
        {
            var device = await _serviceManager.ConnectByAddressAsync(input);
            if (device is null)
            {
                // 兜底：对端可能是官方 LocalSend 客户端（HTTP v2），用 /info 探测
                var localSendPeer = await TryProbeLocalSendAsync(input).ConfigureAwait(false);
                if (localSendPeer is not null)
                {
                    RegisterLocalSendPeer(localSendPeer);
                    StatusMessage = L.F("已连接 LocalSend 设备 {0}", localSendPeer.Alias);
                    ManualAddress = string.Empty;
                    return;
                }

                StatusMessage = L.F("无法连接 {0}，请确认对端已启动", input);
                return;
            }

            StatusMessage = L.F("已连接 {0} ({1}:{2})", device.DeviceName, device.IpAddress, device.Port);
            ManualAddress = string.Empty;

            // 同一台机器可能同时开着 LocalSend，补一次探测便于走官方协议发送
            QueueLocalSendProbe(device.IpAddress);
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("连接失败: {0}", ex.Message);
            _logger.LogError(ex, "手动连接失败");
        }
    }

    /// <summary>探测目标是否为官方 LocalSend 设备（输入可带端口，默认 53317）。</summary>
    private async Task<FileShare.LocalSend.LocalSendPeer?> TryProbeLocalSendAsync(string input)
    {
        if (_localSendHost is null || !_localSendHost.IsRunning)
        {
            return null;
        }

        if (!FileShare.Core.Network.Discovery.DeviceAddress.TryParse(input, 53317, out var address, out _))
        {
            return null;
        }

        try
        {
            return await _localSendHost.ProbePeerAsync(address.Host, address.Port).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "探测 LocalSend 设备失败: {Address}:{Port}", address.Host, address.Port);
            return null;
        }
    }

    /// <summary>一次选择多个文件发送（顺序发送）。</summary>
    private async Task SendMultipleFilesAsync()
    {
        if (SelectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            var files = await _filePickerService.PickFilesAsync(new PickOptions
            {
                PickerTitle = L.Get("选择要发送的文件（可多选）")
            }).ConfigureAwait(false);

            if (files.Count == 0)
            {
                return;
            }

            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            _uiContext.Post(_ => StatusMessage = L.F("正在发送 {0} 个文件...", files.Count), null);

            var paths = files.Select(file => file.FullPath).Where(path => !string.IsNullOrEmpty(path)).ToList();
            var localSendPeer = GetLocalSendPeer(SelectedDevice);
            if (localSendPeer is not null)
            {
                await SendFilesToLocalSendPeerAsync(localSendPeer, paths).ConfigureAwait(false);
                return;
            }

            await _serviceManager.SendFilesAsync(paths, SelectedDevice).ConfigureAwait(false);
          
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("发送文件失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "批量发送文件失败");
        }
        finally
        {
            StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>
    /// 发送媒体：系统选择器只显示图片 / 视频（类似 LocalSend 移动端的「发送媒体」），
    /// 支持多选，选中后按普通文件顺序发送。
    /// </summary>
    private async Task SendMediaAsync()
    {
        if (SelectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            var files = await _filePickerService.PickFilesAsync(new PickOptions
            {
                PickerTitle = L.Get("选择要发送的图片或视频（可多选）"),
                FileTypes = MediaFileTypes.ImagesAndVideos
            }).ConfigureAwait(false);

            if (files.Count == 0)
            {
                return;
            }

            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            _uiContext.Post(_ => StatusMessage = L.F("正在发送 {0} 个媒体文件...", files.Count), null);

            var paths = files.Select(file => file.FullPath).Where(path => !string.IsNullOrEmpty(path)).ToList();
            var localSendPeer = GetLocalSendPeer(SelectedDevice);
            if (localSendPeer is not null)
            {
                await SendFilesToLocalSendPeerAsync(localSendPeer, paths).ConfigureAwait(false);
                return;
            }

            await _serviceManager.SendFilesAsync(paths, SelectedDevice).ConfigureAwait(false);
            
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("发送媒体失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送媒体失败");
        }
        finally
        {
            StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>选择文件夹并递归发送（保留目录结构）。</summary>
    private async Task SendFolderAsync()
    {
        if (SelectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        try
        {
            var folder = await _filePickerService.PickFolderAsync(L.Get("选择要发送的文件夹")).ConfigureAwait(false);

            if (string.IsNullOrEmpty(folder))
            {
                await _alertService.DisplayToastAsync(L.Get("当前平台不支持直接选择文件夹，可用「发送多个文件」")).ConfigureAwait(false);
                return;
            }

            await _foregroundService.StartServiceAsync().ConfigureAwait(false);

            _uiContext.Post(_ => StatusMessage = L.F("正在发送文件夹: {0}", Path.GetFileName(folder)), null);

            var localSendPeer = GetLocalSendPeer(SelectedDevice);
            if (localSendPeer is not null)
            {
                var folderFiles = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories);
                await SendFilesToLocalSendPeerAsync(localSendPeer, folderFiles, folder).ConfigureAwait(false);
                return;
            }

            await _serviceManager.SendFolderAsync(folder, SelectedDevice).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("发送文件夹失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送文件夹失败");
        }
        finally
        {
            StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>
    /// 扫描一个网段，把发现的设备加入列表。
    /// </summary>
    private async Task ScanSubnetAsync()
    {
        if (IsSubnetScanning)
        {
            return;
        }

        if (!FileShare.Core.Network.Discovery.SubnetScanner.TryParseCidr(SubnetCidr, out _, out _, out var error))
        {
            StatusMessage = error ?? L.Get("网段格式不正确");
            return;
        }

        IsSubnetScanning = true;
        SubnetScanProgress01 = 0;

        var progress = new Progress<FileShare.Core.Network.Discovery.SubnetScanProgress>(item =>
        {
            SubnetScanProgress01 = item.Percent / 100d;
            if (item.CurrentAddress is not null)
            {
                StatusMessage = L.F("正在扫描 {0} ... ({1}/{2})", item.CurrentAddress, item.Scanned, item.Total);
            }
        });

        try
        {
            var devices = await _serviceManager.ScanSubnetAsync(SubnetCidr, progress);
            StatusMessage = L.F("扫描完成，网段 {0} 内发现 {1} 台设备", SubnetCidr, devices.Count);
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("扫描失败: {0}", ex.Message);
            _logger.LogError(ex, "网段扫描失败");
        }
        finally
        {
            IsSubnetScanning = false;
            SubnetScanProgress01 = 0;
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
                    foreach (var device in Devices.ToList())
                    {
                        QueueLocalSendProbe(device.IpAddress);
                    }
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
    
//    private void InitializeFileTransferService()
//    {
//        // 如果服务实例不存在，创建一个默认实例
//        if (_fileTransferService == null)
//        {

//#if ANDROID
//            _fileTransferService = new AndroidFileTransferForegroundService();
//#else
//            // 其他平台使用默认实现
//             _fileTransferService = new DefaultFileTransferForegroundService();
//#endif
//        }

//        // 初始化服务，传入服务管理器
//        _fileTransferService.Initialize(_serviceManager);
//    }    
   
    private async Task RefreshDevicesAsync()
    {
        if (IsScanning)
        {
            return;
        }

        try
        {
            IsScanning = true;
            IsRefreshing = true;
            StatusMessage = L.Get("正在扫描设备...");
            await _serviceManager.RefreshDevicesAsync();
            StatusMessage = L.Get("扫描完成");
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("扫描设备失败: {0}", ex.Message);
            _logger.LogError(ex, "扫描设备失败");
        }
        finally
        {
            IsScanning = false;
            IsRefreshing = false;
        }
    }
    
    private async Task SendFileAsync()
    {
        if (SelectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }
        
        try
        {
            await _foregroundService.StartServiceAsync();
            // 打开文件选择器
            var result = await _filePickerService.PickFileAsync(new PickOptions
            {
                PickerTitle = L.Get("选择要发送的文件"),
                
            }).ConfigureAwait(false);
         
            if (result != null)
            {
                _uiContext.Post((o) =>
                {
                    StatusMessage = L.F("正在发送文件: {0}", result.FileName);
                }, null);

                var localSendPeer = GetLocalSendPeer(SelectedDevice);
                if (localSendPeer is not null)
                {
                    await SendFilesToLocalSendPeerAsync(localSendPeer, new[] { result.FullPath }).ConfigureAwait(false);
                    return;
                }

                await _serviceManager.SendFileAsync(result.FullPath, SelectedDevice).ConfigureAwait(false);
                _logger.LogInformation("文件发送成功: {FilePath} 到设备 {DeviceName}", result.FullPath, SelectedDevice.DeviceName);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("发送文件失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送文件失败到设备 {DeviceName}", SelectedDevice?.DeviceName);
        }
        finally
        {
            StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>发送文本（对端收到一条可复制的文本消息，不落盘）。</summary>
    private async Task SendTextAsync(string? presetText = null)
    {
        if (SelectedDevice == null)
        {
            await _alertService.DisplayToastAsync(L.Get("请先选择目标设备")).ConfigureAwait(false);
            return;
        }

        var text = presetText;
        if (string.IsNullOrWhiteSpace(text))
        {
            text = await _alertService.DisplayPromptAsync(
                L.Get("发送文本"),
                L.Get("输入要发送的文本，将以文本消息发送"),
                L.Get("发送"),
                L.Get("取消")).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            await _foregroundService.StartServiceAsync().ConfigureAwait(false);
            _uiContext.Post(_ => StatusMessage = L.F("正在发送文本（{0} 字符）...", text.Length), null);

            var localSendPeer = GetLocalSendPeer(SelectedDevice);
            if (localSendPeer is not null)
            {
                var lsResult = await _localSendHost!
                    .SendMessageAsync(localSendPeer, text)
                    .ConfigureAwait(false);
                _uiContext.Post(_ => StatusMessage = lsResult.Success
                    ? L.Get("文本已发送")
                    : L.Get("文本发送失败"), null);
                return;
            }

            var success = await _serviceManager.SendTextMessageAsync(text, SelectedDevice).ConfigureAwait(false);
            _uiContext.Post(_ => StatusMessage = success
                ? L.Get("文本已发送")
                : L.Get("文本发送失败"), null);
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("发送文本失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "发送文本失败");
        }
        finally
        {
            StopForegroundServiceIfNoTasksRunning();
        }
    }

    /// <summary>取消一笔传输。</summary>
    private void CancelTransfer(FileTransferViewModel? viewModel)
    {
        if (viewModel?.TransferId is null)
        {
            return;
        }

        try
        {
            _serviceManager.CancelTransfer(viewModel.TransferId);
            viewModel.Status = TransferStatus.Cancelled;
            StatusMessage = L.F("已取消: {0}", viewModel.FileName ?? string.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取消传输失败");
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

    private void StopForegroundServiceIfNoTasksRunning()
    {
        if (!TransferTasks.Any(t => t.Status == TransferStatus.Pending || t.Status == TransferStatus.Transferring))
        {
            _foregroundService.StopService();
        }
    }

    [RelayCommand]
    private async Task AcceptTransfer(FileTransferViewModel viewModel)
    {
        try
        {
            if (viewModel?.TransferId == null)
            {
                return;
            }

            _serviceManager.HandleTransferRequest(viewModel.TransferId, true, _settingsService.Current.SaveDirectory);
            StatusMessage = L.F("开始接收文件: {0}", viewModel.FileName ?? string.Empty);
            _logger.LogInformation("开始接收文件: {FileName}", viewModel.FileName);
        }
        catch (Exception ex)
        {
            StatusMessage = L.F("接受传输失败: {0}", ex.Message);
            await _alertService.DisplayToastAsync(ex.Message).ConfigureAwait(false);
            _logger.LogError(ex, "接受传输失败: {FileName}", viewModel?.FileName);
        }
    }

    [RelayCommand]
    private async Task RejectTransfer(FileTransferViewModel viewModel)
    {
        if (viewModel?.TransferId == null)
        {
            return;
        }

        _serviceManager.HandleTransferRequest(viewModel.TransferId, false);
        await _alertService.DisplayToastAsync(L.Get("拒绝")).ConfigureAwait(false);
        StatusMessage = L.F("已拒绝文件: {0}", viewModel.FileName ?? string.Empty);
        _logger.LogInformation("已拒绝文件: {FileName}", viewModel.FileName);
    }
    
    [RelayCommand]
    private async Task RemoveTransfer(FileTransferViewModel viewModel)
    {
        if (viewModel?.TransferId == null)
        {
            return;
        }

        switch (viewModel.Status)
        {
            case TransferStatus.Pending:
                _serviceManager.CancelTransfer(viewModel.TransferId);
                StatusMessage = L.F("已拒绝文件: {0}", viewModel.FileName ?? string.Empty);
                _logger.LogInformation("已拒绝文件: {FileName}", viewModel.FileName);
                break;
            case TransferStatus.Transferring:
                // 显示确认对话框
                var result = await _alertService.DisplayAlertAsync(
                    L.Get("确认移除"),
                    L.Get("正在传输中，确定要移除吗？"),
                    L.Get("确定"), L.Get("取消"));

                if (!result)
                {
                    return;
                }

                _serviceManager.CancelTransfer(viewModel.TransferId);
                StatusMessage = L.F("已取消传输: {0}", viewModel.FileName ?? string.Empty);
                _logger.LogInformation("已取消文件传输: {FileName}", viewModel.FileName);
                break;
            case TransferStatus.Completed:
            case TransferStatus.Failed:
            case TransferStatus.Cancelled:
                break;
            default:
                break;
        }
        
        // 从列表中移除
        TransferTasks.Remove(viewModel);
        if (viewModel.SenderId == _localDeviceId)
        {
            SentTransferTasks.Remove(viewModel);
        }
        else
        {
            ReceivedTransferTasks.Remove(viewModel);
        }
    }
    
    private void OnDeviceDiscovered(FileShare.Core.Models.DeviceInfo device)
    {
        // 更新设备列表，过滤掉本地设备
        var localDevice = _serviceManager.GetLocalDeviceInfo();
        if (device.DeviceId == localDevice.DeviceId)
        {
            return;
        }

        _uiContext.Post((o) =>
        {
            // 检查设备是否已存在
            var existingDevice = Devices.FirstOrDefault(d => d.DeviceId == device.DeviceId);
            if (existingDevice == null)
            {
                // 同一台设备可能先通过 LocalSend 被发现；FileShare 协议条目信息更完整，替换掉它
                var localSendDuplicate = Devices.FirstOrDefault(d =>
                    IsLocalSendDeviceId(d.DeviceId) && SameIp(d.IpAddress, device.IpAddress));
                if (localSendDuplicate != null)
                {
                    Devices.Remove(localSendDuplicate);
                }

                Devices.Add(device);
                StatusMessage = L.F("发现设备: {0}", device.DeviceName);
                _logger.LogInformation("发现设备: {DeviceName} (ID: {DeviceId})", device.DeviceName, device.DeviceId);

                // 同时探测 LocalSend 端口，兼容只运行官方客户端的设备
                QueueLocalSendProbe(device.IpAddress);
            }
        },null);
    }

    private void OnDeviceRemoved(string deviceId)
    {
        // 更新设备列表，过滤掉本地设备
        var localDevice = _serviceManager.GetLocalDeviceInfo();
        if (deviceId == localDevice.DeviceId)
        {
            return;
        }

        _uiContext.Post((o) =>
        {
            // 检查设备是否存在
            var existingDevice = Devices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (existingDevice != null)
            {
                Devices.Remove(existingDevice);
                StatusMessage = L.F("设备已离线: {0}", existingDevice.DeviceName);
                _logger.LogInformation("设备已离线: {DeviceName} (ID: {DeviceId})", existingDevice.DeviceName, existingDevice.DeviceId);

                // FileShare 条目下线，但同 IP 的 LocalSend 仍然可用时恢复显示，避免设备直接从列表消失
                var localSendPeer = _localSendPeers.Values.FirstOrDefault(p => SameIp(p.IpAddress, existingDevice.IpAddress));
                if (localSendPeer != null)
                {
                    RegisterLocalSendPeer(localSendPeer);
                }
            }
        },null);
    }
    
    /// <summary>把文本消息全文复制到系统剪贴板。</summary>
    private async Task CopyMessageAsync(FileTransferViewModel? item)
    {
        if (item is null || string.IsNullOrEmpty(item.MessageText))
        {
            return;
        }

        try
        {
            await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default
                .SetTextAsync(item.MessageText).ConfigureAwait(false);
            await _alertService.DisplayToastAsync(L.Get("已复制文本消息")).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "复制文本消息失败");
        }
    }

    /// <summary>LocalSend 设备 ID 以固定前缀区分于 FileShare 协议设备。</summary>
    private static bool IsLocalSendDeviceId(string deviceId) =>
        deviceId.StartsWith("localsend:", StringComparison.Ordinal);

    /// <summary>比较两个设备 IP 是否相同（用于同一设备双协议去重）。</summary>
    private static bool SameIp(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>解析发送者显示名：协议声明 &gt; 已发现设备 &gt; 设备 ID。</summary>
    private string ResolveSenderName(string senderId, string? protocolName)    {
        if (!string.IsNullOrWhiteSpace(protocolName))
        {
            return protocolName!;
        }

        var device = Devices.FirstOrDefault(d => d.DeviceId == senderId);
        if (!string.IsNullOrWhiteSpace(device?.DeviceName))
        {
            return device!.DeviceName;
        }

        return string.IsNullOrWhiteSpace(senderId) ? L.Get("未知设备") : senderId;
    }

    private async void OnTransferRequestSendAndReceive(FileTransferInfo info)
    {
        try
        {
            // Android 12+ 从后台启动前台服务会抛异常，不能让它打断接收流程
            await _foregroundService.StartServiceAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "启动前台服务失败（接收流程继续）");
        }

        _uiContext.Post(async (o) =>
        {
            // 创建FileTransferViewModel实例
            var transferViewModel = FileTransferViewModel.FromModel(info);
            
            // 添加到总任务列表
            TransferTasks.Insert(0, transferViewModel);

            // 文本消息在协议层已免确认完成：显示气泡 + 接收时弹窗，不弹接收确认
            if (info.IsMessage)
            {
                (info.Direction == Core.Models.TransferDirection.Send
                    ? SentTransferTasks : ReceivedTransferTasks).Insert(0, transferViewModel);
                StatusMessage = info.Direction == Core.Models.TransferDirection.Send
                    ? L.Get("正在发送文本消息...") : L.Get("收到文本消息");

                if (info.Direction == Core.Models.TransferDirection.Receive &&
                    !string.IsNullOrEmpty(info.MessageText))
                {
                    // 发送者名称优先用对端在协议里声明的名称，其次查设备列表，最后回退 ID
                    var senderName = ResolveSenderName(info.SenderId, info.SenderDeviceName);
                    var copy = await _alertService.DisplayAlertAsync(
                        L.Get("收到文本消息"),
                        L.F("来自 {0}\n\n{1}", senderName, info.MessageText),
                        L.Get("复制"),
                        L.Get("关闭"));
                    if (copy)
                    {
                        await Microsoft.Maui.ApplicationModel.DataTransfer.Clipboard.Default
                            .SetTextAsync(info.MessageText!);
                        await _alertService.DisplayToastAsync(L.Get("已复制文本消息"));
                    }
                }
                return;
            }

            // 根据发送者ID判断是发送任务还是接收任务
            if (info.SenderId == _localDeviceId)
            {
                // 发送任务
                SentTransferTasks.Insert(0, transferViewModel);
                StatusMessage = L.F("正在发送文件: {0}", info.FileName);
                _logger.LogInformation("准备发送文件: {FileName} (ID: {TransferId})", info.FileName, info.TransferId);
            }
            else
            {
                // 接收任务
                ReceivedTransferTasks.Insert(0, transferViewModel);
                StatusMessage = L.F("收到文件传输请求: {0}", info.FileName);
                _logger.LogInformation("收到文件传输请求: {FileName} (ID: {TransferId})", info.FileName, info.TransferId);
                
                var senderDevice = Devices.FirstOrDefault(d => d.DeviceId == info.SenderId);
                var senderName = senderDevice?.DeviceName;
                if (string.IsNullOrWhiteSpace(senderName))
                {
                    senderName = string.IsNullOrWhiteSpace(info.SenderId) ? L.Get("未知设备") : info.SenderId;
                }

                // 显示确认对话框（未固定保存目录时告知会自动归到哪个分类目录）
                var result = await _alertService.DisplayAlertAsync(
                    L.Get("接收文件"),
                    L.F("来自 {0} 的文件\n\n{1}\n{2}\n将保存到：{3}",
                        senderName, info.FileName, transferViewModel.FormattedFileSize,
                        GetSaveDirectoryHint(info.FileName)),
                    L.Get("接收"), L.Get("拒绝"));
                
                if (result)
                {
                    await AcceptTransfer(transferViewModel);
                }
                else
                {
                    RejectTransferCommand.Execute(transferViewModel);
                }
            }
        },null);
    }
    
    private void OnTransferProgressUpdated(FileTransferInfo updatedInfo)
    {
        _uiContext.Post((o) =>
        {
            // 查找对应的FileTransferViewModel并更新
            var viewModel = TransferTasks.FirstOrDefault(t => t.TransferId == updatedInfo.TransferId);
            if (viewModel != null)
            {
                viewModel.Status = updatedInfo.Status;
                viewModel.FileSize = updatedInfo.FileSize;
                viewModel.TransferredSize = updatedInfo.TransferredSize;
                viewModel.ProgressPercentage = updatedInfo.ProgressPercentage;

                StatusMessage = L.F("正在传输: {0} ({1:F1}%)", updatedInfo.FileName, updatedInfo.ProgressPercentage);
                OnPropertyChanged(nameof(TransferCountText));
            }
        },null);
    }
    
    private void OnTransferCompleted(FileTransferInfo updatedInfo, string? errorMessage)
    {
        _uiContext.Post((o) =>
        {
            // 查找对应的FileTransferViewModel并更新
            var viewModel = TransferTasks.FirstOrDefault(t => t.TransferId == updatedInfo.TransferId);
            if (viewModel != null)
            {
                viewModel.Status = updatedInfo.Status;
                viewModel.FileSize = updatedInfo.FileSize;
                viewModel.TransferredSize = updatedInfo.TransferredSize;
                viewModel.ProgressPercentage = updatedInfo.ProgressPercentage;
                OnPropertyChanged(nameof(TransferCountText));

                switch (viewModel.Status)
                {
                    case TransferStatus.Completed:
                        StatusMessage = L.F("文件传输完成: {0}", updatedInfo.FileName);
                        _logger.LogInformation("文件传输完成: {FileName} (ID: {TransferId})", updatedInfo.FileName, updatedInfo.TransferId);
                        break;
                    case TransferStatus.Failed:
                        StatusMessage = L.F("文件传输失败: {0}", errorMessage ?? string.Empty);
                        _logger.LogError("文件传输失败: {FileName} (ID: {TransferId}), 错误信息: {ErrorMessage}", updatedInfo.FileName, updatedInfo.TransferId, errorMessage);
                        break;
                    case TransferStatus.Cancelled:
                        StatusMessage = L.F("文件传输取消: {0}", errorMessage ?? string.Empty);
                        _logger.LogInformation("文件传输取消: {FileName} (ID: {TransferId}), 错误信息: {ErrorMessage}", updatedInfo.FileName, updatedInfo.TransferId, errorMessage);
                        break;
                    default:
                        StatusMessage = errorMessage ?? string.Empty;
                        break;
                }
            }
        },null);
        StopForegroundServiceIfNoTasksRunning();
    } 
    
    public void Dispose()
    {
        _serviceManager.Dispose();
        
        // 停止文件传输服务
        _foregroundService?.StopService();
    }
    
    private async Task HandleAppSelected(string apkPath)
    {
        if (SelectedDevice == null)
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
                _uiContext.Post((o) =>
                {
                    StatusMessage = L.F("正在发送应用: {0}", Path.GetFileName(apkPath));
                }, null);
                
                // 执行发送流程
                await _serviceManager.SendFileAsync(apkPath, SelectedDevice).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            await _alertService.DisplayToastAsync(L.F("错误, 发送应用失败: {0}", ex.Message));
            _logger.LogError(ex, "发送应用失败: {ApkPath}", apkPath);
        }
        finally
        {
            StopForegroundServiceIfNoTasksRunning();
        }
    }

    private async Task NavigateToAppList()
    {
        if (SelectedDevice == null)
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
}
